using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;

namespace Sireadell.BaselTrafficLight.Tests;

// End to end through the Engine's own backtest, on candles written here so the expected outcome can be worked out.
public sealed class StrategyBacktestTests
{
    private static string Print(BacktestResult result) =>
        string.Join('|', result.Fills.Select(f => $"{f.EventTime.Value}:{f.Side}:{f.LastQty}:{f.LastPx}"));

    [Fact]
    public void It_waits_310_days_and_buys_what_the_account_can_cover()
    {
        BacktestResult result = Candles.Run(Candles.Path(Candles.Swing(320)));

        // Weight 0.5336343 of 100,000 at the close of 54,000 is 0.988211 BTC, bought at the next open.
        FillReportRow buy = Assert.Single(result.Fills);
        Assert.Equal(OrderSide.Buy, buy.Side);
        Assert.Equal(Candles.Time(311), buy.EventTime);
        Assert.Equal(0.988211m, buy.LastQty.Value);
        Assert.Equal(54_000m, buy.LastPx.Value);
        Assert.Equal(53.363394m, buy.Commission.Amount, 2);   // 0.1 %
    }

    [Fact]
    public void A_complete_clean_record_lets_it_hold_more()
    {
        BacktestResult result = Candles.Run(Candles.Path(Candles.Swing(505)));

        // At close 501 the 250th grade is in with no exception, the multiplier drops from 4 to 3 and it buys at open 502.
        Assert.Equal(2, result.Fills.Count);
        Assert.Equal(Candles.Time(502), result.Fills[1].EventTime);
        Assert.Equal(OrderSide.Buy, result.Fills[1].Side);
        Assert.InRange(result.Fills[1].LastQty.Value, 0.3777m, 0.3779m);
    }

    [Fact]
    public void A_crash_through_the_stop_sells_everything_there_and_then_waits_ten_more_closes()
    {
        // Day 321 falls from 54,000 to 30,000, then the price stands still.
        BacktestResult result = Candles.Run(Candles.Path([.. Candles.Swing(320), .. Enumerable.Repeat(30_000m, 20)]));

        Assert.Equal(3, result.Fills.Count);
        FillReportRow stop = result.Fills[1];
        Assert.Equal(OrderSide.Sell, stop.Side);
        Assert.Equal(Candles.Time(321), stop.EventTime);
        Assert.Equal(0.988211m, stop.LastQty.Value);

        // 54,000 x (1 - 3.16227766 x 2/27) = 41,350.89.
        Assert.Equal(41_350.89m, stop.LastPx.Value);

        // Closes 322 to 331 are the ten to wait for; the purchase decided at 331 fills at the open of 332.
        Assert.Equal(OrderSide.Buy, result.Fills[2].Side);
        Assert.Equal(Candles.Time(332), result.Fills[2].EventTime);
    }

    [Fact]
    public void The_stop_already_protects_on_the_day_of_the_purchase()
    {
        // The purchase fills at the open of day 311, and that same candle then falls to 30,000.
        BacktestResult result = Candles.Run(Candles.Path([.. Candles.Swing(310), .. Enumerable.Repeat(30_000m, 4)]));

        Assert.Equal(2, result.Fills.Count);
        Assert.Equal(Candles.Time(311), result.Fills[0].EventTime);
        Assert.Equal(Candles.Time(311), result.Fills[1].EventTime);
        Assert.Equal(41_350.89m, result.Fills[1].LastPx.Value);
    }

    [Fact]
    public void Each_step_up_the_table_sells_at_the_next_open_and_the_control_without_the_count_does_not()
    {
        List<Bar> bars = Candles.Path(Candles.TenWorseningFalls());
        BacktestResult graded = Candles.Run(bars);
        BacktestResult ungraded = Candles.Run(bars, Candles.Config() with { Rule = HoldingRule.Ungraded });

        // The 5th to the 10th miss are on days 511, 513 ... 521. The control only sells once, when its forecast has grown.
        int[] steps = [512, 514, 516, 518, 520, 522];
        int[] gradedSales = [.. graded.Fills.Where(f => f.Side == OrderSide.Sell).Select(Day)];
        int[] ungradedSales = [.. ungraded.Fills.Where(f => f.Side == OrderSide.Sell).Select(Day)];
        Assert.Equal(steps, gradedSales);
        Assert.Equal(519, Assert.Single(ungradedSales));
        Assert.Equal(graded.Fills.Take(2).Select(f => f.LastQty.Value), ungraded.Fills.Take(2).Select(f => f.LastQty.Value));
        Assert.True(Held(graded) < Held(ungraded), $"graded {Held(graded)}, ungraded {Held(ungraded)}");
    }

    private static int Day(FillReportRow fill) => (int)((fill.EventTime.Value - Candles.Time(0).Value) / (Candles.Time(1).Value - Candles.Time(0).Value));

    private static decimal Held(BacktestResult result) => result.Fills.Sum(f => f.Side == OrderSide.Buy ? f.LastQty.Value : -f.LastQty.Value);

    [Fact]
    public void Every_control_starts_on_the_same_candle_as_the_rule()
    {
        List<Bar> bars = Candles.Path(Candles.Swing(400));
        foreach (HoldingRule rule in Enum.GetValues<HoldingRule>())
        {
            BacktestResult result = Candles.Run(bars, Candles.Config() with { Rule = rule });
            Assert.Equal(Candles.Time(311), result.Fills[0].EventTime);
        }
    }

    [Fact]
    public void The_constant_mix_holds_its_weight_and_has_no_stop()
    {
        BacktestResult result = Candles.Run(
            Candles.Path([.. Candles.Swing(320), .. Enumerable.Repeat(30_000m, 5)]),
            Candles.Config() with { Rule = HoldingRule.ConstantMix, Weight = 0.40m });

        Assert.Equal(0.740740m, result.Fills[0].LastQty.Value);   // 40,000 / 54,000
        Assert.DoesNotContain(result.Orders, o => o.Type == OrderType.StopMarket);
        Assert.DoesNotContain(result.Fills, f => f.Side == OrderSide.Sell);
    }

    [Fact]
    public void Buy_and_hold_buys_once_and_never_sells()
    {
        BacktestResult result = Candles.Run(
            Candles.Path([.. Candles.Swing(320), .. Enumerable.Repeat(30_000m, 30)]),
            Candles.Config() with { Rule = HoldingRule.BuyAndHold });

        Assert.Equal(1.759259m, Assert.Single(result.Fills).LastQty.Value);   // 95,000 / 54,000
    }

    [Fact]
    public void Two_runs_of_the_same_candles_fill_the_same_way()
    {
        List<Bar> bars = Candles.Path(Candles.TenWorseningFalls());

        Assert.Equal(Print(Candles.Run(bars)), Print(Candles.Run(bars)));
    }

    [Fact]
    public void Later_candles_do_not_change_earlier_fills()
    {
        // The same first 515 days with two different futures: every fill up to day 515 must be the same.
        List<decimal> closes = [.. Candles.TenWorseningFalls().Take(515)];
        BacktestResult up = Candles.Run(Candles.Path([.. closes, 60_000m, 70_000m, 80_000m]));
        BacktestResult down = Candles.Run(Candles.Path([.. closes, 45_000m, 35_000m, 25_000m]));

        Assert.Equal(
            up.Fills.Where(f => Day(f) <= 515).Select(f => (f.EventTime, f.LastQty, f.LastPx)),
            down.Fills.Where(f => Day(f) <= 515).Select(f => (f.EventTime, f.LastQty, f.LastPx)));
    }
}
