using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;

namespace Bytex.Backtest.Tests;

// Why: most users backtest on bars, and a bar hides the order in which its high and low were reached. The
// documented replay is open -> nearer extreme -> farther extreme -> close; CloseOnly uses closes alone. Which
// extreme comes first decides whether a take-profit or a stop-loss is hit inside the same bar.
public sealed class BarExecutionTests
{
    [Theory]
    [InlineData(OrderSide.Buy, 101.00, 99.00, 100.50, 100.75)]
    [InlineData(OrderSide.Sell, 101.00, 99.00, 100.50, 99.75)]
    [InlineData(OrderSide.Buy, 100.03, 99.00, 100.00, 100.02)]
    [InlineData(OrderSide.Sell, 101.00, 99.97, 100.00, 99.98)]
    [InlineData(OrderSide.Buy, 100.01, 99.00, 100.00, 100.00)]
    [InlineData(OrderSide.Sell, 101.00, 99.99, 100.00, 100.00)]
    [InlineData(OrderSide.Buy, 100.00, 99.00, 100.00, 100.00)]
    [InlineData(OrderSide.Sell, 101.00, 100.00, 100.00, 100.00)]
    public void Bar_handler_market_order_fills_halfway_toward_the_adverse_extreme(
        OrderSide side, decimal high, decimal low, decimal close, decimal expectedPrice)
    {
        using SimHarness sim = SimHarness.Spot();
        MarketOrder? order = null;
        sim.Strategy.BarHandler = (s, _) => order ??= s.Submit(s.Orders.Market(sim.Id, side, sim.Qty(1m)));
        sim.Bar(60_000, 100.00m, high, low, close)
            .Bar(120_000, close, 103.00m, 99.00m, 102.00m)
            .Run();

        Assert.NotNull(order);
        OrderFilled fill = sim.SingleFill(order);
        Assert.Equal(sim.Px(expectedPrice), fill.LastPx);
        Assert.Equal(Math.Abs(expectedPrice - close), order.Slippage);
        Assert.Equal(order.Slippage, OrderUnpacker.FromEvents(order.Events).Slippage);
        Assert.Equal(Scripted.Ms(60_000), fill.EventTime);
    }

