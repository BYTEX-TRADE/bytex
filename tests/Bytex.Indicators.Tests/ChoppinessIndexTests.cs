using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Choppiness Index = 100 * log10(sum(trueRange) / (highestHigh - lowestLow)) / log10(period)
// over the rolling window. The first bar's true range is its high-low range; later bars use
// the previous close. A zero-range window reads 100 by convention (the price went nowhere).
public class ChoppinessIndexTests
{
    [Fact]
    public void A_clean_trend_reads_zero_and_full_chop_reads_one_hundred()
    {
        // Period 2, bars (2,1,2), (3,2,3): true ranges 1 and max(1, |3-2|, |2-2|) = 1,
        // sum 2 over a high-low range of 3 - 1 = 2, ratio 1, log10(1) = 0.
        ChoppinessIndex trend = new(2);
        trend.Update(Make.Bar(high: 2m, low: 1m, close: 2m));
        trend.Update(Make.Bar(high: 3m, low: 2m, close: 3m));
        Assert.True(trend.IsInitialized);
        Assert.Equal(0m, trend.Value);

        // Two repetitions of (2,0,1): true ranges 2 and max(2, |2-1|, |0-1|) = 2,
        // sum 4 over a range of 2, ratio 2, and log10(2) / log10(2) = 1.
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void Values_match_a_hand_computed_table_as_the_window_rolls()
    {
        // Period 4. True ranges: 1, 1, 1, then max(0.8, |10.4-9.2|, |9.6-9.2|) = 1.2.
        // Sum 4.2 over range 10.5 - 9 = 1.5 gives ratio 2.8,
        // 100 * log10(2.8) / log10(4) = 74.27134135851209...
        // A fifth bar (11, 10.5, 11) evicts the first: true ranges 1, 1, 1.2 and
        // max(0.5, |11-10.2|, |10.5-10.2|) = 0.8 sum to 4.0 over range 11 - 9 = 2,
        // ratio 2, and 100 * log10(2) / log10(4) = 50 exactly.
        ChoppinessIndex chop = new(4);
        chop.Update(Make.Bar(high: 10m, low: 9m, close: 9.5m));
        chop.Update(Make.Bar(high: 10.5m, low: 9.5m, close: 10m));
        chop.Update(Make.Bar(high: 10m, low: 9m, close: 9.2m));
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        chop.Update(Make.Bar(high: 10.4m, low: 9.6m, close: 10.2m));
        Assert.True(chop.IsInitialized);
        Check.Close(74.27134135851209m, chop.Value, tolerance: 0.000000000001m);

        chop.Update(Make.Bar(high: 11m, low: 10.5m, close: 11m));
        Check.Close(50m, chop.Value, tolerance: 0.000000000001m);
    }

    [Fact]
    public void A_flat_window_reads_one_hundred()
    {
        ChoppinessIndex chop = new(3);
        for (int i = 0; i < 3; i++)
        {
            chop.Update(Make.Bar(high: 50m, low: 50m, close: 50m));
        }

        Assert.True(chop.IsInitialized);
        Assert.Equal(100m, chop.Value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(-14)]
    public void A_period_below_two_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChoppinessIndex(period));
    }

    [Fact]
    public void Reset_forgets_the_window_and_previous_close()
    {
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 1001m, low: 999m, close: 1000m));
        chop.Update(Make.Bar(high: 1001m, low: 999m, close: 1000m));
        Assert.True(chop.IsInitialized);

        chop.Reset();

        Assert.False(chop.HasInputs);
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        // With the old close (1000) still in memory the second bar's true range would
        // be dominated by the gap and the reading could not be the clean-trend 0.
        chop.Update(Make.Bar(high: 2m, low: 1m, close: 2m));
        chop.Update(Make.Bar(high: 3m, low: 2m, close: 3m));
        Assert.Equal(0m, chop.Value);
    }
}
