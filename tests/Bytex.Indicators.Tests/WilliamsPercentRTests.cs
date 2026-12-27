using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Williams %R: -100 * (HH - close) / (HH - LL) over period bars, in [-100, 0].
// A flat window (HH == LL) is reported as the -50 midpoint.
public class WilliamsPercentRTests
{
    [Fact]
    public void Value_matches_a_hand_computed_table()
    {
        // period = 3: HH = 12, LL = 8, close = 9
        // -100 * (12 - 9) / (12 - 8) = -75
        WilliamsPercentR willr = new(3);
        willr.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        willr.Update(Make.Bar(high: 12m, low: 9m, close: 10m));
        Assert.False(willr.IsInitialized);

        willr.Update(Make.Bar(high: 11m, low: 8m, close: 9m));
        Assert.True(willr.IsInitialized);
        Check.Close(-75m, willr.Value);
    }

    [Fact]
    public void Close_at_the_highest_high_reads_zero()
    {
        WilliamsPercentR willr = new(2);
        willr.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        willr.Update(Make.Bar(high: 12m, low: 9m, close: 12m));
        Check.Close(0m, willr.Value);
    }

    [Fact]
    public void Close_at_the_lowest_low_reads_minus_100()
    {
        WilliamsPercentR willr = new(2);
        willr.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        willr.Update(Make.Bar(high: 12m, low: 9m, close: 8m));
        Check.Close(-100m, willr.Value);
    }

    [Fact]
    public void Flat_window_reads_the_midpoint()
    {
        WilliamsPercentR willr = new(3);
        willr.Update(Make.Bar(high: 10m, low: 10m, close: 10m));
        willr.Update(Make.Bar(high: 10m, low: 10m, close: 10m));
        willr.Update(Make.Bar(high: 10m, low: 10m, close: 10m));
        Assert.True(willr.IsInitialized);
        Check.Close(-50m, willr.Value);
    }

    [Fact]
    public void Window_rolls_old_bars_out()
    {
        WilliamsPercentR willr = new(2);
        willr.Update(Make.Bar(high: 20m, low: 4m, close: 10m));
        willr.Update(Make.Bar(high: 12m, low: 8m, close: 10m));
        Check.Close(-62.5m, willr.Value);

        // The 20/4 bar leaves the window: HH = 12, LL = 8, close = 9.
        willr.Update(Make.Bar(high: 11m, low: 9m, close: 9m));
        Check.Close(-75m, willr.Value);
    }

    [Fact]
    public void Reset_clears_the_window()
    {
        WilliamsPercentR willr = new(2);
        willr.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        willr.Update(Make.Bar(high: 12m, low: 9m, close: 10m));
        Assert.True(willr.IsInitialized);

        willr.Reset();
        Assert.False(willr.IsInitialized);
        Check.Close(-50m, willr.Value);
    }
}
