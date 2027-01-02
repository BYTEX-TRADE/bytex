using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Williams %R = -100 * (HH - close) / (HH - LL) over the last period bars, current bar included.
// 0 is a close on the highest high, -100 a close on the lowest low.
// A zero range (HH == LL) is reported as the -50 midpoint, mirroring Stochastics' 50.
public class WilliamsPercentRTests
{
    [Fact]
    public void First_complete_value_matches_the_hand_computed_range()
    {
        // period 3: (10,8,9), (12,9,10), (11,8,9) -> range 8-12, close 9
        // %R = -100 * (12 - 9) / (12 - 8) = -75
        WilliamsPercentR willr = new(3);
        willr.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        Assert.True(willr.HasInputs);
        Assert.False(willr.IsInitialized);

        willr.Update(Make.Bar(high: 12m, low: 9m, close: 10m));
        Assert.False(willr.IsInitialized);

        willr.Update(Make.Bar(high: 11m, low: 8m, close: 9m));
        Assert.True(willr.IsInitialized);
        Check.Close(-75m, willr.Value);
    }

    [Fact]
    public void A_close_on_the_highest_high_gives_0_and_on_the_lowest_low_gives_minus_100()
    {
        WilliamsPercentR willr = new(3);
        willr.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        willr.Update(Make.Bar(high: 12m, low: 9m, close: 10m));

        willr.Update(Make.Bar(high: 12m, low: 8m, close: 12m));
        Assert.Equal(0m, willr.Value);

        willr.Update(Make.Bar(high: 11m, low: 8m, close: 8m));
        Assert.Equal(-100m, willr.Value);
    }

    [Fact]
    public void The_window_rolls_old_extremes_out()
    {
        // period 2: the 100 high must leave the window once two newer bars arrive.
        WilliamsPercentR willr = new(2);
        willr.Update(Make.Bar(high: 100m, low: 0m, close: 50m));
        willr.Update(Make.Bar(high: 20m, low: 10m, close: 15m));
        Check.Close(-85m, willr.Value); // -100 * (100 - 15) / 100

        willr.Update(Make.Bar(high: 20m, low: 10m, close: 15m));
        Check.Close(-50m, willr.Value); // range is now 10-20, close in the middle
    }

    [Fact]
    public void A_flat_window_gives_the_midpoint_instead_of_dividing_by_zero()
    {
        WilliamsPercentR willr = new(3);
        for (int i = 0; i < 3; i++)
        {
            willr.Update(Make.Bar(high: 100m, low: 100m, close: 100m));
        }

        Assert.True(willr.IsInitialized);
        Assert.Equal(-50m, willr.Value);
    }

    [Fact]
    public void Raw_values_are_treated_as_bars_with_high_low_and_close_equal()
    {
        WilliamsPercentR willr = new(3);
        foreach (decimal v in new[] { 10m, 20m, 15m })
        {
            willr.UpdateRaw(v);
        }

        Assert.Equal(-50m, willr.Value); // -100 * (20 - 15) / (20 - 10)
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_period_below_one_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new WilliamsPercentR(period));
    }

    [Fact]
    public void Reset_forgets_old_extremes()
    {
        WilliamsPercentR willr = new(3);
        willr.Update(Make.Bar(high: 1000m, low: 1m, close: 500m));
        willr.Update(Make.Bar(high: 1000m, low: 1m, close: 500m));

        willr.Reset();

        Assert.False(willr.HasInputs);
        Assert.False(willr.IsInitialized);
        Assert.Equal(0m, willr.Value);

        willr.Update(Make.Bar(high: 20m, low: 10m, close: 20m));
        Assert.Equal(0m, willr.Value); // would be near -98 if the old 1..1000 range had survived
    }
}
