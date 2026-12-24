using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;

namespace Sireadell.FastKnock.Tests;

// End to end through the Engine's own backtest. The weekly move is about 6.5 %, so the steps are near 48,384, 46,768,
// 45,152 and 43,536 and the stop is near 41,920. Closes just under a step fill it: a touch alone does not.
public sealed class StrategyBacktestTests
{
    private static decimal Under(decimal moves) => Market.Step(moves) - 50m;

    private static FillReportRow[] Buys(BacktestResult r) => [.. r.Fills.Where(f => f.Side == OrderSide.Buy)];

    private static FillReportRow[] Sales(BacktestResult r) => [.. r.Fills.Where(f => f.Side == OrderSide.Sell)];

    private static OrderReportRow[] Steps(BacktestResult r) => [.. r.Orders.Where(o => o.Side == OrderSide.Buy)];

    private static void AssertFlatAndQuiet(BacktestResult r)
    {
        Assert.Equal(Buys(r).Sum(f => f.LastQty.Value), Sales(r).Sum(f => f.LastQty.Value));
        Assert.All(r.Orders, o => Assert.True(o.Status is OrderStatus.Filled or OrderStatus.Canceled or OrderStatus.Expired, $"{o.Type} is {o.Status}"));
    }

    [Fact]
    public void Four_equal_steps_are_laid_on_monday_and_risk_one_percent()
    {
        OrderReportRow[] steps = Steps(Market.Run(Market.Bars(Market.Flat(50_000m, 4))));

        Assert.Equal([Market.Step(0.5m), Market.Step(1m), Market.Step(1.5m), Market.Step(2m)], steps.Select(s => s.Price!.Value.Value));
        Assert.All(steps, s => Assert.Equal(Market.Monday, s.CreatedTime.Value));
        decimal loss = steps.Sum(s => s.Quantity.Value * (s.Price!.Value.Value - Market.Step(2.5m)));
        Assert.InRange(loss, 999m, 1_000m);
    }

    [Fact]
    public void A_fast_first_step_pulls_the_three_below()
    {
        // The first step is reached in the candle closing 10 h 45 min (645 minutes) after the start: fast by 11 minutes.
        BacktestResult r = Market.Run(Market.Bars([.. Market.Flat(50_000m, 42), Under(0.5m), Under(0.5m), Under(2m), Under(2m)]));

        Assert.Equal(Market.At(43), Assert.Single(Buys(r)).EventTime.Value);
        Assert.Equal(3, Steps(r).Count(s => s.Status == OrderStatus.Canceled));
    }

    [Fact]
    public void A_slow_first_step_leaves_them_and_the_mirror_control_pulls()
    {
        // One candle later, at 11 h (660 minutes), the same step is slow. Then the second is reached at once: fast.
        List<Bar> bars = Market.Bars([.. Market.Flat(50_000m, 43), Under(0.5m), Under(1m), Under(2m), Under(2m)]);

        Assert.Equal(2, Buys(Market.Run(bars)).Length);
        Assert.Equal(4, Buys(Market.Run(bars, c => c with { Mode = PullMode.NeverPull })).Length);
        Assert.Single(Buys(Market.Run(bars, c => c with { Mode = PullMode.PullSlow })));
    }

    [Fact]
    public void Chance_zero_never_pulls_and_chance_one_always_does()
    {
        List<Bar> bars = Market.Bars([.. Market.Flat(50_000m, 43), Under(0.5m), Under(1m), Under(2m)]);

        Assert.Equal(4, Buys(Market.Run(bars, c => c with { Mode = PullMode.PullRandom, PullChance = 0m })).Length);
        Assert.Single(Buys(Market.Run(bars, c => c with { Mode = PullMode.PullRandom, PullChance = 1m })));
    }

    [Fact]
    public void A_candle_through_all_four_steps_fills_them_before_any_rule_can_act()
    {
        BacktestResult r = Market.Run(Market.Bars(Under(2m), Under(2m)));

        Assert.Equal(4, Buys(r).Length);
        Assert.All(Buys(r), f => Assert.Equal(Market.At(1), f.EventTime.Value));
    }

    [Fact]
    public void The_stop_covers_every_lot_from_the_next_candle_on()
    {
        BacktestResult r = Market.Run(Market.Bars(Under(2m), 40_000m, 40_000m, 40_000m));

        FillReportRow sale = Assert.Single(Sales(r));
        Assert.Equal((Market.At(2), Market.Step(2.5m)), (sale.EventTime.Value, sale.LastPx.Value));
        AssertFlatAndQuiet(r);
    }

    [Fact]
    public void A_candle_that_closes_under_the_stop_after_filling_is_sold_at_the_next_open()
    {
        BacktestResult r = Market.Run(Market.Bars(40_000m, 40_100m, 40_100m));

        FillReportRow sale = Assert.Single(Sales(r));
        Assert.Equal((Market.At(2), 40_000m), (sale.EventTime.Value, sale.LastPx.Value));
        AssertFlatAndQuiet(r);
    }

    [Fact]
    public void Each_lot_is_sold_72_hours_after_its_own_fill()
    {
        // Steps at 00:30 after 48 candles (12 h) and again 12 hours later; both slow. 72 hours are 288 candles.
        BacktestResult r = Market.Run(Market.Bars([.. Market.Flat(50_000m, 47), .. Market.Flat(Under(0.5m), 48), .. Market.Flat(Under(1m), 400)]));

        Assert.Equal([Market.At(48), Market.At(96)], Buys(r).Select(f => f.EventTime.Value));
        Assert.Equal([Market.At(48 + 288 + 1), Market.At(96 + 288 + 1)], Sales(r).Select(f => f.EventTime.Value));
        AssertFlatAndQuiet(r);
    }

