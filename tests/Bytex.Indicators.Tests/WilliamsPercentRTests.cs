using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Williams %R: -100 * (HH - close) / (HH - LL) over the last period bars, the current bar included.
// The range is -100 (close at the lowest low) to 0 (close at the highest high); a flat window reads -50.
public class WilliamsPercentRTests
{
    [Fact]
    public void The_starter_vector_gives_minus_75()
    {
        // Period 3, bars (high, low, close) (10,8,9), (12,9,10), (11,8,9):
        // the final range is 8-12 and the close is 9, so -(12 - 9) / (12 - 8) * 100 = -75.
        WilliamsPercentR willr = new(3);
        willr.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        willr.Update(Make.Bar(high: 12m, low: 9m, close: 10m));

        willr.Update(Make.Bar(high: 11m, low: 8m, close: 9m));

        Check.Close(-75m, willr.Value);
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
    public void A_flat_window_gives_minus_50_instead_of_dividing_by_zero()
    {
        WilliamsPercentR willr = new(3);
        for (int i = 0; i < 3; i++)
        {
            willr.Update(Make.Bar(high: 100m, low: 100m, close: 100m));
        }

        Assert.Equal(-50m, willr.Value);
    }

    [Fact]
    public void It_is_not_initialized_before_the_window_fills()
    {
        WilliamsPercentR willr = new(4);
        for (int i = 1; i <= 3; i++)
        {
            willr.Update(Make.Bar(high: 10m + i, low: 9m, close: 10m));
            Assert.True(willr.HasInputs);
            Assert.False(willr.IsInitialized, $"after {i} bars");
        }

        willr.Update(Make.Bar(high: 14m, low: 9m, close: 10m));
        Assert.True(willr.IsInitialized);
    }

    [Fact]
    public void The_window_rolls_so_old_extremes_fall_out()
    {
        WilliamsPercentR willr = new(2);
        willr.Update(Make.Bar(high: 1000m, low: 1m, close: 500m));
        willr.Update(Make.Bar(high: 20m, low: 10m, close: 20m));

        willr.Update(Make.Bar(high: 20m, low: 10m, close: 10m));
        Assert.Equal(-100m, willr.Value); // the 1..1000 range has left the window; close is at the low of 10..20
    }

    [Fact]
    public void Raw_values_are_treated_as_bars_with_high_low_and_close_equal()
    {
        WilliamsPercentR willr = new(3);
        foreach (decimal v in new[] { 10m, 20m, 15m })
        {
            willr.UpdateRaw(v);
        }

        Assert.Equal(-50m, willr.Value); // -(20 - 15) / (20 - 10)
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
