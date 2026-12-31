// Intended location: tests/Bytex.Indicators.Tests/WilliamsPercentRTests.cs
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Williams %R = (HH - close) / (HH - LL) * -100 over the last period bars.
// 0 at the highest high, -100 at the lowest low, -50 on a flat window.
// Expected values below are hand-computed (see the table) and were also
// reproduced by an independent calculation outside the engine.
public class WilliamsPercentRTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // period = 3
        // bar   H   L   C    HH  LL   %R
        // 3     11  7   8    12  7    (12-8)/5  * -100 = -80
        // 4     13  10  13   13  7    (13-13)/6 * -100 = 0
        // 5     12  10  10   13  7    (13-10)/6 * -100 = -50
        WilliamsPercentR willr = new(3);
        willr.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        willr.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        Assert.False(willr.IsInitialized);

        willr.Update(Make.Bar(high: 11m, low: 7m, close: 8m));
        Assert.True(willr.IsInitialized);
        Check.Close(-80m, willr.Value);

        willr.Update(Make.Bar(high: 13m, low: 10m, close: 13m));
        Check.Close(0m, willr.Value);

        willr.Update(Make.Bar(high: 12m, low: 10m, close: 10m));
        Check.Close(-50m, willr.Value);
    }

    [Fact]
    public void A_close_on_the_high_gives_0_and_a_close_on_the_low_gives_minus_100()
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

        Assert.Equal(-50m, willr.Value); // (20 - 15) / (20 - 10) * -100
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
