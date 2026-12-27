using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Williams %R = -100 * (HH - close) / (HH - LL) over the last period bars, current bar included.
// 0 at the highest high, -100 at the lowest low. A flat window (HH == LL) reads -50.
public class WilliamsPercentRTests
{
    [Fact]
    public void First_complete_value_matches_the_hand_computed_range()
    {
        // period 3: (H, L, C) = (10, 8, 9), (12, 9, 10), (11, 8, 9)
        // Final window range is 8-12 and the close is 9: -100 * (12 - 9) / (12 - 8) = -75.
        WilliamsPercentR willr = new(3);
        willr.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        Assert.False(willr.IsInitialized);
        willr.Update(Make.Bar(high: 12m, low: 9m, close: 10m));
        Assert.False(willr.IsInitialized);

        willr.Update(Make.Bar(high: 11m, low: 8m, close: 9m));
        Assert.True(willr.IsInitialized);
        Check.Close(-75m, willr.Value);
    }

    [Fact]
    public void Close_at_the_highest_high_reads_zero_and_at_the_lowest_low_reads_minus_100()
    {
        WilliamsPercentR willr = new(3);
        willr.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        willr.Update(Make.Bar(high: 12m, low: 9m, close: 10m));
        willr.Update(Make.Bar(high: 12m, low: 9m, close: 12m));
        Check.Close(0m, willr.Value);

        willr.Update(Make.Bar(high: 11m, low: 8m, close: 8m));
        Check.Close(-100m, willr.Value);
    }

    [Fact]
    public void Flat_window_reads_minus_50()
    {
        WilliamsPercentR willr = new(3);
        willr.Update(Make.Bar(high: 10m, low: 10m, close: 10m));
        willr.Update(Make.Bar(high: 10m, low: 10m, close: 10m));
        willr.Update(Make.Bar(high: 10m, low: 10m, close: 10m));
        Check.Close(-50m, willr.Value);
    }

    [Fact]
    public void Window_rolls_so_old_extremes_drop_out()
    {
        // period 2. First window range is 8-20, close 10: -100 * (20 - 10) / 12 = -83.333...
        // After the 20 high leaves the window the range is 8-11, close 10:
        // -100 * (11 - 10) / (11 - 8) = -33.333...
        WilliamsPercentR willr = new(2);
        willr.Update(Make.Bar(high: 20m, low: 18m, close: 19m));
        willr.Update(Make.Bar(high: 11m, low: 8m, close: 10m));
        Check.Close(-100m * 10m / 12m, willr.Value);

        willr.Update(Make.Bar(high: 11m, low: 9m, close: 10m));
        Check.Close(-100m / 3m, willr.Value);
    }

    [Fact]
    public void Reset_clears_the_window_and_the_value()
    {
        WilliamsPercentR willr = new(2);
        willr.Update(Make.Bar(high: 12m, low: 9m, close: 10m));
        willr.Update(Make.Bar(high: 11m, low: 8m, close: 9m));
        Assert.True(willr.IsInitialized);

        willr.Reset();
        Assert.False(willr.HasInputs);
        Assert.False(willr.IsInitialized);
        Check.Close(0m, willr.Value);

        willr.Update(Make.Bar(high: 10m, low: 8m, close: 10m));
        Assert.False(willr.IsInitialized);
        Check.Close(0m, willr.Value);
    }

    [Fact]
    public void Factory_creates_it_under_WILLR_with_the_default_period()
    {
        BuiltinIndicatorFactory factory = new();
        WilliamsPercentR willr = Assert.IsType<WilliamsPercentR>(
            factory.Create("WILLR", new Dictionary<string, string>()));
        Assert.Equal(WilliamsPercentR.DefaultPeriod, willr.Period);
    }
}
