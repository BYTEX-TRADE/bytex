using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Stochastic RSI, unsmoothed: 100 * (rsi - lowest) / (highest - lowest) over the last `lookback` initialized
// Wilder RSI readings, the current one included. A flat range reads 50. Expected values below are worked out
// from the definition by hand or with Reference.StochRsi, which builds on the naive Reference.RsiWilder and
// scans the window - never from the class under test.
public class StochasticRelativeStrengthIndexTests
{
    [Fact]
    public void It_reproduces_the_worked_example_of_the_issue()
    {
        // RSI period 2, lookback 3, closes 10 12 10 14 12 13 -> changes +2 -2 +4 -2 +1.
        // Wilder: seed averages from the first two changes: gain (2+0)/2 = 1, loss (0+2)/2 = 1 -> RSI 50 (3rd close)
        //   +4: gain (1+4)/2 = 2.5,   loss (1+0)/2 = 0.5   -> RSI 2.5/3 * 100   = 250/3 (4th close)
        //   -2: gain 2.5/2 = 1.25,    loss (0.5+2)/2 = 1.25 -> RSI 50           (5th close)
        //   +1: gain (1.25+1)/2 = 1.125, loss 1.25/2 = 0.625 -> RSI 1.125/1.75 * 100 = 450/7 (6th close)
        // 5th close: window [50, 250/3, 50], current 50 is the lowest -> 0.
        // 6th close: window [250/3, 50, 450/7] -> (450/7 - 50) / (250/3 - 50) * 100 = (100/7) / (100/3) * 100 = 300/7.
        StochasticRelativeStrengthIndex stoch = new(2, 3);
        decimal[] closes = [10m, 12m, 10m, 14m, 12m, 13m];

        for (int i = 0; i < 4; i++)
        {
            stoch.UpdateRaw(closes[i]);
            Assert.False(stoch.IsInitialized, $"after {i + 1} closes");
        }

        stoch.UpdateRaw(closes[4]);
        Assert.True(stoch.IsInitialized);
        Assert.Equal(0m, stoch.Value);
        Check.Close(50m, stoch.Rsi);

        stoch.UpdateRaw(closes[5]);
        Check.Close(300m / 7m, stoch.Value);
        Check.Close(450m / 7m, stoch.Rsi);
    }

    [Fact]
    public void The_reading_at_the_top_of_its_range_is_100()
    {
        // RSI 2: closes 10 12 10 14 -> RSI 50, 250/3. Lookback 2 -> window [50, 250/3], current is the highest.
        StochasticRelativeStrengthIndex stoch = new(2, 2);
        foreach (decimal close in new[] { 10m, 12m, 10m, 14m })
        {
            stoch.UpdateRaw(close);
        }

        Assert.True(stoch.IsInitialized);
        Assert.Equal(100m, stoch.Value);
    }

    [Theory]
    [InlineData(2, 3)]
    [InlineData(5, 5)]
    [InlineData(14, 14)]
    [InlineData(3, 10)]
    [InlineData(1, 4)]
    public void Values_match_the_naive_reference_on_a_long_series(int period, int lookback)
    {
        decimal[] closes = Series.Closes;
        decimal?[] want = Reference.StochRsi(closes, period, lookback);
        StochasticRelativeStrengthIndex stoch = new(period, lookback);

        for (int i = 0; i < closes.Length; i++)
        {
            stoch.UpdateRaw(closes[i]);
            Assert.Equal(want[i].HasValue, stoch.IsInitialized);
            if (want[i] is { } expected)
            {
                Check.Close(expected, stoch.Value, because: $"bar {i}");
            }
        }
    }

