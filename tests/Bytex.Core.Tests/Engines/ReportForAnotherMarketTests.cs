using Bytex.Core.Model;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Model.Reports;
using Bytex.Core.Tests.Support;

namespace Bytex.Core.Tests.Engines;

// Why: an exchange numbers orders per market, so the same number can be open on two markets at once. A report about
// one of them must never change the other.
public sealed class ReportForAnotherMarketTests
{
    private static OrderStatusReport Report(MarketKey market, OrderStatus status, string quantity, string filled, string price, AccountId? account = null) => new(
        account ?? TestIds.BinanceAccount, market, null, new VenueOrderId("42"), OrderSide.Buy, OrderType.Limit, TimeInForce.Gtc, status,
        Quantity.Parse(quantity), Quantity.Parse(filled), TestOrders.T0, TestOrders.T0, TestOrders.T0, Guid.NewGuid(), Price: Price.Parse(price));

    private static LimitOrder WorkingBtc(ExecHarness h)
    {
        LimitOrder btc = TestOrders.Limit("BTC", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00");
        h.Submit(btc);
        h.Engine.Process(TestEvents.Submitted(btc));
        h.Engine.Process(TestEvents.Accepted(btc, "42"));
        return btc;
    }

    [Theory]
    [InlineData(OrderStatus.Canceled, "0.000")]
    [InlineData(OrderStatus.Accepted, "0.000")]
    [InlineData(OrderStatus.PartiallyFilled, "0.500")]
    public void A_report_for_the_same_number_on_another_market_leaves_our_order_alone(OrderStatus status, string filled)
    {
        ExecHarness h = new();
        LimitOrder btc = WorkingBtc(h);

        h.Engine.ReconcileOrderReport(Report(TestIds.EthUsdt, status, "2.000", filled, "2500.00"), []);

        Assert.Equal(OrderStatus.Accepted, btc.Status);
        Assert.Equal(Quantity.Parse("1.000"), btc.Quantity);
        Assert.Equal(Price.Parse("50000.00"), btc.Price);
        Assert.Equal(0m, btc.FilledQuantity.Value);
        Order eth = Assert.Single(h.Cache.Orders(marketKey: TestIds.EthUsdt));
        Assert.Equal(status, eth.Status);
        Assert.Equal(StrategyId.External, eth.StrategyId);
    }

    [Fact]
    public void Our_order_is_still_found_after_the_other_market_took_the_number()
    {
        ExecHarness h = new();
        LimitOrder btc = WorkingBtc(h);

        h.Engine.ReconcileOrderReport(Report(TestIds.EthUsdt, OrderStatus.Accepted, "2.000", "0.000", "2500.00"), []);
        h.Engine.ReconcileOrderReport(Report(TestIds.BtcUsdt, OrderStatus.Canceled, "1.000", "0.000", "50000.00"), []);

        Assert.Equal(OrderStatus.Canceled, btc.Status);
        Assert.Equal(OrderStatus.Accepted, Assert.Single(h.Cache.Orders(marketKey: TestIds.EthUsdt)).Status);
        Assert.Equal(2, h.Cache.Orders().Count);
    }

    [Fact]
    public void Two_external_orders_with_one_number_are_both_adopted_and_only_once()
    {
        ExecHarness h = new();
        for (int pass = 0; pass < 2; pass++)
        {
            h.Engine.ReconcileOrderReport(Report(TestIds.BtcUsdt, OrderStatus.Accepted, "1.000", "0.000", "50000.00"), []);
            h.Engine.ReconcileOrderReport(Report(TestIds.EthUsdt, OrderStatus.Accepted, "2.000", "0.000", "2500.00"), []);
        }

        Assert.Equal(2, h.Cache.Orders().Count);
        Assert.Equal(Price.Parse("50000.00"), Assert.Single(h.Cache.Orders(marketKey: TestIds.BtcUsdt)).Price);
        Assert.Equal(Price.Parse("2500.00"), Assert.Single(h.Cache.Orders(marketKey: TestIds.EthUsdt)).Price);
    }

    [Fact]
    public void The_same_number_on_another_account_is_another_order()
    {
        ExecHarness h = new();
        LimitOrder btc = WorkingBtc(h);

        h.Engine.ReconcileOrderReport(Report(TestIds.BtcUsdt, OrderStatus.Canceled, "1.000", "0.000", "50000.00", new AccountId("BINANCE-002")), []);

        Assert.Equal(OrderStatus.Accepted, btc.Status);
        Assert.Equal(2, h.Cache.Orders().Count);
    }
}
