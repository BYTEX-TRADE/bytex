using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Tests.Support;
using Bytex.Core.Trading;

namespace Bytex.Core.Tests.Trading;

// Why: R3.9 - with ManageGtdExpiry the engine, not the venue, expires GTD orders: a clock alert at the expire
// time cancels the order, and the alert must disappear as soon as the order is done for any other reason.
public class StrategyGtdExpiryTests
{
    private static UnixNanos Expiry => TestOrders.T0 + TimeSpan.FromMinutes(5);

    private static StrategyConfig Config(bool manage = true) => new() { StrategyId = TestIds.Strategy, ManageGtdExpiry = manage };

    private static LimitOrder SubmitGtd(TradingRuntimeHarness h, ProbeStrategy strategy)
    {
        LimitOrder order = strategy.Factory.Limit(TestIds.BtcUsdt, OrderSide.Buy, Quantity.Parse("1.000"), Price.Parse("50000.00"), TimeInForce.Gtd, Expiry);
        strategy.DoSubmit(order);
        h.Accept(order);
        h.Client.Commands.Clear();
        return order;
    }

    [Fact]
    public void Gtd_order_is_cancelled_by_a_clock_alert_at_its_expire_time()
    {
        using TradingRuntimeHarness h = new();
        ProbeStrategy strategy = h.StartWithStrategy(Config());
        LimitOrder order = SubmitGtd(h, strategy);

        h.Clock.AdvanceAndRun(Expiry.AddNanos(-1));
        int before = h.Client.Commands.Count;
        h.Clock.AdvanceAndRun(Expiry);

        Assert.Equal(0, before);
        Assert.Equal(order.ClientOrderId, Assert.IsType<CancelOrder>(Assert.Single(h.Client.Commands)).ClientOrderId);
        Assert.Equal(0, h.Clock.TimerCount);
    }

    [Fact]
    public void Alert_is_registered_at_the_expire_time_under_a_name_scoped_to_the_strategy_and_order()
    {
        using TradingRuntimeHarness h = new();
        ProbeStrategy strategy = h.StartWithStrategy(Config());

        LimitOrder order = SubmitGtd(h, strategy);

        Assert.Equal(Expiry, h.Clock.NextTime($"S-001:gtd:{order.ClientOrderId}"));
    }

    [Theory]
    [InlineData("filled")]
    [InlineData("canceled")]
    [InlineData("expired")]
    public void Alert_is_removed_when_the_order_closes_before_its_expiry(string ending)
    {
        using TradingRuntimeHarness h = new();
        ProbeStrategy strategy = h.StartWithStrategy(Config());
        LimitOrder order = SubmitGtd(h, strategy);

        switch (ending)
        {
            case "filled":
                h.Client.EmitFilled(order, "T-1", "1.000", "50000.00");
                break;
            case "canceled":
                h.Client.EmitCanceled(order);
                break;
            default:
                h.Client.EmitExpired(order);
                break;
        }

        h.Clock.AdvanceAndRun(Expiry);

        Assert.Equal(0, h.Clock.TimerCount);
        Assert.Empty(h.Client.Received<CancelOrder>());
    }

    [Fact]
    public void Alert_is_removed_when_the_venue_rejects_the_order()
    {
        using TradingRuntimeHarness h = new();
        ProbeStrategy strategy = h.StartWithStrategy(Config());
        LimitOrder order = strategy.Factory.Limit(TestIds.BtcUsdt, OrderSide.Buy, Quantity.Parse("1.000"), Price.Parse("50000.00"), TimeInForce.Gtd, Expiry);
        strategy.DoSubmit(order);
        h.Client.EmitSubmitted(order);

        h.Client.EmitRejected(order, "no");

        Assert.Equal(0, h.Clock.TimerCount);
    }

    [Fact]
    public void Partial_fill_keeps_the_alert_because_the_rest_is_still_working()
    {
        using TradingRuntimeHarness h = new();
        ProbeStrategy strategy = h.StartWithStrategy(Config());
        LimitOrder order = SubmitGtd(h, strategy);

        h.Client.EmitFilled(order, "T-1", "0.400", "50000.00");
        h.Clock.AdvanceAndRun(Expiry);

        Assert.Equal(order.ClientOrderId, Assert.Single(h.Client.Received<CancelOrder>()).ClientOrderId);
    }

    [Fact]
    public void Strategy_can_drop_the_managed_expiry_of_an_order()
    {
        using TradingRuntimeHarness h = new();
        ProbeStrategy strategy = h.StartWithStrategy(Config());
        LimitOrder order = SubmitGtd(h, strategy);

        strategy.DoCancelGtdExpiry(order);
        h.Clock.AdvanceAndRun(Expiry);

        Assert.Empty(h.Client.Commands);
    }

