using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Dreiss's choppiness index over N bars:
//   100 * log10(sum of the N true ranges / (highest high - lowest low)) / log10(N),
// where a true range is max(H - L, |H - prevClose|, |L - prevClose|) and the first bar's is H - L.
// Travelling exactly the range covered reads 0; crossing the same range on every bar reads 100.
public class ChoppinessIndexTests
{
    [Fact]
    public void A_trend_that_never_retraces_reads_zero()
    {
        // Each bar's true range is 1 and the four bars cover 10 to 14, so the ratio is 4 / 4 = 1
        // and log10(1) is 0. The same bars falling read the same: the index has no direction in it.
        ChoppinessIndex up = new(4);
        ChoppinessIndex down = new(4);
        for (int i = 0; i < 4; i++)
        {
            up.Update(Make.Bar(high: 11m + i, low: 10m + i, close: 11m + i));
            down.Update(Make.Bar(high: 14m - i, low: 13m - i, close: 13m - i));
        }

        Assert.Equal(0m, up.Value);
        Assert.Equal(0m, down.Value);
    }

    [Fact]
    public void Crossing_the_same_range_on_every_bar_reads_one_hundred()
    {
        // True ranges of 1, 1, 1, 1 against a range of 1: the ratio is the period itself,
        // so log10(ratio) / log10(period) is 1.
        ChoppinessIndex chop = new(4);
        foreach (decimal close in new[] { 9m, 10m, 9m, 10m })
        {
            chop.Update(Make.Bar(high: 10m, low: 9m, close: close));
        }

        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void Travelling_twice_the_range_over_four_bars_reads_fifty()
    {
        // H   L   C     TR
        // 11  9   10    2
        // 12  10  11    max(2, |12-10|, |10-10|) = 2
        // 13  11  12    max(2, |13-11|, |11-11|) = 2
        // 13  11  12    max(2, |13-12|, |11-12|) = 2
        // Sum 8 against a range of 13 - 9 = 4: ratio 2, and log10(2) / log10(4) is a half.
        ChoppinessIndex chop = new(4);
        chop.Update(Make.Bar(high: 11m, low: 9m, close: 10m));
        chop.Update(Make.Bar(high: 12m, low: 10m, close: 11m));
        chop.Update(Make.Bar(high: 13m, low: 11m, close: 12m));
        chop.Update(Make.Bar(high: 13m, low: 11m, close: 12m));

        Check.Close(50m, chop.Value);
    }

    [Fact]
    public void Travelling_twice_the_range_over_ten_bars_matches_the_known_logarithm()
    {
        // Ten bars of height 1 stepping up by 4/9: every true range is 1 (the step plus the half
        // bar to the previous close is 4/9 + 1/2, under 1), so the sum is 10, and the window covers
        // 9 to 14, a range of 5. The ratio is 2 and log10(10) is 1, leaving 100 * log10(2).
        // log10(2) = 0.30102999566398119521373889472...
        ChoppinessIndex chop = new(10);
        for (int i = 0; i < 10; i++)
        {
            decimal high = 10m + 4m * i / 9m;
            chop.Update(high, high - 1m, high - 0.5m);
        }

        Check.Close(30.10299956639811952137388947m, chop.Value);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(14)]
    public void Values_match_the_naive_reference_on_the_bar_series(int period)
    {
        decimal?[] want = Reference.Choppiness(Series.Bars, period);
        ChoppinessIndex chop = new(period);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            chop.Update(Make.Bar(Series.Bars[i]));
            Assert.Equal(want[i].HasValue, chop.IsInitialized);
            if (want[i] is { } expected)
            {
                // The reference takes its logarithm in double, so agreement is to double precision;
                // the hand-computed cases above pin the value itself.
                Check.Close(expected, chop.Value, 0.000000000001m, because: $"index {i}");
                Assert.InRange(chop.Value, 0m, 100m);
            }
        }
    }

