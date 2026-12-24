using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

public class ChoppinessIndexTests
{
    [Fact]
    public void Trending_bars_with_unit_ratio_give_zero()
    {
        ChoppinessIndex chop = new(2);

        chop.Update(Make.Bar(high: 2m, low: 1m, close: 2m));
        Assert.True(chop.HasInputs);
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        chop.Update(Make.Bar(high: 3m, low: 2m, close: 3m));
        Assert.True(chop.IsInitialized);
        Check.Close(0m, chop.Value);
    }

    [Fact]
    public void Repeated_identical_range_bars_give_one_hundred()
    {
        ChoppinessIndex chop = new(2);

        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));

        Assert.True(chop.IsInitialized);
        Check.Close(100m, chop.Value);
    }

    [Fact]
    public void Independently_derived_period_three_with_gap_matches_formula()
    {
        // Period = 3:
        // Bar 1: H=12, L=10, C=11 -> TR = 2
        // Bar 2: H=15, L=13, C=14 -> TR = max(2, |15-11|=4, |13-11|=2) = 4
        // Bar 3: H=14, L=11, C=12 -> TR = max(3, |14-14|=0, |11-14|=3) = 3
        // sum(TR) = 2 + 4 + 3 = 9, highestHigh = 15, lowestLow = 10, range = 5
        // CHOP = 100 * log10(9 / 5) / log10(3) = 100 * log10(1.8) / log10(3) ~= 53.5026318864...
        ChoppinessIndex chop = new(3);

        chop.Update(Make.Bar(high: 12m, low: 10m, close: 11m));
        chop.Update(Make.Bar(high: 15m, low: 13m, close: 14m));
        Assert.False(chop.IsInitialized);

        chop.Update(Make.Bar(high: 14m, low: 11m, close: 12m));
        Assert.True(chop.IsInitialized);

        decimal expected = (decimal)(100d * Math.Log10(9d / 5d) / Math.Log10(3d));
        Check.Close(expected, chop.Value, 1e-6m);
    }

    [Fact]
    public void Zero_price_range_returns_zero_without_throwing()
    {
        ChoppinessIndex chop = new(4);
        for (int i = 0; i < 6; i++)
        {
            chop.Update(Make.Bar(high: 50m, low: 50m, close: 50m));
        }

        Assert.True(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    [InlineData(-14)]
    public void A_period_below_two_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChoppinessIndex(period));
    }

    [Fact]
    public void Reset_clears_window_and_previous_close()
    {
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 1000m, low: 990m, close: 995m));
        chop.Update(Make.Bar(high: 1000m, low: 990m, close: 995m));
        Assert.True(chop.IsInitialized);

        chop.Reset();

        Assert.False(chop.HasInputs);
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        // If previous close (995) leaked, bar 1 TR would be huge instead of 1.
        chop.Update(Make.Bar(high: 2m, low: 1m, close: 2m));
        Assert.False(chop.IsInitialized);
        chop.Update(Make.Bar(high: 3m, low: 2m, close: 3m));
        Assert.True(chop.IsInitialized);
        Check.Close(0m, chop.Value);
    }
}
