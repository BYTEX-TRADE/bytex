using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;

namespace Bytex.Backtest.Tests;

// Why: a venue gives a hold back when an order is over, and a strategy answers that news by placing the next order.
// The account it is judged against has to have heard first.
public sealed class HoldReleaseOrderTests
{
    [Fact]
    public void An_order_sent_from_the_cancel_callback_can_spend_what_the_cancel_released()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions { StartingBalances = [new Money(1_000m, Currencies.USDT)] });
        Order? first = null;
        Order? next = null;
        sim.Strategy.OrderHandler = (s, e) =>
        {
            if (e is OrderCanceled && next is null)
            {
                next = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(9m), sim.Px(100.5m)));
            }
        };
        sim.Quote(1000, 101m, 101.1m)
            .At(1200, s => first = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(9m), sim.Px(100m))))
            .At(1500, s => s.Cancel(first!))
            .Quote(2000, 101m, 101.1m)
            .Run();

        Assert.Equal(OrderStatus.Accepted, next!.Status);
    }

    [Fact]
    public void An_order_sent_from_the_expiry_callback_can_spend_what_the_expiry_released()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions { StartingBalances = [new Money(1_000m, Currencies.USDT)] });
        Order? next = null;
        sim.Strategy.OrderHandler = (s, e) =>
        {
            if (e is OrderExpired && next is null)
            {
                next = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(9m), sim.Px(100m)));
            }
        };
        sim.Quote(1000, 101m, 101.1m)
            .At(1200, s => s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(9m), sim.Px(100m), TimeInForce.Gtd, Scripted.Ms(1500))))
            .Quote(2000, 101m, 101.1m)
            .Run();

        Assert.Equal(OrderStatus.Accepted, next!.Status);
    }

    [Fact]
    public void An_order_sent_from_the_amend_callback_can_spend_what_the_smaller_amend_released()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions { StartingBalances = [new Money(1_000m, Currencies.USDT)] });
        Order? first = null;
        Order? next = null;
        sim.Strategy.OrderHandler = (s, e) =>
        {
            if (e is OrderUpdated && next is null)
            {
                next = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(8m), sim.Px(100m)));
            }
        };
        sim.Quote(1000, 101m, 101.1m)
            .At(1200, s => first = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(9m), sim.Px(100m))))
            .At(1500, s => s.Modify(first!, quantity: sim.Qty(1m)))
            .Quote(2000, 101m, 101.1m)
            .Run();

        Assert.Equal(OrderStatus.Accepted, next!.Status);
    }

    [Fact]
    public void An_order_sent_when_a_filled_target_withdraws_its_stop_can_spend_the_proceeds()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions { StartingBalances = [new Money(1_000m, Currencies.USDT)] });
        Order? next = null;
        sim.Strategy.OrderHandler = (s, e) =>
        {
            if (e is OrderCanceled && next is null)
            {
                next = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(9m), sim.Px(100m)));
            }
        };
        sim.Quote(1000, 99.9m, 100m)
            .At(1200, s => s.SubmitList(s.Orders.BracketOrder(sim.Id, OrderSide.Buy, sim.Qty(9m), sim.Px(90m), sim.Px(105m))))
            .Quote(2000, 106m, 106.1m, 100m)
            .Run();

        Assert.Equal(OrderStatus.Accepted, next!.Status);
    }
}
