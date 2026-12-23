using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

public sealed class WilliamsPercentRTests
{
    [Fact]
    public void Close_near_the_low_of_the_range_reads_minus_75()
    {
        var willr = new WilliamsPercentR(period: 3);
        willr.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        willr.Update(Make.Bar(high: 12m, low: 9m, close: 10m));
        Assert.False(willr.IsInitialized);
        willr.Update(Make.Bar(high: 11m, low: 8m, close: 9m));
        Assert.True(willr.IsInitialized);
        Assert.Equal(-75m, willr.Value);
    }

    [Fact]
    public void Close_at_the_highest_high_reads_zero()
    {
        var willr = new WilliamsPercentR(period: 2);
        willr.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        willr.Update(Make.Bar(high: 12m, low: 10m, close: 12m));
        Assert.Equal(0m, willr.Value);
    }

    [Fact]
    public void Close_at_the_lowest_low_reads_minus_100()
    {
        var willr = new WilliamsPercentR(period: 2);
        willr.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        willr.Update(Make.Bar(high: 11m, low: 8m, close: 8m));
        Assert.Equal(-100m, willr.Value);
    }

    [Fact]
    public void Flat_window_reads_minus_50()
    {
        var willr = new WilliamsPercentR(period: 3);
        willr.UpdateRaw(10m);
        willr.UpdateRaw(10m);
        willr.UpdateRaw(10m);
        Assert.True(willr.IsInitialized);
        Assert.Equal(-50m, willr.Value);
    }

    [Fact]
    public void Reset_clears_the_window()
    {
        var willr = new WilliamsPercentR(period: 2);
        willr.UpdateRaw(10m);
        willr.UpdateRaw(11m);
        Assert.True(willr.IsInitialized);
        willr.Reset();
        Assert.False(willr.IsInitialized);
        Assert.False(willr.HasInputs);
    }
}
