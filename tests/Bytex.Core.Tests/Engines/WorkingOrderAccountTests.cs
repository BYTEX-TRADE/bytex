using Bytex.Core.Engines;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Tests.Support;
using Bytex.Core.Trading;

namespace Bytex.Core.Tests.Engines;

/// <summary>
/// Two execution clients on one venue: an order that already exists for the second one is judged against that
/// account, not against the account an unrouted command would go to.
/// </summary>
public sealed class WorkingOrderAccountTests
{
    private static readonly AccountId SecondAccount = new("BINANCE-USDM-001");

    [Theory]
    [InlineData(TriggerType.Default)]
    [InlineData(TriggerType.LastPrice)]
    public void RestingCloseOnTheSecondAccountIsNotCountedAsNewExposure(TriggerType emulation)
    {
        using TradingRuntimeHarness h = new(Exposure(1500m));
        (RecordingExecutionClient second, ProbeStrategy strategy) = Start(h);
        Open(second, strategy, "1.000", "1000.00");
        Order close = strategy.Factory.StopMarket(TestIds.BtcUsdt, OrderSide.Sell, Quantity.Parse("1.000"), Price.Parse("900.00"),
            emulationTrigger: emulation);
        Rest(second, strategy, close);

        // 1,000 held plus 100 for this order is inside 1,500; the resting sell only closes.
        LimitOrder entry = strategy.Factory.Limit(TestIds.EthUsdt, OrderSide.Buy, Quantity.Parse("1.000"), Price.Parse("100.00"));
        strategy.DoSubmit(entry, clientId: second.ClientId);

        Assert.Contains(second.Received<SubmitOrder>(), command => command.Order == entry);
    }

    [Theory]
    [InlineData(TriggerType.Default)]
    [InlineData(TriggerType.LastPrice)]
    public void ReduceOnlyStopBelowMinimumNotionalCanStillBeAmendedOnTheSecondAccount(TriggerType emulation)
    {
        using TradingRuntimeHarness h = new();
        h.Cache.AddInstrument(TestInstruments.BtcUsdt(minNotional: new Money(100m, Currencies.USDT)));
        (RecordingExecutionClient second, ProbeStrategy strategy) = Start(h);
        // The entry is larger than the minimum notional; a partial fill leaves a position below it.
        Open(second, strategy, "0.001", "50000.00");
        StopMarketOrder stop = strategy.Factory.StopMarket(TestIds.BtcUsdt, OrderSide.Sell, Quantity.Parse("0.001"),
            Price.Parse("900.00"), reduceOnly: true, emulationTrigger: emulation);
        Rest(second, strategy, stop, Assert.Single(h.Cache.PositionsOpen()).Id);

        strategy.DoModify(stop, triggerPrice: Price.Parse("950.00"));

        if (emulation == TriggerType.Default)
        {
            Assert.Single(second.Received<ModifyOrder>());
        }
        else
        {
            Assert.Equal(Price.Parse("950.00"), ((StopMarketOrder)h.Cache.Order(stop.ClientOrderId)!).TriggerPrice);
        }
    }

    [Fact]
    public void OpeningShortOnTheFlatSecondAccountStillCountsWhenTheFirstIsLong()
    {
        using TradingRuntimeHarness h = new(Exposure(1500m));
        (RecordingExecutionClient second, ProbeStrategy strategy) = Start(h);
        Open(h.Client, strategy, "1.000", "1000.00");
        LimitOrder opening = strategy.Factory.Limit(TestIds.BtcUsdt, OrderSide.Sell, Quantity.Parse("0.500"), Price.Parse("1000.00"));
        Rest(second, strategy, opening);

        // 1,000 held, 500 resting short on the other account and 100 for this order exceed 1,500.
        LimitOrder entry = strategy.Factory.Limit(TestIds.EthUsdt, OrderSide.Buy, Quantity.Parse("1.000"), Price.Parse("100.00"));
        strategy.DoSubmit(entry);

        Assert.Equal(OrderStatus.Denied, entry.Status);
    }

    private static OrderPolicyConfig Exposure(decimal limit) => new()
    {
        Limits = new RiskLimits { MaxExposure = RiskLimit.Of(new Money(limit, Currencies.USDT)) },
    };

    private static (RecordingExecutionClient, ProbeStrategy) Start(TradingRuntimeHarness h)
    {
        RecordingExecutionClient second = new(h.TradingRuntime.Services, TestIds.Binance, clientId: "BINANCE-USDM",
            accountType: AccountType.Margin, accountId: SecondAccount);
        h.TradingRuntime.OrderCoordinator.RegisterClient(second);
        h.Cache.AddAccount(new CashAccount(TestEvents.CashState(TestIds.BinanceAccount, (Currencies.USDT, 10_000m, 0m))));
        h.Cache.AddAccount(new MarginAccount(TestEvents.MarginState(SecondAccount, (Currencies.USDT, 10_000m, 0m))));
        h.Cache.AddQuoteTick(new QuoteTick(TestIds.BtcUsdt, Price.Parse("1000.00"), Price.Parse("1000.00"),
            Quantity.Parse("1.000"), Quantity.Parse("1.000"), TestOrders.T0, TestOrders.T0));
        return (second, h.StartWithStrategy());
    }

    private static void Open(RecordingExecutionClient client, ProbeStrategy strategy, string quantity, string price)
    {
        MarketOrder entry = strategy.Factory.Market(TestIds.BtcUsdt, OrderSide.Buy, Quantity.Parse("1.000"));
        strategy.DoSubmit(entry, clientId: client.ClientId);
        client.EmitSubmitted(entry);
        client.EmitAccepted(entry, "V-entry");
        client.EmitFilled(entry, "entry", quantity, price);
        if (!entry.IsClosed)
        {
            client.EmitCanceled(entry);
        }
    }

    private static void Rest(RecordingExecutionClient client, ProbeStrategy strategy, Order order, PositionId? position = null)
    {
        strategy.DoSubmit(order, position, client.ClientId);
        if (!order.IsEmulated)
        {
            client.EmitSubmitted(order);
            client.EmitAccepted(order, "V-" + order.ClientOrderId.Value);
        }
    }
}
