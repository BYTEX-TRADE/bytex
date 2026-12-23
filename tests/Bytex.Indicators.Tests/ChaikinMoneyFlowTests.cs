using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Money flow multiplier = ((close - low) - (high - close)) / (high - low): +1 at the high, -1 at the low,
// 0 mid-range or on a bar with no range. Money flow volume = multiplier * volume.
// CMF = sum of money flow volume over the period / sum of volume over the period.
public class ChaikinMoneyFlowTests
{
    [Fact]
    public void It_weights_where_the_close_sat_in_the_range_by_the_volume_that_traded()
    {
        ChaikinMoneyFlow cmf = new(3);

        cmf.Update(Make.Bar(12m, 10m, 12m, volume: 100m));      // multiplier +1, money flow volume +100
        cmf.Update(Make.Bar(12m, 10m, 11m, volume: 100m));      // multiplier 0, money flow volume 0
        Assert.False(cmf.IsInitialized);

        cmf.Update(Make.Bar(12m, 10m, 11.5m, volume: 200m));    // multiplier +0.5, money flow volume +100

        Assert.True(cmf.IsInitialized);
        Check.Close(200m / 400m, cmf.Value);

        // The first bar leaves the window: 0 + 100 - 100 over 100 + 200 + 100 of volume.
        cmf.Update(Make.Bar(12m, 10m, 10m, volume: 100m));      // multiplier -1, money flow volume -100
        Check.Close(0m, cmf.Value);
    }

    [Fact]
    public void A_bar_with_no_range_counts_its_volume_but_takes_no_side()
    {
        ChaikinMoneyFlow cmf = new(2);

        cmf.Update(Make.Bar(10m, 10m, 10m, volume: 300m));      // no range: multiplier 0, volume still counts
        cmf.Update(Make.Bar(12m, 10m, 12m, volume: 100m));      // multiplier +1

        Check.Close(100m / 400m, cmf.Value);
    }

    [Fact]
    public void A_period_that_traded_nothing_reads_zero_rather_than_dividing_by_it()
    {
        ChaikinMoneyFlow cmf = new(2);

        cmf.Update(Make.Bar(12m, 10m, 12m, volume: 0m));
        cmf.Update(Make.Bar(12m, 10m, 10m, volume: 0m));

        Assert.True(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);
    }

    [Fact]
    public void It_refuses_what_carries_no_volume()
    {
        ChaikinMoneyFlow cmf = new(2);

        Assert.Throws<NotSupportedException>(() => cmf.Update(Make.Quote(10m, 11m)));
        Assert.Throws<NotSupportedException>(() => cmf.Update(Make.Trade(10m)));
        Assert.Throws<NotSupportedException>(() => cmf.UpdateRaw(10m));
    }

    [Fact]
    public void Reset_returns_it_to_uninitialized()
    {
        ChaikinMoneyFlow cmf = new(1);
        cmf.Update(Make.Bar(12m, 10m, 12m, volume: 100m));
        Assert.True(cmf.IsInitialized);
        Assert.Equal(1m, cmf.Value);

        cmf.Reset();

        Assert.False(cmf.IsInitialized);
        Assert.False(cmf.HasInputs);
        Assert.Equal(0m, cmf.Value);
    }
}
