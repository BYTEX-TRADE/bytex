using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Orders;

namespace Bytex.Backtest.Tests;

// Why: a post-only order exists to never take liquidity. An amend that changes only its quantity keeps its price, and
// if that price now meets the other side of the book the amend has to be refused like one that moved the price there,
// not turned into a taker fill.
public sealed class PostOnlyAmendTests
{
    [Fact(Skip = "BUG: #847 - a quantity-only amend fills a post-only order resting at the touch as taker")]
    public void A_quantity_only_amend_never_fills_a_post_only_order_as_taker()
    {
        // The touch never fills a resting order here, so the order is still resting at 100.00 when the ask comes down
        // to it.
        using SimHarness sim = SimHarness.Spot(new SimOptions { FillModel = new FillModel(probFillOnLimit: 0m) });
        LimitOrder? order = null;
        sim.Quote(1000, 99.90m, 100.10m)
            .At(1500, s => order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(100.00m), postOnly: true)))
            .Quote(2000, 99.90m, 100.00m) // the ask comes down to the order's own price
            .At(2500, s => s.Modify(order!, quantity: sim.Qty(2m)))
            .Quote(3000, 99.90m, 100.00m)
            .Run();

        Assert.DoesNotContain(order!.Events.OfType<OrderFilled>(), f => f.LiquiditySide == LiquiditySide.Taker);
        OrderModifyRejected rejected = Assert.Single(order.Events.OfType<OrderModifyRejected>());
        Assert.Equal("post-only modification would have crossed the book", rejected.Reason);
        Assert.Equal(sim.Qty(1m), order.Quantity);
        Assert.Equal(OrderStatus.Accepted, order.Status);
    }

    [Fact]
    public void A_quantity_only_amend_of_a_post_only_order_away_from_the_touch_still_applies()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions { FillModel = new FillModel(probFillOnLimit: 0m) });
        LimitOrder? order = null;
        sim.Quote(1000, 99.90m, 100.10m)
            .At(1500, s => order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(99.50m), postOnly: true)))
            .At(1600, s => s.Modify(order!, quantity: sim.Qty(2m)))
            .Quote(2000, 99.90m, 100.10m)
            .Run();

        Assert.Empty(order!.Events.OfType<OrderModifyRejected>());
        Assert.Equal(sim.Qty(2m), order.Quantity);
        Assert.Equal(OrderStatus.Accepted, order.Status);
    }
}
