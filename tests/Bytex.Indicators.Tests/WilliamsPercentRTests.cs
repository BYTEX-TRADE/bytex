using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

public class WilliamsPercentRTests
{
    [Fact]
    public void Values_match_a_hand_computed_window()
    {
        WilliamsPercentR willr = new(3);

        willr.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        Assert.False(willr.IsInitialized);

        willr.Update(Make.Bar(high: 12m, low: 9m, close: 10m));
        Assert.False(willr.IsInitialized);

        willr.Update(Make.Bar(high: 11m, low: 8m, close: 9m));
        Assert.True(willr.IsInitialized);
        Assert.Equal(-75m, willr.Value);
    }

    [Fact]
    public void A_close_at_the_highest_high_is_zero_and_at_the_lowest_low_is_minus_one_hundred()
    {
        WilliamsPercentR willr = new(2);
        willr.Update(Make.Bar(high: 10m, low: 5m, close: 7m));

        willr.Update(Make.Bar(high: 12m, low: 6m, close: 12m));
        Assert.Equal(0m, willr.Value);

        willr.Update(Make.Bar(high: 11m, low: 4m, close: 4m));
        Assert.Equal(-100m, willr.Value);
    }

    [Fact]
    public void A_flat_window_reads_minus_fifty()
    {
        WilliamsPercentR willr = new(2);
        willr.Update(Make.Bar(high: 100m, low: 100m, close: 100m));
        willr.Update(Make.Bar(high: 100m, low: 100m, close: 100m));

        Assert.True(willr.IsInitialized);
        Assert.Equal(-50m, willr.Value);
    }

    [Fact]
    public void It_is_not_initialized_until_the_window_is_full()
    {
        WilliamsPercentR willr = new(4);
        for (int i = 1; i <= 3; i++)
        {
            willr.Update(Make.Bar(high: 10m + i, low: 9m, close: 10m));
            Assert.True(willr.HasInputs);
            Assert.False(willr.IsInitialized, $"after {i} bars");
        }

        willr.Update(Make.Bar(high: 14m, low: 9m, close: 13m));
        Assert.True(willr.IsInitialized);
    }

    [Fact]
    public void Raw_values_are_treated_as_bars_with_equal_high_low_and_close()
    {
        WilliamsPercentR willr = new(3);
        foreach (decimal value in new[] { 10m, 20m, 15m })
        {
            willr.UpdateRaw(value);
        }

        Assert.True(willr.IsInitialized);
        Assert.Equal(-50m, willr.Value);
    }

    [Fact]
    public void Reset_forgets_the_old_extremes()
    {
        WilliamsPercentR willr = new(3);
        willr.Update(Make.Bar(high: 1000m, low: 1m, close: 500m));
        willr.Update(Make.Bar(high: 1000m, low: 1m, close: 500m));
        willr.Update(Make.Bar(high: 1000m, low: 1m, close: 500m));
        Assert.Equal(-100m * (1000m - 500m) / 999m, willr.Value);

        willr.Reset();

        Assert.False(willr.HasInputs);
        Assert.False(willr.IsInitialized);
        Assert.Equal(0m, willr.Value);

        willr.Update(Make.Bar(high: 20m, low: 10m, close: 20m));
        willr.Update(Make.Bar(high: 20m, low: 10m, close: 20m));
        willr.Update(Make.Bar(high: 20m, low: 10m, close: 20m));
        Assert.Equal(0m, willr.Value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_period_below_one_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new WilliamsPercentR(period));
    }
}
