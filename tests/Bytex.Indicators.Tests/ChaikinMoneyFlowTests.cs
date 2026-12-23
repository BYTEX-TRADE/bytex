using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Chaikin Money Flow (CMF):
//   signedVolume = high == low ? 0 : volume * (2 * close - high - low) / (high - low)
//   CMF = sum(signedVolume, period) / sum(volume, period)
// A zero-range bar contributes 0 signed volume; a zero-volume window reports 0.
public class ChaikinMoneyFlowTests
{
    [Fact]
    public void It_matches_the_hand_calculated_volume_weighted_closing_pressure()
    {
        // Period 2:
        //   Bar 1: (H=12, L=8, C=11, V=3) -> multiplier = (22 - 12 - 8) / 4 = 0.5, signed = 1.5
        //   Bar 2: (H=12, L=8, C=8,  V=1) -> multiplier = (16 - 12 - 8) / 4 = -1,  signed = -1.0
        //   Window sum(signed) = 0.5, sum(volume) = 4 -> CMF = 0.5 / 4 = 0.125.
        ChaikinMoneyFlow cmf = new(2);

        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 11m, volume: 3m));
        Assert.True(cmf.HasInputs);
        Assert.False(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 8m, volume: 1m));
        Assert.True(cmf.IsInitialized);
        Check.Close(0.125m, cmf.Value);

        // Bar 3 evicts Bar 1:
        //   Bar 3: (H=14, L=10, C=14, V=3) -> multiplier = (28 - 14 - 10) / 4 = +1, signed = +3.0
        //   Window [Bar 2, Bar 3]: sum(signed) = -1 + 3 = 2, sum(volume) = 1 + 3 = 4 -> CMF = 0.5.
        cmf.Update(Make.Bar(high: 14m, low: 10m, close: 14m, volume: 3m));
        Check.Close(0.5m, cmf.Value);
    }

    [Fact]
    public void A_zero_range_bar_contributes_zero_signed_volume_while_keeping_its_volume()
    {
        // Bar 1: (H=12, L=8, C=12, V=2) -> signed = +2, vol = 2
        // Bar 2: (H=10, L=10, C=10, V=2) -> zero range -> signed = 0, vol = 2
        // Window: sum(signed) = 2, sum(volume) = 4 -> CMF = 0.5.
        ChaikinMoneyFlow cmf = new(2);

        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 12m, volume: 2m));
        cmf.Update(Make.Bar(high: 10m, low: 10m, close: 10m, volume: 2m));

        Assert.True(cmf.IsInitialized);
        Check.Close(0.5m, cmf.Value);
    }

    [Fact]
    public void A_zero_volume_window_reports_zero_instead_of_dividing_by_zero()
    {
        ChaikinMoneyFlow cmf = new(2);

        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 11m, volume: 0m));
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 9m, volume: 0m));

        Assert.True(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void A_period_below_one_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChaikinMoneyFlow(period));
    }

    [Fact]
    public void Non_bar_inputs_are_refused()
    {
        ChaikinMoneyFlow cmf = new(2);

        Assert.Throws<NotSupportedException>(() => cmf.UpdateRaw(10m));
        Assert.Throws<NotSupportedException>(() => cmf.Update(Make.Quote(10m, 11m)));
        Assert.Throws<NotSupportedException>(() => cmf.Update(Make.Trade(10m)));
    }

    [Fact]
    public void Reset_restores_fresh_state_for_exact_replay()
    {
        ChaikinMoneyFlow cmf = new(2);
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 11m, volume: 3m));
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 8m, volume: 1m));
        decimal firstRun = cmf.Value;

        cmf.Reset();

        Assert.False(cmf.HasInputs);
        Assert.False(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 11m, volume: 3m));
        Assert.False(cmf.IsInitialized);
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 8m, volume: 1m));
        Assert.True(cmf.IsInitialized);
        Assert.Equal(firstRun, cmf.Value);
    }
}