    [Fact]
    public void A_market_order_waiting_for_volume_keeps_the_latest_candle_reference_for_its_fill()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions { BarVolumeShare = 0.1m });
        MarketOrder? order = null;
        sim.Strategy.BarHandler = (s, _) => order ??= s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m)));
        sim.Bar(60_000, 100m, 102m, 99m, 100m, volume: 0m)
            .Bar(120_000, 100m, 105m, 99m, 104m, volume: 0m)
            .Bar(180_000, 110m, 112m, 108m, 111m, volume: 20m)
            .Run();

        Assert.NotNull(order);
        OrderFilled fill = sim.SingleFill(order);
        Assert.Equal(sim.Px(110m), fill.LastPx);
        Assert.Equal(104m, fill.FillReferencePrice);
        Assert.Equal(6m, order.Slippage);
        Assert.Equal(6m, OrderUnpacker.FromEvents(order.Events).Slippage);
    }

    // A market order filled in parts can carry a different candle close on each fill. Each part slipped by its own
    // price less its own close, so the order's slippage is those amounts weighted by size - not the average price less
    // whichever close came last.
    [Fact]
    public void A_market_order_filled_against_two_candle_closes_reports_the_size_weighted_slippage_of_its_fills()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions { BarVolumeShare = 0.1m });
        MarketOrder? order = null;
        sim.Strategy.BarHandler = (s, _) => order ??= s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m)));
        sim.Bar(60_000, 100m, 110m, 99m, 100m, volume: 5m)   // 0.5 at 105, halfway from the close 100 to the high
            .Bar(120_000, 100m, 105m, 99m, 104m, volume: 0m) // nothing to take; the order now refers to the close 104
            .Bar(180_000, 110m, 112m, 108m, 111m, volume: 20m) // the other 0.5 at the open, 110
            .Run();

        Assert.NotNull(order);
        IReadOnlyList<OrderFilled> fills = sim.Fills(order);
        Assert.Equal(2, fills.Count);
        Assert.Equal((sim.Px(105m), 100m), (fills[0].LastPx, fills[0].FillReferencePrice));
        Assert.Equal((sim.Px(110m), 104m), (fills[1].LastPx, fills[1].FillReferencePrice));

        // (0.5 * (105 - 100) + 0.5 * (110 - 104)) / 1 = 5.5 per unit.
        Assert.Equal(5.5m, order.Slippage);
        Assert.Equal(5.5m, OrderUnpacker.FromEvents(order.Events).Slippage);
    }

    [Fact]
    public void Close_only_fills_that_both_slip_adversely_never_report_the_order_as_price_improvement()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions { BarVolumeShare = 0.1m, BarExecution = BarExecutionMode.CloseOnly });
        MarketOrder? order = null;
        sim.Strategy.BarHandler = (s, _) => order ??= s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m)));
        sim.Bar(60_000, 100m, 110m, 99m, 100m, volume: 5m)   // 0.5 at 105 against the close 100
            .Bar(120_000, 150m, 220m, 150m, 200m, volume: 5m) // 0.5 at 210 against the close 200
            .Run();

        Assert.NotNull(order);
        IReadOnlyList<OrderFilled> fills = sim.Fills(order);
        Assert.Equal(2, fills.Count);
        Assert.Equal((sim.Px(105m), 100m), (fills[0].LastPx, fills[0].FillReferencePrice));
        Assert.Equal((sim.Px(210m), 200m), (fills[1].LastPx, fills[1].FillReferencePrice));

        // (0.5 * 5 + 0.5 * 10) / 1 = 7.5 per unit, adverse.
        Assert.Equal(7.5m, order.Slippage);
        Assert.Equal(7.5m, OrderUnpacker.FromEvents(order.Events).Slippage);
    }

    [Fact]
    public void Partial_spot_fill_reports_the_original_estimate_actual_spend_and_fee()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions { BarVolumeShare = 0.1m, FeeModel = new FixedFeeModel(new Money(0.25m, Currencies.USDT)) });
        MarketOrder? order = null;
        sim.Strategy.BarHandler = (s, bar) =>
        {
            if (order is not null)
            {
                return;
            }
            order = s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m));
            order.SetSizingReferencePrice(bar.Close.Value);
            s.Submit(order);
        };
        sim.Bar(60_000, 100m, 102m, 98m, 100m, volume: 0m)
            .Bar(120_000, 104m, 108m, 102m, 106m, volume: 5m)
            .Run();

        OrderReportRow row = Assert.Single(sim.Engine.GetResult().Orders);
        Assert.Equal(0.5m, row.FilledQuantity.Value);
        Assert.Equal(100m, row.SizingReferencePrice);
        Assert.Equal(new Money(100m, Currencies.USDT), row.EstimatedQuoteNotional);
        Assert.Equal(new Money(52m, Currencies.USDT), row.ExecutedQuoteNotional);
        Assert.Equal(new Money(0.25m, Currencies.USDT), row.QuoteCommission);
        Assert.Equal(100m, OrderReportRow.From(order!).SizingReferencePrice);
        Assert.Equal(100m, OrderUnpacker.FromEvents(order!.Events).InitEvent.SizingReferencePrice);
        Assert.Throws<InvalidOperationException>(() => order.SetSizingReferencePrice(106m));
    }

    [Theory]
    [InlineData(99.00, 99.50)] // low trades through the limit
    [InlineData(99.50, 99.50)] // low only touches it; the default fill model fills on touch
    public void Resting_buy_limit_fills_at_its_own_price_when_the_bar_low_reaches_it(decimal low, decimal limit)
    {
        using SimHarness sim = SimHarness.Spot();
        LimitOrder? order = null;
        sim.Bar(60_000, 100.00m, 100.00m, 100.00m, 100.00m)
            .At(90_000, s => order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(limit))))
            .Bar(120_000, 100.00m, 101.00m, low, 100.50m)
            .Run();

        OrderFilled fill = sim.SingleFill(order!);
        Assert.Equal(sim.Px(limit), fill.LastPx);
        Assert.Equal(LiquiditySide.Maker, fill.LiquiditySide);
        Assert.Equal(Scripted.Ms(120_000), fill.EventTime);
    }

    [Fact]
    public void Resting_limit_is_untouched_by_a_bar_whose_range_stays_away_from_it()
    {
        using SimHarness sim = SimHarness.Spot();
        LimitOrder? order = null;
        sim.Bar(60_000, 100.00m, 100.00m, 100.00m, 100.00m)
            .At(90_000, s => order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(99.50m))))
            .Bar(120_000, 100.00m, 101.00m, 99.51m, 100.50m)
            .Run();

        Assert.Equal(OrderStatus.Accepted, order!.Status);
    }

    [Fact]
    public void Close_only_mode_ignores_the_bar_range_so_an_intrabar_dip_does_not_fill_a_limit()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions { BarExecution = BarExecutionMode.CloseOnly });
        LimitOrder? order = null;
        sim.Bar(60_000, 100.00m, 100.00m, 100.00m, 100.00m)
            .At(90_000, s => order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(99.50m))))
            .Bar(120_000, 100.00m, 101.00m, 99.00m, 100.50m) // low is through the limit, close is not
            .Run();

        Assert.Equal(OrderStatus.Accepted, order!.Status);
        Assert.Empty(sim.Fills(order));
    }

    [Fact]
    public void Close_only_mode_fills_a_limit_when_the_close_itself_is_through_it()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions { BarExecution = BarExecutionMode.CloseOnly });
        LimitOrder? order = null;
        sim.Bar(60_000, 100.00m, 100.00m, 100.00m, 100.00m)
            .At(90_000, s => order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(99.50m))))
            .Bar(120_000, 100.00m, 101.00m, 99.00m, 99.20m)
            .Run();

        Assert.Equal(sim.Px(99.50m), sim.SingleFill(order!).LastPx);
    }

    [Fact]
    public void Stop_order_fills_at_the_open_when_the_bar_gaps_open_beyond_its_trigger()
    {
        using SimHarness sim = SimHarness.Spot();
        StopMarketOrder? order = null;
        sim.Bar(60_000, 100.00m, 100.00m, 100.00m, 100.00m)
            .At(90_000, s => order = s.Submit(s.Orders.StopMarket(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(101.00m))))
            .Bar(120_000, 102.00m, 103.00m, 101.50m, 102.50m)
            .Run();

        Assert.Equal(sim.Px(102.00m), sim.SingleFill(order!).LastPx);
    }

    [Theory]
    // Long from 100.00 with a take-profit at 100.80 and a stop-loss at 96.00, linked one-cancels-other.
    [InlineData(100.00, 101.00, 99.50, 100.90, "take-profit")] // only the take-profit is inside the bar
    [InlineData(100.00, 100.50, 95.00, 95.50, "stop-loss")] // only the stop-loss is inside the bar
    [InlineData(100.00, 105.00, 95.50, 104.00, "stop-loss")] // both inside; low is 4.50 from the open, high 5.00: low first
    [InlineData(100.00, 101.00, 95.00, 96.00, "take-profit")] // both inside; high is 1.00 from the open, low 5.00: high first
    public void Linked_exits_inside_one_bar_resolve_in_the_order_open_nearer_extreme_farther_extreme(decimal open, decimal high, decimal low, decimal close, string expected)
    {
        Assert.Equal(expected, ResolveExitInsideBar(open, high, low, close));
    }

    [Theory]
    [InlineData(100.00, 101.00, 95.00, 100.50, "take-profit")] // closes up, yet the high (1.00 away) is nearer than the low (5.00)
    [InlineData(100.00, 105.00, 95.50, 99.00, "stop-loss")] // closes down, yet the low (4.50 away) is nearer than the high (5.00)
    public void Nearer_extreme_is_visited_first_even_when_the_candle_closes_in_the_other_direction(decimal open, decimal high, decimal low, decimal close, string expected)
    {
        Assert.Equal(expected, ResolveExitInsideBar(open, high, low, close));
    }

    [Fact]
    public void Stop_triggered_inside_a_bar_fills_at_its_trigger_price_not_at_the_bars_high()
    {
        // FillModel documents that with probFillOnStop = 1 a triggered stop fills at the trigger price.
        // The bar opens below the trigger and trades continuously up through 101.00 on its way to 103.00.
        using SimHarness sim = SimHarness.Spot();
        StopMarketOrder? order = null;
        sim.Bar(60_000, 100.00m, 100.00m, 100.00m, 100.00m)
            .At(90_000, s => order = s.Submit(s.Orders.StopMarket(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(101.00m))))
            .Bar(120_000, 100.00m, 103.00m, 99.80m, 102.00m)
            .Run();

        Assert.Equal(sim.Px(101.00m), sim.SingleFill(order!).LastPx);
    }

    [Fact]
    public void Buy_if_touched_order_triggered_inside_a_bar_does_not_fill_below_its_trigger_at_the_bars_low()
    {
        // The bar trades down through 99.50 to 98.00. The order becomes a market order at 99.50; buying the exact low
        // of the bar is look-ahead optimism.
        using SimHarness sim = SimHarness.Spot();
        MarketIfTouchedOrder? order = null;
        sim.Bar(60_000, 100.00m, 100.00m, 100.00m, 100.00m)
            .At(90_000, s => order = s.Submit(s.Orders.MarketIfTouched(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(99.50m))))
            .Bar(120_000, 100.00m, 100.20m, 98.00m, 99.00m)
            .Run();

        Assert.Equal(sim.Px(99.50m), sim.SingleFill(order!).LastPx);
    }

    /// <summary>
    /// Opens a long at 100.00, places a linked take-profit (100.80) and stop-loss (96.00), replays one bar and
    /// reports which exit was filled.
    /// </summary>
    private static string ResolveExitInsideBar(decimal open, decimal high, decimal low, decimal close)
    {
        using SimHarness sim = SimHarness.Spot();
        OrderList? exits = null;
        sim.Bar(60_000, 100.00m, 100.00m, 100.00m, 100.00m)
            .At(90_000, s =>
            {
                s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m)));
                exits = s.SubmitList(Contingent.SellExitPair(s, sim.Id, sim.Qty(1m), sim.Px(100.80m), sim.Px(96.00m)));
            })
            .Bar(120_000, open, high, low, close)
            .Run();

        Order takeProfit = exits!.Orders[0];
        Order stopLoss = exits.Orders[1];
        return (takeProfit.Status, stopLoss.Status) switch
        {
            (OrderStatus.Filled, OrderStatus.Canceled) => "take-profit",
            (OrderStatus.Canceled, OrderStatus.Filled) => "stop-loss",
            _ => $"take-profit {takeProfit.Status}, stop-loss {stopLoss.Status}",
        };
    }
}