    [Fact]
    public void It_becomes_initialized_on_exactly_the_Nth_bar()
    {
        ChoppinessIndex chop = new(4);
        Assert.False(chop.HasInputs);

        for (int i = 1; i <= 3; i++)
        {
            chop.Update(Make.Bar(high: 11m, low: 9m, close: 10m));
            Assert.True(chop.HasInputs);
            Assert.False(chop.IsInitialized, $"after {i} bars");
            Assert.Equal(0m, chop.Value);
        }

        chop.Update(Make.Bar(high: 11m, low: 9m, close: 10m));
        Assert.True(chop.IsInitialized);
    }

    [Fact]
    public void The_oldest_bar_leaves_the_window_with_its_true_range()
    {
        // Two trending bars read 0; a third bar back inside the second one's range makes the window
        // two true ranges of 1 against a range of 1, which reads 100. The second bar's true range
        // was measured from the first bar's close and stays as measured when the first bar leaves.
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 10m, low: 9m, close: 10m));
        chop.Update(Make.Bar(high: 11m, low: 10m, close: 11m));
        Assert.Equal(0m, chop.Value);

        chop.Update(Make.Bar(high: 11m, low: 10m, close: 10m));
        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void A_window_with_no_range_reads_one_hundred_rather_than_a_trend()
    {
        // The limit of an oscillation of vanishing amplitude, which reads 100 at every amplitude.
        // Reading 0 would tell a strategy gated on this index that a dead market is trending.
        ChoppinessIndex chop = new(3);
        for (int i = 0; i < 3; i++)
        {
            chop.Update(Make.Bar(high: 50m, low: 50m, close: 50m));
        }

        Assert.True(chop.IsInitialized);
        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void A_gap_into_the_window_is_held_at_the_top_of_the_scale()
    {
        // The middle bar gaps from a close of 9 to a range of 99-100, a true range of 91. In the
        // two-bar window that follows, 92 was travelled against a range of 1, a ratio past the
        // period: unclamped the formula would read about 652, off the scale it is defined on.
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 10m, low: 9m, close: 9m));
        chop.Update(Make.Bar(high: 100m, low: 99m, close: 100m));
        chop.Update(Make.Bar(high: 100m, low: 99m, close: 99m));

        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void Raw_values_measure_the_travel_between_inputs()
    {
        // A raw value is a bar with no height, so its true range is the move from the previous one
        // and the first has none. Four values a step apart travel 3 and cover 3: a trend, 0.
        // Oscillating between two values travels the whole range on every step: 100.
        ChoppinessIndex trend = new(4);
        foreach (decimal value in new[] { 10m, 11m, 12m, 13m })
        {
            trend.UpdateRaw(value);
        }

        Assert.Equal(0m, trend.Value);

        ChoppinessIndex oscillation = new(2);
        foreach (decimal value in new[] { 10m, 9m, 10m })
        {
            oscillation.UpdateRaw(value);
        }

        Assert.Equal(100m, oscillation.Value);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    [InlineData(-14)]
    public void A_period_below_two_is_rejected(int period)
    {
        // One bar divides by log10(1): it is neither trending nor choppy, so it is refused where
        // the mistake was made rather than reporting a constant.
        ArgumentOutOfRangeException error = Assert.Throws<ArgumentOutOfRangeException>(() => new ChoppinessIndex(period));
        Assert.Equal("period", error.ParamName);
    }

    [Fact]
    public void Reset_forgets_the_previous_close()
    {
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 101m, low: 99m, close: 100m));
        chop.Update(Make.Bar(high: 101m, low: 99m, close: 100m));

        chop.Reset();

        Assert.False(chop.HasInputs);
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        // With the old close (100) still in memory the first bar's true range would be 90 and the
        // window would read 100; measured fresh, two trending bars read 0.
        chop.Update(Make.Bar(high: 11m, low: 10m, close: 11m));
        chop.Update(Make.Bar(high: 12m, low: 11m, close: 12m));
        Assert.Equal(0m, chop.Value);
    }
}