    [Fact]
    public void Unchanged_closes_still_add_a_reading_to_the_window()
    {
        // The RSI keeps its value on a zero change, but that bar is still a reading of the window. Repeats inside
        // the window are what make the high and low roll off at the right bar.
        decimal[] closes = [10m, 11m, 10m, 12m, 12m, 12m, 11m, 13m, 13m, 9m, 9m, 10m, 14m, 14m, 12m];
        decimal?[] want = Reference.StochRsi(closes, 2, 3);
        StochasticRelativeStrengthIndex stoch = new(2, 3);

        for (int i = 0; i < closes.Length; i++)
        {
            stoch.UpdateRaw(closes[i]);
            Assert.Equal(want[i].HasValue, stoch.IsInitialized);
            if (want[i] is { } expected)
            {
                Check.Close(expected, stoch.Value, because: $"close {i}");
            }
        }
    }

    [Fact]
    public void A_constant_series_reads_50()
    {
        // Flat prices keep the RSI at one value, so the window's high equals its low.
        StochasticRelativeStrengthIndex stoch = new(3, 4);
        for (int i = 0; i < 20; i++)
        {
            stoch.UpdateRaw(100m);
            if (stoch.IsInitialized)
            {
                Assert.Equal(50m, stoch.Value);
            }
        }

        Assert.True(stoch.IsInitialized);
    }

    [Fact]
    public void A_steady_climb_reads_50_because_its_RSI_is_pinned_at_100()
    {
        StochasticRelativeStrengthIndex stoch = new(3, 4);
        for (int i = 0; i < 20; i++)
        {
            stoch.UpdateRaw(100m + i);
        }

        Assert.Equal(100m, stoch.Rsi);
        Assert.Equal(50m, stoch.Value);
    }

    [Fact]
    public void A_lookback_of_one_always_reads_50()
    {
        StochasticRelativeStrengthIndex stoch = new(2, 1);
        foreach (decimal close in Series.Closes)
        {
            stoch.UpdateRaw(close);
            if (stoch.IsInitialized)
            {
                Assert.Equal(50m, stoch.Value);
            }
        }
    }

    [Fact]
    public void Values_stay_between_0_and_100()
    {
        StochasticRelativeStrengthIndex stoch = new(3, 5);
        foreach (decimal close in Series.Closes)
        {
            stoch.UpdateRaw(close);
            if (stoch.IsInitialized)
            {
                Assert.InRange(stoch.Value, 0m, 100m);
            }
        }
    }

    [Fact]
    public void Inputs_are_seen_before_it_is_initialized()
    {
        StochasticRelativeStrengthIndex stoch = new(2, 3);
        Assert.False(stoch.HasInputs);

        stoch.UpdateRaw(10m);

        Assert.True(stoch.HasInputs);
        Assert.False(stoch.IsInitialized);
        Assert.Equal(0m, stoch.Value);
    }

    [Fact]
    public void Reset_returns_it_to_a_fresh_state_that_replays_identically()
    {
        StochasticRelativeStrengthIndex stoch = new(3, 4);
        List<decimal> first = [];
        foreach (decimal close in Series.Closes)
        {
            stoch.UpdateRaw(close);
            first.Add(stoch.Value);
        }

        stoch.Reset();
        Assert.False(stoch.HasInputs);
        Assert.False(stoch.IsInitialized);
        Assert.Equal(0m, stoch.Value);
        Assert.Equal(0m, stoch.Rsi);

        List<decimal> second = [];
        foreach (decimal close in Series.Closes)
        {
            stoch.UpdateRaw(close);
            second.Add(stoch.Value);
        }

        Assert.Equal(first, second);
    }

    [Theory]
    [InlineData(0, 14)]
    [InlineData(14, 0)]
    [InlineData(-1, 3)]
    public void Periods_below_one_are_refused(int period, int lookback)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new StochasticRelativeStrengthIndex(period, lookback));
    }

    [Fact]
    public void It_exposes_its_periods_and_a_name_that_carries_them()
    {
        StochasticRelativeStrengthIndex stoch = new(7, 9);
        Assert.Equal(7, stoch.RsiPeriod);
        Assert.Equal(9, stoch.StochasticPeriod);
        Assert.Equal("STOCHRSI(7,9)", stoch.Name);
    }
}
