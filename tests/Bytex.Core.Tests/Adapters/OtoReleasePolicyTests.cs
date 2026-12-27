using Bytex.Core.Adapters;
using Bytex.Core.Caching;
using Bytex.Core.Engines;
using Bytex.Core.Messaging;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Portfolios;
using Bytex.Core.Tests.Support;
using Bytex.Core.Timing;
using Bytex.Core.TradingRuntime;
using Microsoft.Extensions.Logging.Abstractions;
using CoreTradingRuntime = Bytex.Core.TradingRuntime.TradingRuntime;

namespace Bytex.Core.Tests.Adapters;

// Why: a bracket's exits are held until the entry fills, and the hold's own contract says the children go back
// through the execution engine so they are judged by the same rules as any other order the strategy sends -
// "a child released into an account that can no longer carry it is refused, not quietly worked". On main they
// were sent straight at the coordinator, past OrderPolicy entirely: a node halted between the parent's
// submission and its fill still sent its protective exits to the venue. The two tests pin the kill switch on
// both release paths - the coordinator's scheduled-entry release for a client it registered, and the client's
// own release for one no coordinator registered.
//
// A working-order cap cannot be the second scenario: CheckCaps deliberately exempts anything that reduces a
// position, and a bracket's exits reduce the position its entry just opened, so no cap of that family can
// refuse them at release time. A config-level cap (MaxNotionalPerOrder) does refuse them - but at list
// submission, before the release path is ever reached, so it pins neither path.
public sealed class OtoReleasePolicyTests
{
    private static (CoreTradingRuntime Runtime, RecordingExecutionClient Client, Instrument Instrument) CreateRuntime(OrderPolicyConfig? policyConfig = null)
    {
        TestClock clock = new(TestOrders.T0);
        CoreTradingRuntime runtime = new(
            new TradingRuntimeConfig
            {
                Environment = TradingEnvironment.Live,
                LoadState = false,
                SaveState = false,
                OrderPolicy = policyConfig ?? new OrderPolicyConfig(),
            },
            clock,
            NullLoggerFactory.Instance);
        Instrument btc = TestInstruments.BtcUsdt();
        runtime.Cache.AddInstrument(btc);
        RecordingExecutionClient client = new(runtime.Services, TestIds.Binance);
        runtime.AddExecutionClient(client);
        runtime.Start();
        client.EmitAccountState(
            new AccountBalance(new Money(100_000m, Currencies.USDT), new Money(0m, Currencies.USDT), new Money(100_000m, Currencies.USDT)),
            new AccountBalance(new Money(10m, Currencies.BTC), new Money(0m, Currencies.BTC), new Money(10m, Currencies.BTC)));
        return (runtime, client, btc);
    }

    private static OrderList CreateOtoBracket(MarketKey marketKey, bool reduceOnlyChildren = true, string entrySize = "1.000", string childSize = "1.000")
    {
        ClientOrderId entryId = new("OTO-ENTRY");
        ClientOrderId slId = new("OTO-SL");
        ClientOrderId tpId = new("OTO-TP");
        OrderListId listId = new("OL-OTO-1");

        LimitOrder entry = LimitOrder.Create(
            TestOrders.Params(entryId.Value, marketKey, OrderSide.Buy, entrySize, contingency: ContingencyType.Oto, linked: [slId, tpId]) with { OrderListId = listId },
            Price.Parse("50000.00"));
        StopMarketOrder sl = StopMarketOrder.Create(
            TestOrders.Params(slId.Value, marketKey, OrderSide.Sell, childSize, reduceOnly: reduceOnlyChildren, contingency: ContingencyType.Ouo, parent: entryId, linked: [tpId]) with { OrderListId = listId },
            Price.Parse("45000.00"));
        LimitOrder tp = LimitOrder.Create(
            TestOrders.Params(tpId.Value, marketKey, OrderSide.Sell, childSize, reduceOnly: reduceOnlyChildren, contingency: ContingencyType.Ouo, parent: entryId, linked: [slId]) with { OrderListId = listId },
            Price.Parse("55000.00"));
        return new OrderList(listId, [entry, sl, tp]);
    }

    [Fact]
    public void ReleaseHeldChildren_respects_OrderPolicy_when_node_is_Halted_before_entry_fills()
    {
        (CoreTradingRuntime runtime, RecordingExecutionClient client, Instrument btc) = CreateRuntime();
        using CoreTradingRuntime _ = runtime;

        OrderList list = CreateOtoBracket(btc.Id);
        foreach (Order order in list.Orders)
        {
            runtime.Cache.AddOrder(order);
        }

        runtime.MessageBus.Send(
            Endpoints.OrderPolicyExecute,
            new SubmitOrderList(TestIds.ModuleHost, TestIds.Strategy, list, null, null, null, Guid.NewGuid(), TestOrders.T0));

        // The entry goes out; the exits are held until it fills.
        Assert.Single(client.Received<SubmitOrder>());
        Assert.Equal(list.First.ClientOrderId, client.Received<SubmitOrder>().Single().Order.ClientOrderId);

        runtime.OrderPolicy.SetTradingState(TradingState.Halted);

        client.EmitSubmitted(list.First);
        client.EmitAccepted(list.First, "V-ENTRY");
        client.EmitFilled(list.First, "T-1", "1.000", "50000.00");

        // Halted: both exits are refused by the policy, not quietly worked at the venue.
        Assert.Equal(2, runtime.OrderPolicy.DeniedCount);
        Assert.Single(client.Received<SubmitOrder>());
    }

    [Fact]
    public async Task ReleaseHeldChildren_judges_by_the_policy_for_a_client_no_coordinator_registered()
    {
        // The other release path: a client that no coordinator registered releases its held children itself on
        // the parent's fill. Same contract, same endpoint - the refusal comes from the policy, not the venue.
        TestClock clock = new(TestOrders.T0);
        MessageBus bus = new(TestIds.ModuleHost);
        Cache cache = new();
        cache.AddInstrument(TestInstruments.BtcUsdt());
        Portfolio portfolio = new(cache, bus);
        portfolio.Initialize(clock, NullLoggerFactory.Instance);
        OrderPolicy policy = new(bus, cache, portfolio);
        policy.Initialize(clock, NullLoggerFactory.Instance);

        TradingRuntimeServices services = new(clock, cache, bus, NullLoggerFactory.Instance, TestIds.ModuleHost, TradingEnvironment.Sandbox);
        RecordingExecutionClient client = new(services, TestIds.Binance);
        client.AttachSink(new Sink());

        OrderList list = CreateOtoBracket(TestIds.BtcUsdt);
        await client.SubmitOrderListAsync(
            new SubmitOrderList(TestIds.ModuleHost, TestIds.Strategy, list, null, null, null, Guid.NewGuid(), TestOrders.T0),
            CancellationToken.None);

        // The entry went out on its own and the exits are held; the policy is halted in the window before the fill.
        Assert.Single(client.Received<SubmitOrder>());
        policy.SetTradingState(TradingState.Halted);

        client.EmitFilled(list.First, "T-1", "1.000", "50000.00");

        // Both exits are refused by the policy on the release path - they never reach the venue.
        Assert.Equal(2, policy.DeniedCount);
        Assert.Single(client.Received<SubmitOrder>());
    }

    private sealed class Sink : IExecutionClientSink
    {
        public void OnOrderEvent(OrderEvent e) { }

        public void OnAccountState(AccountState state) { }

        public void OnConnected(ClientId clientId) { }

        public void OnDisconnected(ClientId clientId, string reason) { }
    }
}