    [Fact]
    public void A_venue_that_answers_late_changes_nothing_but_the_wait()
    {
        // Cancels are confirmed 0.2 seconds later here, so each sale waits for the confirmation of its stop's cancel.
        List<Bar> bars = Market.Bars([.. Market.Flat(50_000m, 47), .. Market.Flat(Under(0.5m), 48), .. Market.Flat(Under(1m), 400)]);

        BacktestResult late = Market.Run(bars, latency: TimeSpan.FromMilliseconds(200));

        Assert.Equal(Market.Run(bars).Fills.Select(f => (f.Side, f.LastQty.Value, f.LastPx.Value)), late.Fills.Select(f => (f.Side, f.LastQty.Value, f.LastPx.Value)));
        Assert.Equal(4, late.Fills.Count);
        AssertFlatAndQuiet(late);
    }

    [Fact]
    public void Steps_not_reached_by_friday_midnight_are_gone()
    {
        // Friday 00:00 is 384 candles after the start. The price falls in the candle after it.
        BacktestResult r = Market.Run(Market.Bars([.. Market.Flat(50_000m, 384), Under(2m), Under(2m)]));

        Assert.Empty(r.Fills);
        Assert.All(Steps(r), s => Assert.Equal(OrderStatus.Expired, s.Status));
    }

    [Fact]
    public void A_sale_filled_in_part_goes_on_at_the_next_opens()
    {
        // From candle 49 on, each candle trades 0.2 coins, of which one order may take a tenth.
        List<Bar> bars = Market.Bars([.. Market.Flat(50_000m, 47), .. Market.Flat(Under(0.5m), 340)]);
        int first = bars.FindIndex(b => b.EventTime.Value == Market.At(49));
        for (int i = first; i < bars.Count; i++)
        {
            bars[i] = Market.Candle(bars[i].EventTime.Value, bars[i].Open.Value, bars[i].Close.Value, 0.2m);
        }

        BacktestResult r = Market.Run(bars);

        FillReportRow[] sales = Sales(r);
        Assert.True(sales.Length > 1);
        Assert.Equal(Enumerable.Range(0, sales.Length).Select(i => Market.At(337 + i)), sales.Select(s => s.EventTime.Value));
        AssertFlatAndQuiet(r);
    }

    [Fact]
    public void A_ten_percent_fall_seen_on_monday_stops_new_ladders_for_four_weeks()
    {
        // The stopped ladder loses about 1 %, so a brake at half a percent trips on the next Monday, 672 candles later.
        List<Bar> bars = Market.Bars([Under(2m), .. Market.Flat(40_000m, (672 * 5) + 10)]);

        BacktestResult braked = Market.Run(bars, c => c with { AccountBrake = 0.005m });
        BacktestResult free = Market.Run(bars);

        long[] Laid(BacktestResult r) => [.. Steps(r).Select(s => s.CreatedTime.Value).Distinct()];
        Assert.Equal(Market.At(672), Laid(free)[1]);
        Assert.DoesNotContain(Laid(braked), t => t > Market.Monday && t < Market.At(672 * 5));
    }

    [Fact]
    public void Restarted_with_a_lot_on_the_books_it_trades_as_the_unbroken_run()
    {
        List<Bar> bars = Market.Bars([.. Market.Flat(50_000m, 20), .. Market.Flat(Under(0.5m), 300)]);
        int cut = bars.FindIndex(b => b.EventTime.Value == Market.At(60));
        string[] unbroken = [.. Market.Run(bars).Fills.Select(Market.Print)];

        FastKnockStrategy before = new(Market.Config);
        using BacktestEngine first = Market.Engine(bars.Take(cut), before);
        first.Run();
        IDictionary<string, byte[]> state = before.Save();
        FillReportRow lot = Assert.Single(first.GetResult().Fills);

        FastKnockStrategy after = new(Market.Config);
        using BacktestEngine second = Market.Engine(bars.Skip(cut), after,
            new Money(100_000m - (lot.LastQty.Value * lot.LastPx.Value) - lot.Commission.Amount, Currencies.USDT), new Money(lot.LastQty.Value, Currencies.BTC));
        second.Cache.SaveRuntimeModuleState(after.RuntimeModuleId, state);
        after.Load();
        second.Run();

        Assert.Equal(2, unbroken.Length);
        string[] joined = [Market.Print(lot), .. second.GetResult().Fills.Select(Market.Print)];
        Assert.Equal(unbroken, joined);
        Assert.Single(second.GetResult().Orders, o => o.Type == OrderType.StopMarket);
    }

    [Fact]
    public void Two_runs_fill_the_same_way_and_later_candles_cannot_change_a_fill()
    {
        List<Bar> bars = Market.Bars([.. Market.Flat(50_000m, 43), Under(0.5m), Under(1m), .. Market.Flat(Under(1m), 300)]);
        string[] all = [.. Market.Run(bars).Fills.Select(Market.Print)];

        Assert.Equal(all, Market.Run(bars).Fills.Select(Market.Print));
        Assert.Equal(all.Take(2), Market.Run(bars.SkipLast(299)).Fills.Select(Market.Print));
    }

    [Fact]
    public void Settings_that_make_no_sense_are_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new FastKnockStrategy(Market.Config with { StopAt = 2m }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new FastKnockStrategy(Market.Config with { Rungs = [1m, 0.5m] }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new FastKnockStrategy(Market.Config with { MaxExposure = 1m }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new FastKnockStrategy(Market.Config with { CandleSeries = [] }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new FastKnockStrategy(Market.Config with { PullChance = 2m }));
    }
}
