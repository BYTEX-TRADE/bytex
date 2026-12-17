using Bytex.Core.TradingRuntime;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Model.Reports;
using Bytex.Core.Timing;
using Bytex.Live.Tests.Support;

namespace Bytex.Live.Tests;

// Why: a bracket's exits wait at the execution client until the entry fills. A live node does not always hear the
// fill on the stream: after a reconnect, or when a strategy asks after the order, the fill comes from the venue's
// report instead. The exits still have to go out then, or the position the entry opened has no stop and no target.
public sealed class ReconciledBracketTests
{
    private static readonly UnixNanos T0 = UnixNanos.FromSeconds(1_700_000_000);

    [Fact]
    public async Task A_brackets_exits_go_out_when_its_entry_fill_is_learned_from_reconciliation()
    {
        using TradingRuntime runtime = new(new TradingRuntimeConfig { Environment = TradingEnvironment.Live }, new TestClock(T0));
        CurrencyPair btc = TestInstruments.BtcUsdt("FAKE");
        runtime.Cache.AddInstrument(btc);
        FakeExecutionClient exec = new(new ClientId("FAKE-EXEC"), new Venue("FAKE"), runtime.Services, new Journal());
        runtime.OrderCoordinator.RegisterClient(exec);
        ProbeStrategy strategy = new();
        runtime.ModuleHost.AddStrategy(strategy);
        runtime.Start();
        await exec.ConnectAsync(CancellationToken.None);

        OrderList bracket = strategy.Orders.BracketOrder(btc.Id, OrderSide.Buy, btc.MakeQuantity(0.1m), btc.MakePrice(19_000m), btc.MakePrice(21_000m),
            entryPrice: btc.MakePrice(20_000m), entryType: OrderType.Limit);
        strategy.SubmitList(bracket);

        Order entry = bracket.First;
        Assert.Equal([entry.ClientOrderId], exec.Submitted.Select(c => c.Order.ClientOrderId));
        Assert.Equal(OrderStatus.Accepted, entry.Status);

        // The entry filled while the stream was down; the check after the reconnect reports it.
        VenueOrderId venueId = entry.VenueOrderId!.Value;
        OrderStatusReport report = new(exec.AccountId, btc.Id, entry.ClientOrderId, venueId, OrderSide.Buy, OrderType.Limit, TimeInForce.Gtc, OrderStatus.Filled,
            btc.MakeQuantity(0.1m), btc.MakeQuantity(0.1m), T0, T0, T0, Guid.NewGuid(), btc.MakePrice(20_000m), AvgPx: 20_000m);
        FillReport fill = new(exec.AccountId, btc.Id, venueId, new TradeId("T-77"), OrderSide.Buy, btc.MakeQuantity(0.1m), btc.MakePrice(20_000m),
            Money.Zero(Currencies.USDT), LiquiditySide.Maker, T0, T0, Guid.NewGuid(), entry.ClientOrderId);
        runtime.OrderCoordinator.ReconcileMassStatus(new ExecutionMassStatus(exec.ClientId, exec.AccountId, exec.Venue, [report], [fill], [], T0, Guid.NewGuid()));

        Assert.Equal(OrderStatus.Filled, entry.Status);
        Assert.Equal(0.1m, Assert.Single(runtime.Cache.PositionsOpen()).Quantity.Value);
        Assert.Equal(
            [entry.ClientOrderId, bracket.Orders[1].ClientOrderId, bracket.Orders[2].ClientOrderId],
            exec.Submitted.Select(c => c.Order.ClientOrderId));
    }
}
