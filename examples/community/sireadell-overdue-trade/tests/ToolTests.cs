using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Instruments;
using Sireadell.OverdueTrade.Tool;

namespace Sireadell.OverdueTrade.Tests;

// The measuring code, on numbers small enough to work out by hand.
public sealed class ToolTests
{
    // Entry 100, stop 10 %, target 20 %: the budget is 200 and the planned risk is 10 a coin.
    private const decimal Stop = 0.10m;
    private const decimal Target = 0.20m;

    private static List<Bar> Bars() =>
    [
        Candles.Make(1, 100m, 100m),
        Candles.Make(2, 100m, 110m),   // 100 used
        Candles.Make(3, 110m, 100m),   // 200 used: overdue at this close
        Candles.Make(4, 101m, 90m),    // a sale at 101 was possible here; the stop fills at 90
        Candles.Make(5, 90m, 90m),
    ];

    private static RoundTrip Trip() => new(Candles.Time(1).Value, 100m, Candles.Time(4).Value, 90m, "stop");

    [Fact]
    public void Waiting_past_the_overdue_moment_is_measured_from_the_next_open()
    {
        AfterOverdue after = Measures.After(Trip(), Bars(), Stop, Target, 0.001m)!;

        Assert.Equal(Candles.Time(3).Value, after.OverdueAt);
        Assert.Equal(101m, after.SalePrice);
        Assert.Equal(-1.0989m, after.Risks);   // (90 - 101) x 0.999 / 10
    }

    [Fact]
    public void Movement_used_includes_the_leg_to_the_exit_price()
    {
        // 0 + 100 + 100 at the closes, then 100 to 90 is 100 more: 300 / 200.
        Assert.Equal(1.5m, Measures.MovementUsed(Trip(), Bars(), Stop, Target));
    }

    [Fact]
    public void A_trade_that_left_before_its_budget_was_used_is_not_measured()
    {
        RoundTrip early = Trip() with { ExitAt = Candles.Time(3).Value, ExitPrice = 105m };

        Assert.Null(Measures.After(early, Bars(), Stop, Target, 0.001m));
    }

    [Fact]
    public void Fills_are_joined_into_round_trips()
    {
        SavedFill[] fills =
        [
            new(1, true, 2m, 100m, 0m, "entry"),
            new(2, false, 1m, 110m, 0m, "clock"),
            new(3, false, 1m, 90m, 0m, "stop"),
            new(5, true, 1m, 50m, 0m, "entry"),
        ];

        RoundTrip[] expected = [new(1, 100m, 3, 100m, "stop"), new(5, 50m, null, null, null)];

        Assert.Equal(expected, Replay.RoundTrips(fills));
    }

    [Fact]
    public void Return_and_drawdown_are_read_from_the_equity()
    {
        // Best 120, then 90: a fall of a quarter. The end is 110.
        Performance p = Performance.Of(100m, [120m, 90m, 110m]);

        Assert.Equal(10m, p.ReturnPercent);
        Assert.Equal(25m, p.DrawdownPercent);
        Assert.Equal(0.4m, p.Ratio);
    }

    [Fact]
    public void Generated_trades_leave_at_the_first_close_beyond_a_barrier()
    {
        // The closes of MovementRuleTests give an entry at 100 (stop 92, target 112.5). Then 106 and 113 use 36 + 49.
        decimal[] closes = [90, 95, 92, 96, 91, 94, 97, 93, 95, 100, 106, 113];

        (IReadOnlyList<TheoryTrade> done, int open) = TheoryCheck.Trades(closes, 0.08m, 0.125m, closes.Length);

        TheoryTrade trade = Assert.Single(done);
        Assert.Equal(0, open);
        Assert.True(trade.Target);
        Assert.Equal(0.85, trade.Movement, 9);
        Assert.Equal(1.69, trade.SquaredDistance, 9);
    }

    [Fact]
    public void Binance_lines_are_stamped_at_the_end_of_their_hour_in_both_time_formats()
    {
        CurrencyPair pair = Binance.Pair("ETHUSDT");
        CandleSeries series = new(pair.Id, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));
        Bar old = Binance.Parse("1514764800000,733.01,734.52,731.00,733.50,10.12345,1514768399999", pair, series)!.Value;
        Bar recent = Binance.Parse("1735689600000000,3337.78,3365.71,3335.84,3363.70,6.5,1735693199999999", pair, series)!.Value;

        Assert.Equal(1_514_768_400_000_000_000L, old.EventTime.Value);      // 2018-01-01 01:00
        Assert.Equal(1_735_693_200_000_000_000L, recent.EventTime.Value);   // 2025-01-01 01:00
        Assert.Equal(733.50m, old.Close.Value);
        Assert.Equal(10.1234m, old.Volume.Value);                           // rounded down to the lot
        Assert.Null(Binance.Parse("open_time,open,high,low,close,volume", pair, series));
        Assert.Throws<ArgumentException>(() => Binance.Pair("DOGEUSDT"));
    }
}
