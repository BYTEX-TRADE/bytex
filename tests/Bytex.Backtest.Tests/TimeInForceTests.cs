using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;

namespace Bytex.Backtest.Tests;

// Why: time in force changes what happens to the part of an order that cannot trade now. The documented rules:
// IOC/FOK that cannot fill on arrival are cancelled, GTD expires at its time, at-the-open/close fill on the next
// bar's open or close.
public sealed class TimeInForceTests
{
    [Theory]
    [InlineData(TimeInForce.Ioc)]
    [InlineData(TimeInForce.Fok)]
    public void Immediate_order_that_cannot_fill_on_arrival_is_cancelled_and_never_rests(TimeInForce tif)
    {
        using SimHarness sim = SimHarness.Spot();
        LimitOrder? order = null;
        sim.Quote(1000, 100.00m, 100.10m)
            .At(1500, s => order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(99.50m), tif)))
            .Quote(2000, 99.00m, 99.10m) // would have filled a resting order
            .Run();

        Assert.Equal(OrderStatus.Canceled, order!.Status);
        Assert.Equal("Initialized,Submitted,Accepted,Canceled", SimHarness.EventNames(order));
        Assert.Equal(Scripted.Ms(1500), order.TsClosed);
        Assert.Empty(sim.Fills(order));
    }

    [Theory]
    [InlineData(TimeInForce.Ioc)]
    [InlineData(TimeInForce.Fok)]
    public void Immediate_order_that_crosses_on_arrival_fills_in_full_as_taker(TimeInForce tif)
    {
        using SimHarness sim = SimHarness.Spot();
        LimitOrder? order = null;
        sim.Quote(1000, 100.00m, 100.10m)
            .At(1500, s => order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(100.20m), tif)))
            .Quote(2000, 100.00m, 100.10m)
            .Run();

        OrderFilled fill = sim.SingleFill(order!);
        Assert.Equal(sim.Px(100.10m), fill.LastPx);
        Assert.Equal(sim.Qty(1m), fill.LastQty);
        Assert.Equal(LiquiditySide.Taker, fill.LiquiditySide);
    }

    [Fact]
    public void Gtd_order_fills_normally_before_its_expiry()
    {
        using SimHarness sim = SimHarness.Spot();
        LimitOrder? order = null;
        sim.Quote(1000, 100.00m, 100.10m)
            .At(1500, s => order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(99.50m), TimeInForce.Gtd, Scripted.Ms(5000))))
            .Quote(2000, 99.30m, 99.40m)
            .Run();

        Assert.Equal(OrderStatus.Filled, order!.Status);
        Assert.Equal(sim.Px(99.50m), sim.SingleFill(order).LastPx);
    }

    [Fact]
    public void Gtd_order_expires_at_its_time_and_a_later_crossing_quote_cannot_fill_it()
    {
        using SimHarness sim = SimHarness.Spot();
        LimitOrder? order = null;
        sim.Quote(1000, 100.00m, 100.10m)
            .At(1500, s => order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(99.50m), TimeInForce.Gtd, Scripted.Ms(2500))))
            .Quote(2000, 100.00m, 100.10m)
            .Quote(3000, 99.30m, 99.40m)
            .Run();

        Assert.Equal(OrderStatus.Expired, order!.Status);
        Assert.Equal("Initialized,Submitted,Accepted,Expired", SimHarness.EventNames(order));
        Assert.Empty(sim.Fills(order));
        Assert.Equal(0, sim.Exchange.OpenOrderCount);
    }

    [Fact]
    public void Gtd_order_expires_exactly_at_the_expiry_timestamp_not_one_tick_later()
    {
        // Expiry 2000 and a crossing quote stamped 2000: the order is already expired at that instant.
        using SimHarness sim = SimHarness.Spot();
        LimitOrder? order = null;
        sim.Quote(1000, 100.00m, 100.10m)
            .At(1500, s => order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(99.50m), TimeInForce.Gtd, Scripted.Ms(2000))))
            .Quote(2000, 99.30m, 99.40m)
            .Run();

        Assert.Equal(OrderStatus.Expired, order!.Status);
        Assert.Equal(Scripted.Ms(2000), order.TsClosed);
    }

    [Fact]
    public void Gtd_stop_order_expires_like_any_other_resting_order()
    {
        using SimHarness sim = SimHarness.Spot();
        StopMarketOrder? order = null;
        sim.Quote(1000, 100.00m, 100.10m)
            .At(1500, s => order = s.Submit(s.Orders.StopMarket(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(101.00m), timeInForce: TimeInForce.Gtd, expireTime: Scripted.Ms(2500))))
            .Quote(3000, 101.50m, 101.60m)
            .Run();

        Assert.Equal(OrderStatus.Expired, order!.Status);
        Assert.Empty(sim.Fills(order));
    }

    [Fact]
    public void Day_order_works_like_a_resting_order_within_the_same_day()
    {
        using SimHarness sim = SimHarness.Spot();
        LimitOrder? order = null;
        sim.Quote(1000, 100.00m, 100.10m)
            .At(1500, s => order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(99.50m), TimeInForce.Day)))
            .Quote(3_600_000, 99.30m, 99.40m) // one hour later, same UTC day
            .Run();

        Assert.Equal(sim.Px(99.50m), sim.SingleFill(order!).LastPx);
    }

    [Fact]
    public void Day_order_is_not_filled_three_days_after_it_was_placed()
    {
        // Whatever session calendar a venue uses, "day" cannot span three calendar days.
        using SimHarness sim = SimHarness.Spot();
        LimitOrder? order = null;
        sim.Quote(1000, 100.00m, 100.10m)
            .At(1500, s => order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(99.50m), TimeInForce.Day)))
            .Quote(3L * 86_400_000L, 99.30m, 99.40m)
            .Run();

        Assert.Empty(sim.Fills(order!));
        Assert.Equal(OrderStatus.Expired, order!.Status);
    }

    [Fact]
    public void At_the_open_order_waits_for_the_next_bar_and_fills_at_its_open()
    {
        using SimHarness sim = SimHarness.Spot();
        MarketToLimitOrder? order = null;
        sim.Bar(60_000, 100.00m, 101.00m, 99.00m, 100.50m)
            .At(90_000, s => order = s.Submit(s.Orders.MarketToLimit(sim.Id, OrderSide.Buy, sim.Qty(1m), TimeInForce.AtTheOpen)))
            .At(100_000, s => s.Note("status " + order!.Status)) // a price exists, yet the order must wait for the open
            .Bar(120_000, 102.00m, 104.00m, 101.00m, 103.00m)
            .Run();

        Assert.Contains("100000|status Accepted", sim.Strategy.Journal);
        OrderFilled fill = sim.SingleFill(order!);
        Assert.Equal(sim.Px(102.00m), fill.LastPx);
        Assert.Equal(Scripted.Ms(120_000), fill.EventTime);
        Assert.Equal(LiquiditySide.Taker, fill.LiquiditySide);
    }

    [Fact]
    public void At_the_close_order_waits_for_the_next_bar_and_fills_at_its_close()
    {
        using SimHarness sim = SimHarness.Spot();
        MarketToLimitOrder? order = null;
        sim.Bar(60_000, 100.00m, 101.00m, 99.00m, 100.50m)
            .At(90_000, s => order = s.Submit(s.Orders.MarketToLimit(sim.Id, OrderSide.Sell, sim.Qty(1m), TimeInForce.AtTheClose)))
            .Bar(120_000, 102.00m, 104.00m, 101.00m, 103.00m)
            .Run();

        Assert.Equal(sim.Px(103.00m), sim.SingleFill(order!).LastPx);
    }

    [Fact]
    public void Limit_on_open_order_never_fills_at_a_price_worse_than_its_limit()
    {
        // Buy limit 99.00 at-the-open; the next bar opens at 102.00 and never trades below 101.00.
        using SimHarness sim = SimHarness.Spot();
        LimitOrder? order = null;
        sim.Bar(60_000, 100.00m, 101.00m, 99.50m, 100.50m)
            .At(90_000, s => order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(99.00m), TimeInForce.AtTheOpen)))
            .Bar(120_000, 102.00m, 104.00m, 101.00m, 103.00m)
            .Run();

        Assert.All(sim.Fills(order!), fill => Assert.True(fill.LastPx <= new Price(99.00m, 2), $"filled at {fill.LastPx}"));
    }

    [Fact]
    public void Day_order_expires_at_the_first_bar_of_the_next_day_and_not_before()
    {
        using SimHarness sim = SimHarness.Spot();
        LimitOrder? order = null;
        sim.Quote(1000, 100.00m, 100.10m)
            .At(1500, s => order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(99.50m), TimeInForce.Day)))
            .Quote(86_399_000, 100.00m, 100.10m)  // last second of the same UTC day: still working
            .Quote(86_400_500, 99.30m, 99.40m)    // the next day, at a price that would have filled it
            .Run();

        Assert.Empty(sim.Fills(order!));
        Assert.Equal(OrderStatus.Expired, order!.Status);
        Assert.Equal(Scripted.Ms(86_400_500), order.TsClosed);
    }

    [Fact]
    public void Day_order_that_fills_on_its_own_day_is_not_touched_by_the_rollover()
    {
        using SimHarness sim = SimHarness.Spot();
        LimitOrder? order = null;
        sim.Quote(1000, 100.00m, 100.10m)
            .At(1500, s => order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(99.50m), TimeInForce.Day)))
            .Quote(80_000_000, 99.30m, 99.40m)
            .Quote(3L * 86_400_000L, 99.30m, 99.40m)
            .Run();

        Assert.Equal(sim.Px(99.50m), sim.SingleFill(order!).LastPx);
        Assert.Equal(OrderStatus.Filled, order!.Status);
    }

    [Fact]
    public void Limit_on_open_order_waits_for_the_next_bar_open_even_when_marketable_on_arrival()
    {
        // A buy limit at 105.00 submitted when the last quote/bar is 100.50 is marketable right now,
        // yet AtTheOpen must wait for the next bar's open (102.00) rather than filling on arrival.
        using SimHarness sim = SimHarness.Spot();
        LimitOrder? order = null;
        sim.Bar(60_000, 100.00m, 101.00m, 99.50m, 100.50m)
            .At(90_000, s => order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(105.00m), TimeInForce.AtTheOpen)))
            .At(100_000, s => s.Note("status " + order!.Status))
            .Bar(120_000, 102.00m, 104.00m, 101.00m, 103.00m)
            .Run();

        Assert.Contains("100000|status Accepted", sim.Strategy.Journal);
        OrderFilled fill = sim.SingleFill(order!);
        Assert.Equal(sim.Px(102.00m), fill.LastPx);
        Assert.Equal(Scripted.Ms(120_000), fill.EventTime);
        Assert.Equal(OrderStatus.Filled, order!.Status);
    }

    [Fact]
    public void Limit_on_close_order_waits_for_bar_close_instead_of_filling_intrabar()
    {
        // Buy limit at 103.50 AtTheClose submitted when the market is at 110.00 (not marketable on arrival):
        // the next bar opens at 102.00 and dips to 101.00, yet the order must wait for the 103.00 close.
        using SimHarness sim = SimHarness.Spot();
        LimitOrder? order = null;
        sim.Bar(60_000, 109.00m, 111.00m, 108.50m, 110.00m)
            .At(90_000, s => order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(103.50m), TimeInForce.AtTheClose)))
            .Bar(120_000, 102.00m, 104.00m, 101.00m, 103.00m)
            .Run();

        OrderFilled fill = sim.SingleFill(order!);
        Assert.Equal(sim.Px(103.00m), fill.LastPx);
        Assert.Equal(LiquiditySide.Taker, fill.LiquiditySide);
        Assert.Equal(OrderStatus.Filled, order!.Status);
    }

    [Fact]
    public void Auction_limit_order_partially_filled_under_bar_volume_cap_expires_remainder_cleanly()
    {
        // Not marketable on arrival (bar 1 closes at 110.00); bar 2 opens at 102.00 with volume 100
        // (10% BarVolumeShare -> budget 10). The 20-unit AtTheOpen limit order takes 10 at the open
        // and must expire its unfilled remainder instead of hanging orphaned in PartiallyFilled.
        using SimHarness sim = SimHarness.Spot(new SimOptions { BarVolumeShare = 0.10m });
        LimitOrder? order = null;
        sim.Bar(60_000, 109.00m, 111.00m, 108.50m, 110.00m, volume: 100m)
            .At(90_000, s => order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(20m), sim.Px(105.00m), TimeInForce.AtTheOpen)))
            .Bar(120_000, 102.00m, 104.00m, 101.00m, 103.00m, volume: 100m)
            .Bar(180_000, 102.00m, 104.00m, 101.00m, 103.00m, volume: 100m)
            .Run();

        OrderFilled fill = sim.SingleFill(order!);
        Assert.Equal(sim.Qty(10m), fill.LastQty);
        Assert.Equal(sim.Px(102.00m), fill.LastPx);
        Assert.Equal(OrderStatus.Expired, order!.Status);
        Assert.Equal(0, sim.Exchange.OpenOrderCount);
    }

    [Fact]
    public void Auction_limit_order_with_zero_bar_volume_expires_instead_of_hanging_orphaned()
    {
        // Not marketable on arrival (bar 1 closes at 110.00); bar 2 opens at 102.00 with zero volume.
        using SimHarness sim = SimHarness.Spot(new SimOptions { BarVolumeShare = 0.10m });
        LimitOrder? order = null;
        sim.Bar(60_000, 109.00m, 111.00m, 108.50m, 110.00m, volume: 100m)
            .At(90_000, s => order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(10m), sim.Px(105.00m), TimeInForce.AtTheOpen)))
            .Bar(120_000, 102.00m, 104.00m, 101.00m, 103.00m, volume: 0m)
            .Run();

        Assert.Empty(sim.Fills(order!));
        Assert.Equal(OrderStatus.Expired, order!.Status);
        Assert.Equal(0, sim.Exchange.OpenOrderCount);
    }

    [Fact]
    public void Auction_market_to_limit_order_partially_filled_under_bar_volume_cap_expires_remainder_without_resting()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions { BarVolumeShare = 0.10m });
        MarketToLimitOrder? order = null;
        sim.Bar(60_000, 100.00m, 101.00m, 99.50m, 100.50m, volume: 100m)
            .At(90_000, s => order = s.Submit(s.Orders.MarketToLimit(sim.Id, OrderSide.Buy, sim.Qty(20m), TimeInForce.AtTheOpen)))
            .Bar(120_000, 102.00m, 104.00m, 101.00m, 103.00m, volume: 100m)
            .Bar(180_000, 101.00m, 102.00m, 100.00m, 101.50m, volume: 1_000m)
            .Run();

        OrderFilled fill = sim.SingleFill(order!);
        Assert.Equal(sim.Qty(10m), fill.LastQty);
        Assert.Equal(sim.Px(102.00m), fill.LastPx);
        Assert.Equal(OrderStatus.Expired, order!.Status);
        Assert.Equal(0, sim.Exchange.OpenOrderCount);
    }

    [Fact]
    public void At_the_close_order_fills_under_close_only_bar_execution_mode()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions { BarExecution = BarExecutionMode.CloseOnly });
        MarketToLimitOrder? order = null;
        sim.Bar(60_000, 100.00m, 101.00m, 99.00m, 100.50m)
            .At(90_000, s => order = s.Submit(s.Orders.MarketToLimit(sim.Id, OrderSide.Sell, sim.Qty(1m), TimeInForce.AtTheClose)))
            .Bar(120_000, 102.00m, 104.00m, 101.00m, 103.00m)
            .Run();

        OrderFilled fill = sim.SingleFill(order!);
        Assert.Equal(sim.Px(103.00m), fill.LastPx);
        Assert.Equal(OrderStatus.Filled, order!.Status);
    }
}
