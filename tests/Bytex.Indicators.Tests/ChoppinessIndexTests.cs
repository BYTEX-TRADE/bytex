using System.Globalization;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// E. W. Dreiss's Choppiness Index over the last N bars:
// 100 * log10(sum of the true ranges / (highest high - lowest low)) / log10(N).
public class ChoppinessIndexTests
{
    // A logarithm goes through floating point, so about 15 significant digits are exact.
    private const decimal LogTolerance = 0.0000000001m;

    // The two worked cases of the indicator's specification: the ratio inside the logarithm is 1, then 2.
    [Fact]
    public void Two_bars_with_a_ratio_of_one_read_zero_and_with_a_ratio_of_two_read_100()
    {
        ChoppinessIndex trending = new(2);
        trending.Update(Make.Bar(high: 2m, low: 1m, close: 2m));
        trending.Update(Make.Bar(high: 3m, low: 2m, close: 3m));
        Assert.Equal(0m, trending.Value);

        ChoppinessIndex choppy = new(2);
        choppy.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        choppy.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        Assert.Equal(100m, choppy.Value);
    }

    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // N = 4
        //  H   L   C    true range   window sum   highest - lowest   value
        // 12  10  11    2
        // 13  11  13    2
        // 14  12  12    2
        // 14  12  13    2            8            14 - 10 = 4        log(2) / log(4) = 50
        // 18  14  18    18 - 13 = 5  11           18 - 11 = 7        log(11/7) / log(4)
        ChoppinessIndex chop = new(4);
        chop.Update(Make.Bar(high: 12m, low: 10m, close: 11m));
        chop.Update(Make.Bar(high: 13m, low: 11m, close: 13m));
        chop.Update(Make.Bar(high: 14m, low: 12m, close: 12m));
        chop.Update(Make.Bar(high: 14m, low: 12m, close: 13m));
        Check.Close(50m, chop.Value, LogTolerance);

        chop.Update(Make.Bar(high: 18m, low: 14m, close: 18m));
        Check.Close(32.603834828985m, chop.Value, LogTolerance);
    }

    // Literals from a separate 50-digit reference written from the formula, run over Series.Bars with N = 14.
    [Theory]
    [InlineData(13, "43.180557481225")]
    [InlineData(14, "51.536450072652")]
    [InlineData(20, "38.949391221432")]
    [InlineData(26, "23.796924065028")]
    [InlineData(33, "38.899667012375")]
    [InlineData(39, "49.988341275309")]
    public void Values_match_independently_computed_literals(int index, string expected)
    {
        ChoppinessIndex chop = new();
        for (int i = 0; i <= index; i++)
        {
            chop.Update(Make.Bar(Series.Bars[i]));
        }

        Check.Close(decimal.Parse(expected, CultureInfo.InvariantCulture), chop.Value, LogTolerance);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(14)]
    public void Values_match_the_naive_reference_on_the_bar_series(int period)
    {
        decimal?[] expected = Reference.Choppiness(Series.Bars, period);
        ChoppinessIndex chop = new(period);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            chop.Update(Make.Bar(Series.Bars[i]));
            Assert.Equal(expected[i].HasValue, chop.IsInitialized);
            if (expected[i] is { } value)
            {
                Check.Close(value, chop.Value, LogTolerance, $"index {i}");
            }
            else
            {
                Assert.Equal(0m, chop.Value);
            }
        }
    }

    [Fact]
    public void A_straight_run_with_no_overlap_reads_zero()
    {
        ChoppinessIndex chop = new(4);
        for (int i = 10; i < 20; i++)
        {
            chop.Update(Make.Bar(high: i + 1, low: i, close: i + 1));
        }

        Assert.Equal(0m, chop.Value);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(14)]
    public void Bars_that_each_cover_the_whole_range_read_100(int period)
    {
        ChoppinessIndex chop = new(period);
        for (int i = 0; i < period + 3; i++)
        {
            chop.Update(Make.Bar(high: 20m, low: 10m, close: 15m));
        }

        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void A_gap_into_the_window_reads_above_100_until_it_leaves()
    {
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 6m, low: 5m, close: 5m));
        chop.Update(Make.Bar(high: 11m, low: 10m, close: 11m));
        chop.Update(Make.Bar(high: 11m, low: 10m, close: 10m));

        // True ranges 6 (back to the close of 5) and 1 over a range of 1: 100 * log2(7).
        Check.Close(280.735492205760m, chop.Value, LogTolerance);

        chop.Update(Make.Bar(high: 11m, low: 10m, close: 11m));
        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void A_window_with_no_range_reads_100_even_after_a_gap()
    {
        ChoppinessIndex chop = new(3);
        chop.UpdateRaw(5m);
        chop.UpdateRaw(10m);
        chop.UpdateRaw(10m);
        chop.UpdateRaw(10m); // the window is three flat tens; its oldest true range is 5

        Assert.Equal(100m, chop.Value);

        chop.UpdateRaw(10m);
        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void The_unit_of_price_does_not_change_the_value()
    {
        ChoppinessIndex small = new(5);
        ChoppinessIndex large = new(5);
        foreach (Ohlcv bar in Series.Bars)
        {
            small.Update(bar.High, bar.Low, bar.Close);
            large.Update(bar.High * 1_000_000m, bar.Low * 1_000_000m, bar.Close * 1_000_000m);
            Check.Close(small.Value, large.Value, LogTolerance);
        }
    }

    [Fact]
    public void It_becomes_initialized_on_bar_N()
    {
        ChoppinessIndex chop = new(3);
        for (int i = 1; i <= 2; i++)
        {
            chop.UpdateRaw(i);
            Assert.True(chop.HasInputs);
            Assert.False(chop.IsInitialized, $"after {i} bars");
        }

        chop.UpdateRaw(3m);
        Assert.True(chop.IsInitialized);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_period_below_two_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChoppinessIndex(period));
    }

    [Fact]
    public void Reset_forgets_the_previous_close()
    {
        ChoppinessIndex chop = new(2);
        chop.UpdateRaw(1000m);
        chop.UpdateRaw(1001m);

        chop.Reset();

        Assert.False(chop.HasInputs);
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        // Were 1001 still remembered, the first true range would be 991 rather than 1.
        chop.Update(Make.Bar(high: 11m, low: 10m, close: 11m));
        chop.Update(Make.Bar(high: 12m, low: 11m, close: 12m));
        Assert.Equal(0m, chop.Value);
    }
}
