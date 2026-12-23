using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Orders;

namespace Bytex.Backtest.Tests;

// Why: IsActivated is a public lifecycle flag on both trailing stop orders. It must be true as soon
// as the order has begun trailing (its activation price was reached), and it can never be false once
// the order triggered - a triggered trailing stop has necessarily been armed. Before the fix the
// flag was never set at all: Activate() had no callers.
public sealed class TrailingStopActivationFlagTests
{
    [Fact]
    public void A_trailing_stop_market_order_reports_activated_when_it_starts_trailing()
    {
        using SimHarness sim = SimHarness.Spot();
        TrailingStopMarketOrder? order = null;
        bool dormant = true;
        sim.Quote(1000, 100.00m, 100.10m)
            .At(1500, s => order = s.Submit(s.Orders.TrailingStopMarket(sim.Id, OrderSide.Sell, sim.Qty(1m), 1.00m, activationPrice: sim.Px(105.00m))))
            .Quote(2000, 103.00m, 103.10m) // below the activation price
            .At(2100, _ => dormant = order!.IsActivated)
            .Quote(2500, 106.00m, 106.10m) // reaches 105.00 and starts trailing from it
            .Run();

        Assert.False(dormant, "a trailing stop waiting for its activation price is not activated");
        Assert.True(order!.IsActivated, "a trailing stop that started trailing is activated");
        Assert.Equal(sim.Px(105.00m), order.TriggerPrice);
        Assert.Equal(OrderStatus.Accepted, order.Status);
    }

    [Fact]
    public void A_trailing_stop_limit_order_reports_activated_when_it_starts_trailing()
    {
        using SimHarness sim = SimHarness.Spot();
        TrailingStopLimitOrder? order = null;
        bool dormant = true;
        sim.Quote(1000, 100.00m, 100.10m)
            .At(1500, s => order = s.Submit(s.Orders.TrailingStopLimit(sim.Id, OrderSide.Sell, sim.Qty(1m), 1.00m, 0.20m, activationPrice: sim.Px(105.00m))))
            .Quote(2000, 103.00m, 103.10m) // below the activation price
            .At(2100, _ => dormant = order!.IsActivated)
            .Quote(2500, 106.00m, 106.10m) // reaches 105.00 and starts trailing from it
            .Run();

        Assert.False(dormant, "a trailing stop waiting for its activation price is not activated");
        Assert.True(order!.IsActivated, "a trailing stop that started trailing is activated");
        Assert.Equal(sim.Px(105.00m), order.TriggerPrice);
    }

    [Fact]
    public void A_trailing_stop_that_triggers_is_activated_even_when_its_trigger_was_supplied_up_front()
    {
        // A trigger supplied at creation starts the trail without an OrderUpdated, so the
        // activation is only observable from the trigger itself.
        using SimHarness sim = SimHarness.Spot();
        TrailingStopMarketOrder? order = null;
        bool beforeTrigger = true;
        sim.Quote(1000, 100.00m, 100.10m)
            .At(1500, s => order = s.Submit(s.Orders.TrailingStopMarket(sim.Id, OrderSide.Sell, sim.Qty(1m), 1.00m, triggerPrice: sim.Px(99.00m))))
            .Quote(2000, 100.00m, 100.10m)
            .At(2100, _ => beforeTrigger = order!.IsActivated)
            .Quote(3000, 98.00m, 98.10m) // through the trigger
            .Run();

        Assert.False(beforeTrigger);
        Assert.True(order!.IsActivated, "a trailing stop that triggered must report activated");
    }
}
