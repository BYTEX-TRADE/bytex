using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Orders;

namespace Bytex.Backtest.Tests;

// Why: IsActivated is a public lifecycle flag on both trailing stop orders. It must be true as soon
// as the order has begun trailing (its activation price was reached, or it was placed with a trigger
// and no activation price), and it can never be false once the order triggered - a triggered
// trailing stop has necessarily been armed. Before the fix the flag was never set at all:
// Activate() had no callers.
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
        Assert.Equal(sim.Px(104.80m), order.Price);
        Assert.Equal(OrderStatus.Accepted, order.Status);
    }

    [Fact]
    public void A_trailing_stop_with_a_trigger_supplied_up_front_reports_activated_when_its_activation_price_is_touched()
    {
        // The trigger is supplied at creation, so the engine has nothing new to send it when the trail starts.
        // Touching the activation price still has to report the order as activated.
        using SimHarness sim = SimHarness.Spot();
        TrailingStopMarketOrder? order = null;
        bool dormant = true;
        sim.Quote(1000, 100.00m, 100.10m)
            .At(1500, s => order = s.Submit(s.Orders.TrailingStopMarket(sim.Id, OrderSide.Sell, sim.Qty(1m), 1.00m, triggerPrice: sim.Px(105.00m), activationPrice: sim.Px(105.00m))))
            .Quote(2000, 103.00m, 103.10m) // below the activation price: dormant despite the trigger
            .At(2100, _ => dormant = order!.IsActivated)
            .Quote(2500, 106.00m, 106.10m) // touches 105.00 and starts trailing from the supplied trigger
            .Run();

        Assert.False(dormant, "a trailing stop waiting for its activation price is not activated");
        Assert.True(order!.IsActivated, "touching the activation price starts the trail even when the trigger was supplied");
        Assert.Equal(sim.Px(105.00m), order.TriggerPrice);
        Assert.Equal(OrderStatus.Accepted, order.Status);
    }

    [Fact]
    public void A_quantity_amendment_does_not_activate_a_dormant_trailing_stop()
    {
        // The order has a trigger but is still waiting for its activation price, so it has not started
        // trailing: amending its quantity must not report it as activated.
        using SimHarness sim = SimHarness.Spot();
        TrailingStopMarketOrder? order = null;
        sim.Quote(1000, 100.00m, 100.10m)
            .At(1500, s => order = s.Submit(s.Orders.TrailingStopMarket(sim.Id, OrderSide.Sell, sim.Qty(1m), 1.00m, triggerPrice: sim.Px(90.00m), activationPrice: sim.Px(120.00m))))
            .Quote(2000, 100.00m, 100.10m) // never reaches the activation price
            .At(2500, s => s.Modify(order!, quantity: sim.Qty(2m)))
            .Quote(3000, 100.00m, 100.10m) // lets the amendment run
            .Run();

        Assert.Equal(sim.Qty(2m), order!.Quantity);
        Assert.False(order.IsActivated, "an amendment cannot activate an order that is still waiting for its activation price");
        Assert.Equal(sim.Px(90.00m), order.TriggerPrice);
    }

    [Fact]
    public void A_trailing_stop_that_triggers_is_activated_even_when_its_trigger_was_supplied_up_front()
    {
        // A trigger supplied at creation starts the trail at submit, so the flag is true while it works;
        // the trigger itself keeps it true.
        using SimHarness sim = SimHarness.Spot();
        TrailingStopMarketOrder? order = null;
        bool beforeTrigger = false;
        sim.Quote(1000, 100.00m, 100.10m)
            .At(1500, s => order = s.Submit(s.Orders.TrailingStopMarket(sim.Id, OrderSide.Sell, sim.Qty(1m), 1.00m, triggerPrice: sim.Px(99.00m))))
            .Quote(2000, 100.00m, 100.10m)
            .At(2100, _ => beforeTrigger = order!.IsActivated)
            .Quote(3000, 98.00m, 98.10m) // through the trigger
            .Run();

        Assert.True(beforeTrigger, "a trailing stop placed with a trigger has started trailing");
        Assert.True(order!.IsActivated, "a trailing stop that triggered must report activated");
    }
}
