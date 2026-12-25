using Bytex.Core.Indicators;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Chaikin money flow: each bar signs its volume by (2*close - high - low) / (high - low); the value is the
// signed sum over the window divided by the window's total volume. Every expectation below is derived by
// hand from that definition, not from the implementation.
public class ChaikinMoneyFlowTests
{
    [Fact]
    public void It_matches_the_hand_computed_window_and_rolls()
    {
        ChaikinMoneyFlow cmf = new(2);

        // (12,8,11,3): multiplier (22-20)/4 = 0.5, signed volume 1.5.
        cmf.Update(Make.Bar(12m, 8m, 11m, volume: 3m));
        Assert.True(cmf.HasInputs);
        Assert.False(cmf.IsInitialized);

        // (12,8,8,1): multiplier (16-20)/4 = -1, signed volume -1. CMF = (1.5-1)/(3+1) = 0.125.
        cmf.Update(Make.Bar(12m, 8m, 8m, volume: 1m));
        Assert.True(cmf.IsInitialized);
        Assert.Equal(0.125m, cmf.Value);

        // (10,0,10,2): multiplier 1, signed volume 2. The first bar leaves the window,
        // so CMF = (-1+2)/(1+2) = 1/3.
        cmf.Update(Make.Bar(10m, 0m, 10m, volume: 2m));
        Check.Close(1m / 3m, cmf.Value, 0.0000000001m);
    }

    [Fact]
    public void A_close_on_the_high_is_one_and_on_the_low_is_minus_one()
    {
        ChaikinMoneyFlow cmf = new(1);

        cmf.Update(Make.Bar(12m, 8m, 12m, volume: 7m));
        Assert.Equal(1m, cmf.Value);

        cmf.Update(Make.Bar(12m, 8m, 8m, volume: 7m));
        Assert.Equal(-1m, cmf.Value);

        // Mid-range close: no pressure either way.
        cmf.Update(Make.Bar(12m, 8m, 10m, volume: 7m));
        Assert.Equal(0m, cmf.Value);
    }

    [Fact]
    public void A_zero_range_bar_signs_no_volume_but_still_counts_in_the_denominator()
    {
        ChaikinMoneyFlow cmf = new(2);

        cmf.Update(Make.Bar(10m, 10m, 10m, volume: 5m));   // zero range: signed 0
        cmf.Update(Make.Bar(12m, 8m, 12m, volume: 5m));    // signed 5

        // (0+5)/(5+5) = 0.5; if the zero-range volume left the denominator this would read 1.
        Assert.Equal(0.5m, cmf.Value);
    }

    [Fact]
    public void A_zero_volume_window_reports_zero_rather_than_an_undefined_ratio()
    {
        ChaikinMoneyFlow cmf = new(2);

        cmf.Update(Make.Bar(12m, 8m, 12m, volume: 0m));
        cmf.Update(Make.Bar(12m, 8m, 8m, volume: 0m));

        Assert.True(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);
    }

    [Fact]
    public void Reset_clears_the_window_and_the_flags()
    {
        ChaikinMoneyFlow cmf = new(2);
        cmf.Update(Make.Bar(12m, 8m, 11m, volume: 3m));
        cmf.Update(Make.Bar(12m, 8m, 8m, volume: 1m));
        Assert.Equal(0.125m, cmf.Value);

        cmf.Reset();
        Assert.False(cmf.HasInputs);
        Assert.False(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        // After reset the warm-up starts again: one bar is not a full window.
        cmf.Update(Make.Bar(12m, 8m, 12m, volume: 1m));
        Assert.False(cmf.IsInitialized);
        cmf.Update(Make.Bar(12m, 8m, 12m, volume: 1m));
        Assert.Equal(1m, cmf.Value);
    }

    [Fact]
    public void It_refuses_a_period_below_one_and_inputs_without_bar_volume()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChaikinMoneyFlow(0));

        ChaikinMoneyFlow cmf = new(2);
        Assert.Throws<NotSupportedException>(() => cmf.UpdateRaw(10m));
        Assert.Throws<NotSupportedException>(() => cmf.Update(Make.Quote(10m, 11m)));
        Assert.Throws<NotSupportedException>(() => cmf.Update(Make.Trade(10m)));
    }

    [Fact]
    public void The_factory_builds_it_by_name_with_the_conventional_default()
    {
        BuiltinIndicatorFactory factory = new();

        IIndicator byDefault = factory.Create("CMF", new Dictionary<string, string>());
        Assert.IsType<ChaikinMoneyFlow>(byDefault);
        Assert.Equal("CMF(20)", byDefault.Name);

        IIndicator byPeriod = factory.Create("cmf", new Dictionary<string, string> { ["period"] = "14" });
        Assert.Equal("CMF(14)", byPeriod.Name);
        Assert.Equal(14, ((ChaikinMoneyFlow)byPeriod).Period);
    }
}
