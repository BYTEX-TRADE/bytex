using Bytex.Core;
using Bytex.Indicators;
using Bytex.Testing;
using Xunit;

namespace Bytex.Indicators.Tests;

public class WilliamsPercentRTests
{
    [Fact]
    public void Close_near_the_low_of_the_range_reads_minus_75()
    {
        var willr = new WilliamsPercentR(period: 3);
        willr.Update(Make.Bar(open: 9m, high: 10m, low: 8m, close: 9m));
        willr.Update(Make.Bar(open: 10m, high: 12m, low: 9m, close: 10m));
        Assert.False(willr.IsInitialized);
        willr.Update(Make.Bar(open: 9m, high: 11m, low: 8m, close: 9m));
        Assert.True(willr.IsInitialized);
        Assert.Equal(-75m, willr.Value);
    }

    [Fact]
    public void Close_at_the_highest_high_reads_zero()
    {
        var willr = new WilliamsPercentR(period: 2);
        willr.Update(Make.Bar(open: 9m, high: 10m, low: 8m, close: 9m));
        willr.Update(Make.Bar(open: 11m, high: 12m, low: 10m, close: 12m));
        Assert.Equal(0m, willr.Value);
    }

    [Fact]
    public void Close_at_the_lowest_low_reads_minus_100()
    {
        var willr = new WilliamsPercentR(period: 2);
        willr.Update(Make.Bar(open: 9m, high: 10m, low: 8m, close: 9m));
        willr.Update(Make.Bar(open: 9m, high: 11m, low: 8m, close: 8m));
        Assert.Equal(-100m, willr.Value);
    }

    [Fact]
    public void Flat_window_reads_minus_50()
    {
        var willr = new WilliamsPercentR(period: 3);
        willr.UpdateBar(10m);
        willr.UpdateBar(10m);
        willr.UpdateBar(10m);
        Assert.True(willr.IsInitialized);
        Assert.Equal(-50m, willr.Value);
    }

    [Fact]
    public void Reset_clears_the_window()
    {
        var willr = new WilliamsPercentR(period: 2);
        willr.UpdateBar(10m);
        willr.UpdateBar(11m);
        Assert.True(willr.IsInitialized);
        willr.Reset();
        Assert.False(willr.IsInitialized);
        Assert.False(willr.HasInputs);
    }
}
