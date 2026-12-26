using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Williams %R: %R = -100 * (HH - close) / (HH - LL) over the last `period` bars, current bar included.
// Expectations below were derived by hand from the formula (and cross-checked with an independent
// Python calculation), not from the indicator's own code. A flat window (HH == LL) reads -50, the
// midpoint, by the same convention the stochastic oscillator uses. IsInitialized is set once the
// window has filled, which is when the value is the textbook one.
public class WilliamsPercentRTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // period = 3
        // bar   H     L     C      HH   LL   %R
        // 1     10    8     9      -    -    (window not full)
        // 2     12    9     10     -    -    (window not full)
        // 3     11    8     9      12   8    -100 * (12 - 9) / (12 - 8)   = -75
        // 4     13    10    13     13   8    -100 * (13 - 13) / (13 - 8)  = 0
        // 5     12    10    10     13   8    -100 * (13 - 10) / (13 - 8)  = -60
        // 6     11    10    10.5   13   10   -100 * (13 - 10.5) / (13 - 10) = -83.333...
        WilliamsPercentR willr = new(3);

        willr.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        Assert.False(willr.IsInitialized);
        willr.Update(Make.Bar(high: 12m, low: 9m, close: 10m));
        Assert.False(willr.IsInitialized);

        willr.Update(Make.Bar(high: 11m, low: 8m, close: 9m));
        Assert.True(willr.IsInitialized);
        Check.Close(-75m, willr.Value);

        willr.Update(Make.Bar(high: 13m, low: 10m, close: 13m));
        Check.Close(0m, willr.Value);

        willr.Update(Make.Bar(high: 12m, low: 10m, close: 10m));
        Check.Close(-60m, willr.Value);

        willr.Update(Make.Bar(high: 11m, low: 10m, close: 10.5m));
        Check.Close(-100m * 2.5m / 3m, willr.Value);
    }

    [Fact]
    public void A_close_at_the_lowest_low_reads_minus_100()
    {
        WilliamsPercentR willr = new(3);
        willr.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        willr.Update(Make.Bar(high: 12m, low: 9m, close: 10m));
        willr.Update(Make.Bar(high: 11m, low: 8m, close: 8m));
        Check.Close(-100m, willr.Value);
    }

    [Fact]
    public void A_flat_window_reads_minus_50()
    {
        WilliamsPercentR willr = new(3);
        willr.Update(Make.Bar(high: 10m, low: 10m, close: 10m));
        willr.Update(Make.Bar(high: 10m, low: 10m, close: 10m));
        willr.Update(Make.Bar(high: 10m, low: 10m, close: 10m));
        Assert.True(willr.IsInitialized);
        Check.Close(-50m, willr.Value);
    }

    [Fact]
    public void Reset_clears_the_window_and_the_value()
    {
        WilliamsPercentR willr = new(3);
        willr.Update(Make.Bar(high: 11m, low: 8m, close: 9m));
        willr.Update(Make.Bar(high: 12m, low: 9m, close: 10m));
        willr.Update(Make.Bar(high: 11m, low: 8m, close: 9m));
        Assert.True(willr.IsInitialized);

        willr.Reset();
        Assert.False(willr.HasInputs);
        Assert.False(willr.IsInitialized);
        Check.Close(0m, willr.Value);

        willr.Update(Make.Bar(high: 11m, low: 8m, close: 9m));
        Assert.False(willr.IsInitialized);
    }

    [Fact]
    public void The_factory_builds_it_under_WILLR()
    {
        BuiltinIndicatorFactory factory = new();
        Bytex.Core.Indicators.IIndicator indicator = factory.Create("WILLR", new Dictionary<string, string> { ["period"] = "14" });
        Assert.IsType<WilliamsPercentR>(indicator);
        Assert.Equal("WILLR(14)", indicator.Name);
    }
}