    [Fact]
    public void No_alert_is_set_when_expiry_management_is_off_or_the_order_is_not_gtd()
    {
        using TradingRuntimeHarness unmanaged = new();
        SubmitGtd(unmanaged, unmanaged.StartWithStrategy(Config(manage: false)));
        using TradingRuntimeHarness managed = new();
        ProbeStrategy strategy = managed.StartWithStrategy(Config());
        strategy.DoSubmit(strategy.Factory.Limit(TestIds.BtcUsdt, OrderSide.Buy, Quantity.Parse("1.000"), Price.Parse("50000.00")));

        Assert.Equal(0, unmanaged.Clock.TimerCount);
        Assert.Equal(0, managed.Clock.TimerCount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Restart_recovers_expired_and_future_deadlines(bool expired)
    {
        using TradingRuntimeHarness h = new();
        var strategy = h.StartWithStrategy(Config());
        LimitOrder order = SubmitGtd(h, strategy);
        strategy.Stop();
        if (expired)
        {
            h.Clock.AdvanceAndRun(Expiry);
        }
        else
        {
            h.Clock.CancelTimers();
        }

        Assert.Empty(h.Client.Commands);
        strategy.Start();
        if (!expired)
        {
            Assert.Empty(h.Client.Commands);
        }

        h.Clock.AdvanceAndRun(Expiry + TimeSpan.FromMinutes(1));
        Assert.Equal(order.ClientOrderId, Assert.Single(h.Client.Received<CancelOrder>()).ClientOrderId);
    }

    [Fact]
    public void Explicitly_dropped_expiry_stays_disabled_on_restart()
    {
        using TradingRuntimeHarness h = new();
        var strategy = h.StartWithStrategy(Config());
        var order = SubmitGtd(h, strategy);
        strategy.DoCancelGtdExpiry(order);
        strategy.Stop();
        h.Clock.AdvanceAndRun(Expiry);
        strategy.Start();
        Assert.Empty(h.Client.Commands);
    }

    // Why: a new process starts with a new strategy object, which holds no alerts. The order itself comes back from the
    // cache database, rebuilt from its events, and is still this strategy's to expire.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Order_reloaded_by_a_new_process_is_still_expired(bool expiredWhileDown)
    {
        using TradingRuntimeHarness before = new();
        LimitOrder order = SubmitGtd(before, before.StartWithStrategy(Config()));

        using TradingRuntimeHarness after = new();
        after.Cache.AddOrder(OrderUnpacker.FromEvents(order.Events));
        after.Clock.AdvanceAndRun(expiredWhileDown ? Expiry + TimeSpan.FromMinutes(1) : TestOrders.T0 + TimeSpan.FromMinutes(1));
        after.StartWithStrategy(Config());

        Assert.Equal(expiredWhileDown ? 1 : 0, after.Client.Received<CancelOrder>().Count());
        after.Clock.AdvanceAndRun(Expiry + TimeSpan.FromMinutes(2));
        Assert.Equal(order.ClientOrderId, Assert.Single(after.Client.Received<CancelOrder>()).ClientOrderId);
    }

    [Fact]
    public void Reloaded_orders_that_are_not_this_strategys_to_expire_are_left_alone()
    {
        using TradingRuntimeHarness before = new();
        ProbeStrategy strategy = before.StartWithStrategy(Config());
        LimitOrder gtd = SubmitGtd(before, strategy);
        LimitOrder gtc = strategy.Factory.Limit(TestIds.BtcUsdt, OrderSide.Buy, Quantity.Parse("1.000"), Price.Parse("50000.00"));
        strategy.DoSubmit(gtc);
        before.Accept(gtc);

        using TradingRuntimeHarness unmanaged = new();
        unmanaged.Cache.AddOrder(OrderUnpacker.FromEvents(gtd.Events));
        unmanaged.StartWithStrategy(Config(manage: false));
        using TradingRuntimeHarness other = new();
        other.Cache.AddOrder(OrderUnpacker.FromEvents(gtd.Events));
        other.StartWithStrategy(Config() with { StrategyId = new StrategyId("S-002") });
        using TradingRuntimeHarness notGtd = new();
        notGtd.Cache.AddOrder(OrderUnpacker.FromEvents(gtc.Events));
        notGtd.StartWithStrategy(Config());

        foreach (TradingRuntimeHarness h in new[] { unmanaged, other, notGtd })
        {
            h.Clock.AdvanceAndRun(Expiry + TimeSpan.FromMinutes(1));
            Assert.Empty(h.Client.Received<CancelOrder>());
        }
    }
}
