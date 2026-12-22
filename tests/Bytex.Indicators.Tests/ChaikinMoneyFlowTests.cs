using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Independently derived expectations for Chaikin Money Flow (CMF):
//   MFM_i = (2 * Close_i - High_i - Low_i) / (High_i - Low_i)   (0 when High_i == Low_i)
//   CMF   = sum(MFM_i * Volume_i) / sum(Volume_i)                (0 when sum(Volume_i) == 0)
public class ChaikinMoneyFlowTests
{
    [Fact]
    public void Computes_exact_volume_weighted_closing_pressure_over_rolling_window()
    {
        // Bar 1: (H=12, L=8, C=11, V=3) -> MFM = (22 - 12 - 8) / 4 = +0.5, signed = +1.5
        // Bar 2: (H=12, L=8, C=8,  V=1) -> MFM = (16 - 12 - 8) / 4 = -1.0, signed = -1.0
        // Window sum signed = 0.5, total volume = 4 -> CMF = 0.5 / 4 = 0.125
        ChaikinMoneyFlow cmf = new(period: 2);

        cmf.Update(Make.Bar(12m, 8m, 11m, volume: 3m));
        Assert.True(cmf.HasInputs);
        Assert.False(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        cmf.Update(Make.Bar(12m, 8m, 8m, volume: 1m));
        Assert.True(cmf.IsInitialized);
        Assert.Equal(0.125m, cmf.Value);

        // Bar 3: (H=20, L=10, C=20, V=4) -> MFM = +1.0, signed = +4.0
        // Active window = Bar 2 (-1.0, vol 1) + Bar 3 (+4.0, vol 4) -> 3.0 / 5.0 = 0.6
        cmf.Update(Make.Bar(20m, 10m, 20m, volume: 4m));
        Assert.Equal(0.6m, cmf.Value);
    }

    [Fact]
    public void Bounds_at_plus_one_minus_one_and_zero_at_midpoint()
    {
        ChaikinMoneyFlow cmf = new(period: 2);

        cmf.Update(Make.Bar(10m, 6m, 10m, volume: 5m));
        cmf.Update(Make.Bar(12m, 8m, 12m, volume: 3m));
        Assert.Equal(1m, cmf.Value);

        cmf.Update(Make.Bar(12m, 8m, 8m, volume: 2m));
        cmf.Update(Make.Bar(10m, 6m, 6m, volume: 8m));
        Assert.Equal(-1m, cmf.Value);

        cmf.Update(Make.Bar(14m, 10m, 12m, volume: 4m));
        cmf.Update(Make.Bar(20m, 10m, 15m, volume: 6m));
        Assert.Equal(0m, cmf.Value);
    }

    [Fact]
    public void Zero_range_bar_contributes_zero_signed_volume_while_retaining_denominator_volume()
    {
        // Bar 1: (H=10, L=6, C=10, V=2) -> signed = +2.0, vol = 2
        // Bar 2: (H=10, L=10, C=10, V=6) -> zero range -> signed = 0.0, vol = 6
        // CMF = (2.0 + 0.0) / (2 + 6) = 0.25
        ChaikinMoneyFlow cmf = new(period: 2);

        cmf.Update(Make.Bar(10m, 6m, 10m, volume: 2m));
        cmf.Update(Make.Bar(10m, 10m, 10m, volume: 6m));

        Assert.True(cmf.IsInitialized);
        Assert.Equal(0.25m, cmf.Value);
    }

    [Fact]
    public void Zero_volume_window_returns_zero_and_recovers_cleanly_when_volume_returns()
    {
        ChaikinMoneyFlow cmf = new(period: 2);

        cmf.Update(Make.Bar(12m, 8m, 11m, volume: 0m));
        cmf.Update(Make.Bar(14m, 10m, 10m, volume: 0m));

        Assert.True(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        // Bar 3 introduces volume 5 with close at high (+1.0): (0 + 5) / (0 + 5) = 1.0
        cmf.Update(Make.Bar(15m, 11m, 15m, volume: 5m));
        Assert.Equal(1m, cmf.Value);
    }

    [Fact]
    public void Evicting_fractional_bars_leaves_no_cumulative_rounding_residual()
    {
        // Range = 3 produces 1/3 if divided before multiplying by volume.
        // Bar 1: (H=13, L=10, C=11, V=3) -> numerator = -1, signed = (-1 * 3) / 3 = -1
        // Bar 2: (H=13, L=10, C=12, V=3) -> numerator = +1, signed = (+1 * 3) / 3 = +1
        // Window sum = 0 -> CMF = 0 exactly.
        ChaikinMoneyFlow cmf = new(period: 2);

        cmf.Update(Make.Bar(13m, 10m, 11m, volume: 3m));
        cmf.Update(Make.Bar(13m, 10m, 12m, volume: 3m));
        Assert.Equal(0m, cmf.Value);

        // Bar 3 evicts Bar 1: Bar 2 (+1, V=3) + Bar 3 (+3, V=3) -> 4 / 6 = 2/3
        cmf.Update(Make.Bar(13m, 10m, 13m, volume: 3m));
        Check.Close(2m / 3m, cmf.Value, 0.0000000001m);

        // Two midpoint bars clear the fractional window completely -> exact 0
        cmf.Update(Make.Bar(12m, 8m, 10m, volume: 2m));
        cmf.Update(Make.Bar(12m, 8m, 10m, volume: 2m));
        Assert.Equal(0m, cmf.Value);
    }

    [Fact]
    public void Refuses_inputs_without_bar_range_and_volume()
    {
        ChaikinMoneyFlow cmf = new(period: 5);

        Assert.Throws<NotSupportedException>(() => cmf.UpdateRaw(100m));
        Assert.Throws<NotSupportedException>(() => cmf.Update(Make.Quote(99m, 101m)));
        Assert.Throws<NotSupportedException>(() => cmf.Update(Make.Trade(100m)));
    }

    [Fact]
    public void Reset_restores_initial_state_and_replays_identically()
    {
        ChaikinMoneyFlow cmf = new(period: 2);

        cmf.Update(Make.Bar(12m, 8m, 11m, volume: 3m));
        cmf.Update(Make.Bar(12m, 8m, 8m, volume: 1m));
        decimal first = cmf.Value;

        cmf.Reset();
        Assert.False(cmf.HasInputs);
        Assert.False(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        cmf.Update(Make.Bar(12m, 8m, 11m, volume: 3m));
        Assert.False(cmf.IsInitialized);
        cmf.Update(Make.Bar(12m, 8m, 8m, volume: 1m));
        Assert.True(cmf.IsInitialized);
        Assert.Equal(first, cmf.Value);
    }

    [Fact]
    public void Period_below_one_is_rejected_by_name()
    {
        Assert.Equal("period", Assert.Throws<ArgumentOutOfRangeException>(() => new ChaikinMoneyFlow(0)).ParamName);
        Assert.Equal("period", Assert.Throws<ArgumentOutOfRangeException>(() => new ChaikinMoneyFlow(-5)).ParamName);
    }
}
