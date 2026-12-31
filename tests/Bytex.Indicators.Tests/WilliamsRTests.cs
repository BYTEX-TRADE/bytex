using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Williams %R = (close - HH) / (HH - LL) * 100 over the period, in [-100, 0].
// A zero range (HH == LL) is reported as the -50 midpoint.
public class WilliamsRTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // period = 3
        // bar  H   L   C   HH  LL  %R
        // 3    11  7   8   12  7   (8-12)/5 = -80
        // 4    13  10  13  13  7   (13-13)/6 = 0
        WilliamsR willr = new(3);
        willr.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        willr.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        Assert.False(willr.IsInitialized);

        willr.Update(Make.Bar(high: 11m, low: 7m, close: 8m));
        Assert.True(willr.IsInitialized);
        Check.Close(-80m, willr.Value);

        willr.Update(Make.Bar(high: 13m, low: 10m, close: 13m));
        Check.Close(0m, willr.Value);
    }

    [Fact]
    public void Flat_window_reads_as_the_midpoint()
    {
        WilliamsR willr = new(2);
        willr.Update(Make.Bar(high: 5m, low: 5m, close: 5m));
        willr.Update(Make.Bar(high: 5m, low: 5m, close: 5m));
        Check.Close(-50m, willr.Value);
    }

    [Fact]
    public void Close_at_the_low_reads_as_minus_100()
    {
        WilliamsR willr = new(2);
        willr.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        willr.Update(Make.Bar(high: 9m, low: 7m, close: 7m));
        Check.Close(-100m, willr.Value);
    }

    [Fact]
    public void Reset_clears_state()
    {
        WilliamsR willr = new(2);
        willr.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        willr.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        willr.Reset();
        Assert.False(willr.HasInputs);
        Assert.False(willr.IsInitialized);
        Check.Close(0m, willr.Value);
    }

    [Fact]
    public void Period_must_be_positive()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new WilliamsR(0));
    }
}
