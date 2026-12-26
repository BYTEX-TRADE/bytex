using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Vortex (Botes & Siepman, 2010): VM+ = |high - previous low|, VM- = |low - previous high|,
// TR includes the previous close. Each line is the sum of its movement over the period
// divided by the summed true range over the same period.
public class VortexIndicatorTests
{
    [Fact]
    public void Two_transitions_give_the_hand_computed_ratios()
    {
        // Bars (high, low, close): (10,8,9), (12,9,11), (13,10,12).
        // VM+ = |12-8| + |13-9| = 8. VM- = |9-10| + |10-12| = 3.
        // TR = max(3, |12-9|, |9-9|) + max(3, |13-11|, |10-11|) = 3 + 3 = 6.
        VortexIndicator vortex = new(2);
        vortex.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        Assert.False(vortex.IsInitialized);

        vortex.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        Assert.False(vortex.IsInitialized);

        vortex.Update(Make.Bar(high: 13m, low: 10m, close: 12m));
        Assert.True(vortex.IsInitialized);
        Check.Close(8m / 6m, vortex.Positive);
        Check.Close(3m / 6m, vortex.Negative);
    }

    [Fact]
    public void A_steady_uptrend_pushes_the_positive_line_above_the_negative()
    {
        // Each bar rises by 1 with a 1-wide range and the close at the high:
        // VM+ = 2, VM- = 0, TR = 1 per transition, so the lines settle at 2 and 0.
        VortexIndicator vortex = new(4);
        for (int i = 0; i < 10; i++)
        {
            vortex.Update(Make.Bar(high: 10m + i, low: 9m + i, close: 10m + i));
        }

        Check.Close(2m, vortex.Positive);
        Assert.Equal(0m, vortex.Negative);
    }

    [Fact]
    public void A_steady_downtrend_is_the_mirror_image()
    {
        VortexIndicator vortex = new(4);
        for (int i = 0; i < 10; i++)
        {
            vortex.Update(Make.Bar(high: 100m - i, low: 99m - i, close: 99m - i));
        }

        Assert.Equal(0m, vortex.Positive);
        Check.Close(2m, vortex.Negative);
    }

    [Fact]
    public void Flat_bars_read_zero_instead_of_dividing_by_zero()
    {
        VortexIndicator vortex = new(3);
        for (int i = 0; i < 6; i++)
        {
            vortex.Update(Make.Bar(high: 10m, low: 10m, close: 10m));
        }

        Assert.True(vortex.IsInitialized);
        Assert.Equal(0m, vortex.Positive);
        Assert.Equal(0m, vortex.Negative);
    }

    [Fact]
    public void The_window_rolls_old_transitions_out()
    {
        // Period 1 keeps only the latest transition: after the up move the lines
        // are 4/3 and 1/3, and one flat bar at the new level replaces them.
        VortexIndicator vortex = new(1);
        vortex.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        vortex.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        Check.Close(4m / 3m, vortex.Positive);
        Check.Close(1m / 3m, vortex.Negative);

        vortex.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        // VM+ = |12-9| = 3, VM- = |9-12| = 3, TR = max(3, 1, 2) = 3.
        Check.Close(1m, vortex.Positive);
        Check.Close(1m, vortex.Negative);
    }

    [Fact]
    public void Reset_clears_the_state()
    {
        VortexIndicator vortex = new(2);
        vortex.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        vortex.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        vortex.Update(Make.Bar(high: 13m, low: 10m, close: 12m));
        Assert.True(vortex.IsInitialized);

        vortex.Reset();
        Assert.False(vortex.HasInputs);
        Assert.False(vortex.IsInitialized);
        Assert.Equal(0m, vortex.Positive);
        Assert.Equal(0m, vortex.Negative);

        vortex.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        vortex.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        vortex.Update(Make.Bar(high: 13m, low: 10m, close: 12m));
        Check.Close(8m / 6m, vortex.Positive);
        Check.Close(3m / 6m, vortex.Negative);
    }

    [Fact]
    public void A_period_below_one_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new VortexIndicator(0));
    }
}
