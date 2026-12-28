using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Williams %R = -100 * (HH - close) / (HH - LL) over the last `period` bars, current bar included.
// 0 is a close on the highest high, -100 a close on the lowest low, a flat window reads -50.
public class WilliamsPercentRTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // period = 3
        // bar   H   L   C     HH  LL   %R
        // 1     10  8   9     10  8    -100*(10-9)/2    = -50
        // 2     11  9   10    11  8    -100*(11-10)/3   = -33.333...
        // 3     12  9   11    12  8    -100*(12-11)/4   = -25
        // 4     11  8   8.5   12  8    -100*(12-8.5)/4  = -87.5
        // 5     10  7   7.5   12  7    -100*(12-7.5)/5  = -90
        WilliamsPercentR willr = new(3);

        willr.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        Check.Close(-50m, willr.Value);
        Assert.False(willr.IsInitialized);

        willr.Update(Make.Bar(high: 11m, low: 9m, close: 10m));
        Check.Close(-100m / 3m, willr.Value);
        Assert.False(willr.IsInitialized);

        willr.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        Check.Close(-25m, willr.Value);
        Assert.True(willr.IsInitialized);

        willr.Update(Make.Bar(high: 11m, low: 8m, close: 8.5m));
        Check.Close(-87.5m, willr.Value);

        willr.Update(Make.Bar(high: 10m, low: 7m, close: 7.5m));
        Check.Close(-90m, willr.Value);
    }

    [Fact]
    public void The_starter_issue_example_gives_minus_75()
    {
        // (10,8,9), (12,9,10), (11,8,9): final range 8-12, close 9, -100*(12-9)/4 = -75.
        WilliamsPercentR willr = new(3);
        willr.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        willr.Update(Make.Bar(high: 12m, low: 9m, close: 10m));
        willr.Update(Make.Bar(high: 11m, low: 8m, close: 9m));

        Assert.Equal(-75m, willr.Value);
        Assert.True(willr.IsInitialized);
    }

    [Fact]
    public void A_close_on_the_highest_high_gives_0_and_on_the_lowest_low_gives_minus_100()
    {
        WilliamsPercentR willr = new(2);
        willr.Update(Make.Bar(high: 10m, low: 5m, close: 7m));

        willr.Update(Make.Bar(high: 12m, low: 6m, close: 12m));
        Assert.Equal(0m, willr.Value);

        willr.Update(Make.Bar(high: 11m, low: 4m, close: 4m));
        Assert.Equal(-100m, willr.Value);
    }

    [Fact]
    public void A_flat_window_gives_the_midpoint_instead_of_dividing_by_zero()
    {
        WilliamsPercentR willr = new(3);
        for (int i = 0; i < 3; i++)
        {
            willr.Update(Make.Bar(high: 100m, low: 100m, close: 100m));
        }

        Assert.Equal(-50m, willr.Value);
        Assert.True(willr.IsInitialized);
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
        Assert.Equal(0m, willr.Value); // would be about -98 if the old 1..1000 range had survived
    }
}
