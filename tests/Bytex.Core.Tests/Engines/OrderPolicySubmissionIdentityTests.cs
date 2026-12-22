using Bytex.Core.Model;
using Bytex.Core.Model.Orders;
using Bytex.Core.Tests.Support;

namespace Bytex.Core.Tests.Engines;

// Why: a submission is the start of one order's life. Forwarding an order that has already left
// Initialized, a second object under a cached client id, or a list whose legs do not belong
// together sends a duplicate or misrouted order to a venue that may not deduplicate it.
public class OrderPolicySubmissionIdentityTests
{
    private static RiskHarness Harness()
    {
        RiskHarness h = new();
        h.Cache.AddInstrument(TestInstruments.BtcUsdt());
        h.Cache.AddInstrument(TestInstruments.EthUsdt());
        h.Cache.AddInstrument(TestInstruments.BtcUsdtOnBybit());
        return h;
    }

    [Fact]
    public void An_accepted_order_cannot_be_submitted_again()
    {
        RiskHarness h = Harness();
        LimitOrder order = h.AddAccepted(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));

        h.Submit(order);

        Assert.Empty(h.Forwarded);
        Assert.StartsWith("ORDER_NOT_INITIALIZED", Assert.Single(h.Denied).Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_filled_order_cannot_be_submitted_again()
    {
        RiskHarness h = Harness();
        LimitOrder order = h.AddAccepted(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));
        order.Apply(TestEvents.Filled(order, "T-1", "1.000", "50000.00"));
        h.Cache.UpdateOrder(order);

        h.Submit(order);

        Assert.Empty(h.Forwarded);
        Assert.StartsWith("ORDER_NOT_INITIALIZED", Assert.Single(h.Denied).Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_second_order_object_cannot_reuse_a_cached_client_order_id()
    {
        RiskHarness h = Harness();
        h.Cache.AddOrder(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));
        LimitOrder duplicate = TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "2.000", "49000.00");

        h.Submit(duplicate);

        Assert.Empty(h.Forwarded);
        Assert.StartsWith("DUPLICATE_CLIENT_ORDER_ID", Assert.Single(h.Denied).Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_list_with_a_duplicate_client_order_id_is_denied_as_a_whole()
    {
        RiskHarness h = Harness();
        LimitOrder first = TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00");
        LimitOrder duplicate = TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "49000.00");

        h.SubmitList(first, duplicate);

        Assert.Empty(h.Forwarded);
        Assert.Equal(2, h.Denied.Count);
        Assert.All(h.Denied, d => Assert.StartsWith("DUPLICATE_CLIENT_ORDER_ID", d.Reason, StringComparison.Ordinal));
    }

    [Fact]
    public void A_list_spanning_two_venues_is_denied_as_a_whole()
    {
        RiskHarness h = Harness();
        LimitOrder binance = TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00");
        LimitOrder bybit = TestOrders.Limit("O-2", TestIds.BtcUsdtBybit, OrderSide.Buy, "1.000", "50000.00");

        h.SubmitList(binance, bybit);

        Assert.Empty(h.Forwarded);
        Assert.Equal(2, h.Denied.Count);
        Assert.All(h.Denied, d => Assert.StartsWith("ORDER_LIST_MISMATCH", d.Reason, StringComparison.Ordinal));
    }

    [Fact]
    public void A_list_spanning_two_markets_on_one_venue_is_forwarded()
    {
        RiskHarness h = Harness();
        LimitOrder btc = TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00");
        LimitOrder eth = TestOrders.Limit("O-2", TestIds.EthUsdt, OrderSide.Buy, "1.000", "3000.00");

        var command = h.SubmitList(btc, eth);

        Assert.Same(command, Assert.Single(h.Forwarded));
        Assert.Empty(h.Denied);
    }

    [Fact]
    public void A_list_spanning_two_strategies_is_denied_as_a_whole()
    {
        RiskHarness h = Harness();
        LimitOrder first = TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00");
        LimitOrder other = TestOrders.Limit("O-2", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "49000.00", TestIds.OtherStrategy);

        h.SubmitList(first, other);

        Assert.Empty(h.Forwarded);
        Assert.Equal(2, h.Denied.Count);
        Assert.All(h.Denied, d => Assert.StartsWith("ORDER_LIST_MISMATCH", d.Reason, StringComparison.Ordinal));
    }

    [Fact]
    public void A_coherent_initialized_list_is_forwarded()
    {
        RiskHarness h = Harness();
        LimitOrder first = TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00");
        LimitOrder second = TestOrders.Limit("O-2", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "49000.00");
        h.Cache.AddOrder(first);
        h.Cache.AddOrder(second);

        var command = h.SubmitList(first, second);

        Assert.Same(command, Assert.Single(h.Forwarded));
        Assert.Empty(h.Denied);
    }
}
