using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

public class WilliamsPercentRTests
{
    [Fact]
    public void First_complete_period_matches_the_hand_calculated_starter_example()
    {
        // Over the last three bars, HH=12, LL=8, and close=9:
        // -100 * (12 - 9) / (12 - 8) = -75.
        WilliamsPercentR willr = new(3);
        willr.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        willr.Update(Make.Bar(high: 12m, low: 9m, close: 10m));

        Assert.True(willr.HasInputs);
        Assert.False(willr.IsInitialized);
        Assert.Equal(0m, willr.Value);

        willr.Update(Make.Bar(high: 11m, low: 8m, close: 9m));

        Assert.True(willr.IsInitialized);
        Assert.Equal(-75m, willr.Value);
    }

    [Fact]
    public void Close_at_the_window_high_is_zero_and_close_at_the_low_is_minus_one_hundred()
    {
        WilliamsPercentR willr = new(2);
        willr.Update(Make.Bar(high: 10m, low: 5m, close: 7m));
        willr.Update(Make.Bar(high: 12m, low: 6m, close: 12m));
        Assert.Equal(0m, willr.Value);

        willr.Update(Make.Bar(high: 11m, low: 4m, close: 4m));
        Assert.Equal(-100m, willr.Value);
    }

    [Fact]
    public void A_flat_window_reports_the_midpoint()
    {
        WilliamsPercentR willr = new(2);
        willr.Update(Make.Bar(high: 10m, low: 10m, close: 10m));
        Assert.False(willr.IsInitialized);

        willr.Update(Make.Bar(high: 10m, low: 10m, close: 10m));

        Assert.True(willr.IsInitialized);
        Assert.Equal(-50m, willr.Value);
    }

    [Fact]
    public void Raw_values_are_treated_as_bars_with_high_low_and_close_equal()
    {
        WilliamsPercentR willr = new(3);
        willr.UpdateRaw(10m);
        willr.UpdateRaw(20m);
        willr.UpdateRaw(15m);

        Assert.True(willr.IsInitialized);
        Assert.Equal(-50m, willr.Value);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(14)]
    public void Every_initialized_value_matches_the_from_scratch_reference(int period)
    {
        decimal?[] expected = Reference.WilliamsPercentR(Series.Bars, period);
        WilliamsPercentR willr = new(period);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            willr.Update(Make.Bar(Series.Bars[i]));
            Assert.Equal(expected[i].HasValue, willr.IsInitialized);
            if (expected[i] is { } value)
            {
                Check.Close(value, willr.Value, because: $"period {period}, bar {i}");
            }
        }
    }

    [Fact]
    public void Reset_clears_the_window_and_value()
    {
        WilliamsPercentR willr = new(2);
        willr.Update(Make.Bar(high: 1000m, low: 1m, close: 500m));
        willr.Update(Make.Bar(high: 1000m, low: 1m, close: 500m));
        Assert.True(willr.IsInitialized);

        willr.Reset();

        Assert.False(willr.HasInputs);
        Assert.False(willr.IsInitialized);
        Assert.Equal(0m, willr.Value);

        willr.Update(Make.Bar(high: 20m, low: 12m, close: 20m));
        Assert.True(willr.HasInputs);
        Assert.False(willr.IsInitialized);
        Assert.Equal(0m, willr.Value);

        willr.Update(Make.Bar(high: 22m, low: 15m, close: 20m));
        Assert.True(willr.IsInitialized);
        Assert.Equal(-20m, willr.Value); // -100 * (22 - 20) / (22 - 12)
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_period_below_one_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new WilliamsPercentR(period));
    }
}
