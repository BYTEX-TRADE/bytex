using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Chaikin Money Flow (Marc Chaikin): for each bar in the rolling window of N bars,
// MFM = (2 * close - high - low) / (high - low) (0 when high == low), MFV = MFM * volume,
// and CMF = sum(MFV) / sum(volume) (0 when sum(volume) == 0).
public class ChaikinMoneyFlowTests
{
    [Fact]
    public void Values_match_the_hand_computed_example_and_window_eviction()
    {
        // Period 2:
        // Bar 1: (H=12, L=8, C=11, V=3) -> MFM = (22 - 12 - 8) / 4 = 0.5,  MFV = 1.5
        // Bar 2: (H=12, L=8, C=8,  V=1) -> MFM = (16 - 12 - 8) / 4 = -1.0, MFV = -1.0
        // Window [1, 2]: sum(MFV) = 0.5, sum(V) = 4 -> CMF = 0.125
        // Bar 3: (H=14, L=10, C=14, V=3) -> MFM = 1.0, MFV = 3.0
        // Window [2, 3]: sum(MFV) = -1.0 + 3.0 = 2.0, sum(V) = 4 -> CMF = 0.5
        ChaikinMoneyFlow cmf = new(2);

        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 11m, volume: 3m));
        Assert.True(cmf.HasInputs);
        Assert.False(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 8m, volume: 1m));
        Assert.True(cmf.IsInitialized);
        Assert.Equal(0.125m, cmf.Value);

        cmf.Update(Make.Bar(high: 14m, low: 10m, close: 14m, volume: 3m));
        Assert.Equal(0.5m, cmf.Value);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(14)]
    [InlineData(20)]
    public void Values_match_the_naive_reference_on_the_bar_series(int period)
    {
        decimal?[] want = Reference.Cmf(Series.Bars, period);
        ChaikinMoneyFlow cmf = new(period);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            cmf.Update(Make.Bar(Series.Bars[i]));
            Assert.Equal(want[i].HasValue, cmf.IsInitialized);
            if (want[i] is { } expected)
            {
                Check.Close(expected, cmf.Value, because: $"period {period}, index {i}");
                Assert.InRange(cmf.Value, -1m, 1m);
            }
        }
    }

    [Fact]
    public void Extremes_at_high_low_and_midpoint_read_plus_one_minus_one_and_zero()
    {
        ChaikinMoneyFlow cmf = new(1);

        cmf.Update(Make.Bar(high: 20m, low: 10m, close: 20m, volume: 5m));
        Assert.Equal(1m, cmf.Value);

        cmf.Update(Make.Bar(high: 20m, low: 10m, close: 10m, volume: 5m));
        Assert.Equal(-1m, cmf.Value);

        cmf.Update(Make.Bar(high: 20m, low: 10m, close: 15m, volume: 5m));
        Assert.Equal(0m, cmf.Value);
    }

    [Fact]
    public void A_zero_range_bar_contributes_zero_signed_volume_while_keeping_its_volume_in_the_denominator()
    {
        // Bar 1: (12, 8, 12, V=2) -> MFV = +2
        // Bar 2: (10, 10, 10, V=2) -> zero range -> MFV = 0, V = 2
        // Total signed volume = 2, total volume = 4 -> CMF = 0.5
        ChaikinMoneyFlow cmf = new(2);

        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 12m, volume: 2m));
        cmf.Update(Make.Bar(high: 10m, low: 10m, close: 10m, volume: 2m));

        Assert.True(cmf.IsInitialized);
        Assert.Equal(0.5m, cmf.Value);
    }

    [Fact]
    public void A_zero_volume_window_reports_zero_without_failing()
    {
        ChaikinMoneyFlow cmf = new(2);

        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 12m, volume: 0m));
        cmf.Update(Make.Bar(high: 15m, low: 9m, close: 9m, volume: 0m));

        Assert.True(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);
    }

    [Fact]
    public void It_becomes_initialized_on_exactly_the_Nth_bar()
    {
        ChaikinMoneyFlow cmf = new(4);
        Assert.False(cmf.HasInputs);

        for (int i = 1; i <= 3; i++)
        {
            cmf.Update(Make.Bar(high: 12m, low: 8m, close: 11m, volume: 2m));
            Assert.True(cmf.HasInputs);
            Assert.False(cmf.IsInitialized, $"after {i} bars");
        }

        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 11m, volume: 2m));
        Assert.True(cmf.IsInitialized);
        Assert.Equal(4, cmf.Period);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-20)]
    public void A_period_below_one_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChaikinMoneyFlow(period));
    }

    [Fact]
    public void It_refuses_inputs_without_bar_range_and_volume()
    {
        ChaikinMoneyFlow cmf = new(3);

        Assert.Throws<NotSupportedException>(() => cmf.UpdateRaw(10m));
        Assert.Throws<NotSupportedException>(() => cmf.Update(Make.Quote(10m, 11m)));
        Assert.Throws<NotSupportedException>(() => cmf.Update(Make.Trade(10m, 5m)));
    }

    [Fact]
    public void Reset_clears_both_rolling_windows_and_state()
    {
        ChaikinMoneyFlow cmf = new(2);
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 12m, volume: 50m));
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 12m, volume: 50m));
        Assert.Equal(1m, cmf.Value);

        cmf.Reset();

        Assert.False(cmf.HasInputs);
        Assert.False(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 11m, volume: 3m));
        Assert.False(cmf.IsInitialized);
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 8m, volume: 1m));
        Assert.True(cmf.IsInitialized);
        Assert.Equal(0.125m, cmf.Value);
    }
}
