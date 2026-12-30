using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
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

    [Fact]
    public void Provisional_revision_bar_does_not_fill_a_resting_limit_order()
    {
        using SimHarness sim = SimHarness.Spot();
        LimitOrder? order = null;
        sim.Quote(10_000, 100.00m, 101.00m)
            .At(20_000, s => order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(95.00m))));
        sim.Engine.AddData([Scripted.Bar(sim.Instrument, 30_000, 100.00m, 101.00m, 80.00m, 99.00m) with { IsRevision = true }]);
        sim.Run();

        Assert.Equal(OrderStatus.Accepted, order!.Status);
    }

    [Fact]
    public void Provisional_finer_revision_bar_does_not_suppress_subsequent_closed_coarser_bar()
    {
        using SimHarness sim = SimHarness.Spot();
        LimitOrder? order = null;
        CandleSeries fiveMin = new(sim.Id, new SamplingRule(5, SamplingMethod.Minute, PriceType.Last));
        UnixNanos close = Scripted.Ms(300_000);
        sim.Quote(10_000, 100.00m, 101.00m)
            .At(20_000, s => order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(95.00m))));
        sim.Engine.AddData([
            Scripted.Bar(sim.Instrument, 30_000, 100.00m, 101.00m, 99.00m, 100.00m) with { IsRevision = true },
            new Bar(fiveMin, sim.Px(100.00m), sim.Px(101.00m), sim.Px(90.00m), sim.Px(98.00m), sim.Qty(10m), close, close),
        ]);
        sim.Run();

        Assert.Equal(OrderStatus.Filled, order!.Status);
    }

    [Fact]
    public void Provisional_revision_bar_does_not_consume_or_inflate_bar_volume_share_budget()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions
        {
            FillSizing = FillSizing.AvailableSize,
            BarVolumeShare = 0.25m,
        });
        LimitOrder? order = null;
        sim.Quote(10_000, 100.00m, 101.00m)
            .At(20_000, s => order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(10m), sim.Px(95.00m))));
        sim.Engine.AddData([
            Scripted.Bar(sim.Instrument, 30_000, 100.00m, 101.00m, 90.00m, 95.00m, volume: 40m) with { IsRevision = true },
            Scripted.Bar(sim.Instrument, 60_000, 100.00m, 101.00m, 90.00m, 95.00m, volume: 8m),
        ]);
        sim.Run();

        Assert.Equal(sim.Qty(2m), order!.FilledQuantity);
    }

    [Fact]
    public void Provisional_revision_bar_does_not_advance_module_clock_or_drain_inflight_commands()
    {
        ClockSpy spy = new();
        using SimHarness sim = SimHarness.Spot(new SimOptions
        {
            LatencyModel = LatencyModel.Uniform(TimeSpan.FromMilliseconds(10_000)),
            Modules = [spy],
        });
        LimitOrder? order = null;
        // Forming candle stamped with its future close (60_000) arriving mid-minute (25_000),
        // matching live adapter conventions.
        Bar forming = Scripted.Bar(sim.Instrument, 60_000, 100.00m, 101.00m, 99.00m, 100.50m) with
        {
            CreatedTime = Scripted.Ms(25_000),
            IsRevision = true,
        };
        sim.Quote(10_000, 100.00m, 101.00m)
            .At(20_000, s => order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(95.00m))))
            .Quote(26_000, 100.00m, 101.00m)
            .At(26_000, s => s.Note("status " + order!.Status))
            .Quote(31_000, 100.00m, 101.00m)
            .At(31_000, s => s.Note("status " + order!.Status));
        sim.Engine.AddData([forming]);
        sim.Run();

        Assert.Contains("26000|status Initialized", sim.Strategy.Journal);
        Assert.Contains("31000|status Accepted", sim.Strategy.Journal);
        Assert.DoesNotContain(Scripted.Ms(60_000).Value, spy.Seen);
    }

    private sealed class ClockSpy : ISimulationModule
    {
        public List<long> Seen { get; } = [];

        public string Name => "clock-spy";

        public void OnTime(UnixNanos now, ISimulatedVenueState venue) => Seen.Add(now.Value);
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
