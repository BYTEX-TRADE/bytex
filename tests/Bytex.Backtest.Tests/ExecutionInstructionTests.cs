using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Orders;

namespace Bytex.Backtest.Tests;

// Why: post-only and reduce-only are promises the venue makes to the strategy. Documented behaviour: a post-only
// order that would cross is rejected; a reduce-only order that would open or increase a position is rejected.
public sealed class ExecutionInstructionTests
{
    [Theory]
    [InlineData(OrderSide.Buy, 100.10)] // at the ask
    [InlineData(OrderSide.Buy, 100.50)] // through the ask
    [InlineData(OrderSide.Sell, 100.00)] // at the bid
    [InlineData(OrderSide.Sell, 99.00)] // through the bid
    public void Post_only_order_that_would_cross_is_rejected_and_never_trades(OrderSide side, decimal price)
    {
        using SimHarness sim = SimHarness.Spot();
        LimitOrder? order = null;
        sim.Quote(1000, 100.00m, 100.10m)
            .At(1500, s => order = s.Submit(s.Orders.Limit(sim.Id, side, sim.Qty(1m), sim.Px(price), postOnly: true)))
            .Quote(2000, 100.00m, 100.10m)
            .Run();

        Assert.Equal(OrderStatus.Rejected, order!.Status);
        Assert.Equal("post-only order would have crossed the book", Assert.IsType<OrderRejected>(order.LastEvent).Reason);
        Assert.Empty(sim.Fills(order));
        Assert.Equal(0, sim.Exchange.OpenOrderCount);
    }

    [Fact]
    public void Post_only_order_that_does_not_cross_rests_and_later_fills_as_maker()
    {
        using SimHarness sim = SimHarness.Spot();
        LimitOrder? order = null;
        sim.Quote(1000, 100.00m, 100.10m)
            .At(1500, s => order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(100.05m), postOnly: true)))
            .Quote(2000, 99.90m, 100.00m)
            .Run();

        OrderFilled fill = sim.SingleFill(order!);
        Assert.Equal(sim.Px(100.05m), fill.LastPx);
        Assert.Equal(LiquiditySide.Maker, fill.LiquiditySide);
    }

    [Fact]
    public void Post_only_stop_limit_crossing_current_book_is_accepted_and_rests_as_maker_after_trigger()
    {
        // Market is 100.00 / 100.10. A sell stop-limit triggered at 95.00 with limit 95.50 has a limit below the current
        // bid, which would cross today's book, yet the order does not rest until the bid drops to 95.00. Once triggered
        // at 95.00 / 95.60, its 95.50 offer sits above the 95.00 bid and rests as a maker.
        using SimHarness sim = SimHarness.Spot();
        StopLimitOrder? order = null;
        sim.Quote(1000, 100.00m, 100.10m)
            .At(1500, s => order = s.Submit(s.Orders.StopLimit(sim.Id, OrderSide.Sell, sim.Qty(1m), sim.Px(95.50m), sim.Px(95.00m), postOnly: true)))
            .At(1600, s => s.Note("submitted " + order!.Status))
            .Quote(2000, 95.00m, 95.60m) // triggers at bid 95.00; offer 95.50 > bid 95.00 -> rests
            .At(2500, s => s.Note("triggered " + order!.Status))
            .Quote(3000, 95.60m, 95.70m) // bid rises through 95.50 -> fills as maker
            .Run();

        Assert.Contains("1600|submitted Accepted", sim.Strategy.Journal);
        Assert.Contains("2500|triggered Triggered", sim.Strategy.Journal);
        OrderFilled fill = sim.SingleFill(order!);
        Assert.Equal(sim.Px(95.50m), fill.LastPx);
        Assert.Equal(LiquiditySide.Maker, fill.LiquiditySide);
    }

    [Fact]
    public void Post_only_stop_limit_that_crosses_when_triggered_is_canceled_instead_of_filling_as_taker()
    {
        // Sell stop-limit trigger 95.00, limit 94.50, post-only. When bid drops to 95.00, limit 94.50 crosses the 95.00
        // bid and must be canceled rather than filled as a taker.
        using SimHarness sim = SimHarness.Spot();
        StopLimitOrder? order = null;
        sim.Quote(1000, 100.00m, 100.10m)
            .At(1500, s => order = s.Submit(s.Orders.StopLimit(sim.Id, OrderSide.Sell, sim.Qty(1m), sim.Px(94.50m), sim.Px(95.00m), postOnly: true)))
            .At(1600, s => s.Note("submitted " + order!.Status))
            .Quote(2000, 95.00m, 95.10m)
            .Run();

        Assert.Contains("1600|submitted Accepted", sim.Strategy.Journal);
        Assert.Equal(OrderStatus.Canceled, order!.Status);
        Assert.Contains(order.Events, e => e is OrderTriggered);
        Assert.Empty(sim.Fills(order));
        Assert.Equal(0, sim.Exchange.OpenOrderCount);
    }

    [Fact]
    public void Post_only_limit_if_touched_that_crosses_when_triggered_is_canceled_instead_of_filling_as_taker()
    {
        // Buy LIT trigger 98.00, limit 98.50, post-only. When ask drops to 98.00, limit 98.50 crosses the 98.00 ask
        // and must be canceled rather than filled as a taker.
        using SimHarness sim = SimHarness.Spot();
        LimitIfTouchedOrder? order = null;
        sim.Quote(1000, 100.00m, 100.10m)
            .At(1500, s => order = s.Submit(s.Orders.LimitIfTouched(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(98.50m), sim.Px(98.00m), postOnly: true)))
            .Quote(2000, 97.90m, 98.00m)
            .Run();

        Assert.Equal(OrderStatus.Canceled, order!.Status);
        Assert.Contains(order.Events, e => e is OrderTriggered);
        Assert.Empty(sim.Fills(order));
        Assert.Equal(0, sim.Exchange.OpenOrderCount);
    }

    [Fact]
    public void Post_only_trailing_stop_limit_that_crosses_when_triggered_is_canceled_instead_of_filling_as_taker()
    {
        // Sell trailing stop-limit with trail 1.00 and limit 0.20 below trigger (post-only). At bid 100.00, trigger is
        // 99.00 and limit is 98.80. When bid drops to 98.95 it triggers and 98.80 crosses the 98.95 bid -> must cancel.
        using SimHarness sim = SimHarness.Spot();
        TrailingStopLimitOrder? order = null;
        sim.Quote(1000, 100.00m, 100.10m)
            .At(1500, s => order = s.Submit(s.Orders.TrailingStopLimit(sim.Id, OrderSide.Sell, sim.Qty(1m), 1.00m, 0.20m, postOnly: true)))
            .Quote(2000, 98.95m, 99.05m)
            .Run();

        Assert.Equal(OrderStatus.Canceled, order!.Status);
        Assert.Contains(order.Events, e => e is OrderTriggered);
        Assert.Empty(sim.Fills(order));
        Assert.Equal(0, sim.Exchange.OpenOrderCount);
    }

    [Fact]
    public void Post_only_stop_limit_can_be_modified_while_untriggered_but_not_into_crossing_once_triggered()
    {
        using SimHarness sim = SimHarness.Spot();
        StopLimitOrder? order = null;
        sim.Quote(1000, 100.00m, 100.10m)
            .At(1500, s => order = s.Submit(s.Orders.StopLimit(sim.Id, OrderSide.Sell, sim.Qty(1m), sim.Px(100.50m), sim.Px(95.00m), postOnly: true)))
            .At(1600, s => s.Modify(order!, price: sim.Px(95.50m))) // below current bid 100.00, still untriggered -> allowed
            .Quote(2000, 95.00m, 95.60m) // triggers; 95.50 rests above bid 95.00
            .At(2500, s => s.Modify(order!, price: sim.Px(94.90m))) // now resting and crosses bid 95.00 -> rejected
            .Quote(3000, 95.00m, 95.60m)
            .Run();

        Assert.Equal(OrderStatus.Triggered, order!.Status);
        Assert.Equal(sim.Px(95.50m), order.Price);
        OrderModifyRejected rejected = Assert.Single(order.Events.OfType<OrderModifyRejected>());
        Assert.Equal("post-only modification would have crossed the book", rejected.Reason);
    }

    [Fact]
    public void Reduce_only_order_without_a_position_is_rejected()
    {
        using SimHarness sim = SimHarness.Perp();
        MarketOrder? order = null;
        sim.Quote(1000, 50_000.0m, 50_000.1m)
            .At(1500, s => order = s.Submit(s.Orders.Market(sim.Id, OrderSide.Sell, sim.Qty(1m), reduceOnly: true)))
            .Quote(2000, 50_000.0m, 50_000.1m)
            .Run();

        Assert.Equal(OrderStatus.Rejected, order!.Status);
        Assert.Equal("reduce-only order would increase position", Assert.IsType<OrderRejected>(order.LastEvent).Reason);
    }

    [Theory]
    [InlineData(OrderSide.Buy)] // long 1, reduce-only buy would increase it
    [InlineData(OrderSide.Sell)] // short 1, reduce-only sell would increase it
    public void Reduce_only_order_on_the_same_side_as_the_position_is_rejected(OrderSide side)
    {
        using SimHarness sim = SimHarness.Perp();
        MarketOrder? order = null;
        sim.Quote(1000, 50_000.0m, 50_000.1m)
            .At(1100, s => s.Submit(s.Orders.Market(sim.Id, side, sim.Qty(1m))))
            .At(1500, s => order = s.Submit(s.Orders.Market(sim.Id, side, sim.Qty(1m), reduceOnly: true)))
            .Quote(2000, 50_000.0m, 50_000.1m)
            .Run();

        Assert.Equal(OrderStatus.Rejected, order!.Status);
        Assert.Equal(side == OrderSide.Buy ? 1m : -1m, sim.Engine.TradingRuntime.Portfolio.NetPosition(sim.Id));
    }

    [Fact]
    public void Reduce_only_order_against_the_position_fills_and_flattens_it()
    {
        using SimHarness sim = SimHarness.Perp();
        MarketOrder? close = null;
        sim.Quote(1000, 50_000.0m, 50_000.1m)
            .At(1100, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(2m))))
            .At(1500, s => close = s.Submit(s.Orders.Market(sim.Id, OrderSide.Sell, sim.Qty(2m), reduceOnly: true)))
            .Quote(2000, 50_000.0m, 50_000.1m)
            .Run();

        Assert.Equal(OrderStatus.Filled, close!.Status);
        Assert.Equal(0m, sim.Engine.TradingRuntime.Portfolio.NetPosition(sim.Id));
    }

    [Fact]
    public void Reduce_only_order_larger_than_the_position_never_opens_the_opposite_position()
    {
        // Long 1, reduce-only sell 3. Rejecting or clipping to 1 are both acceptable; ending up short 2 is not.
        using SimHarness sim = SimHarness.Perp();
        sim.Quote(1000, 50_000.0m, 50_000.1m)
            .At(1100, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m))))
            .At(1500, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Sell, sim.Qty(3m), reduceOnly: true)))
            .Quote(2000, 50_000.0m, 50_000.1m)
            .Run();

        Assert.True(sim.Engine.TradingRuntime.Portfolio.NetPosition(sim.Id) >= 0m, $"net position is {sim.Engine.TradingRuntime.Portfolio.NetPosition(sim.Id)}");
    }
}
