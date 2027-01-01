using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

public class ChaikinMoneyFlowTests
{
    // Period 2 worked example:
    // Bar 1: (H=12, L=8, C=11, V=3) -> mfm = (2*11 - 12 - 8) / (12 - 8) = 2/4 = 0.5, signedVol = 1.5
    // Bar 2: (H=12, L=8, C=8,  V=1) -> mfm = (2*8  - 12 - 8) / (12 - 8) = -4/4 = -1, signedVol = -1
    // Window sum: signedVol = 0.5, totalVol = 4 -> CMF = 0.5 / 4 = 0.125
    // Bar 3: (H=14, L=10, C=14, V=3) -> mfm = 1, signedVol = 3
    // Window (bars 2..3): signedVol = -1 + 3 = 2, totalVol = 1 + 3 = 4 -> CMF = 0.5
    [Fact]
    public void Matches_hand_computed_values_and_rolls_window()
    {
        ChaikinMoneyFlow cmf = new(period: 2);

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
    public void Matches_independent_reference_over_shared_bar_series(int period)
    {
        ChaikinMoneyFlow cmf = new(period);
        decimal?[] expected = Reference.Cmf(Series.Bars, period);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            cmf.Update(Make.Bar(Series.Bars[i]));
            if (expected[i] is null)
            {
                Assert.False(cmf.IsInitialized);
            }
            else
            {
                Assert.True(cmf.IsInitialized);
                Check.Close(expected[i]!.Value, cmf.Value);
            }
        }
    }

    [Fact]
    public void Zero_range_bar_adds_zero_signed_volume_but_keeps_total_volume()
    {
        ChaikinMoneyFlow cmf = new(period: 2);

        // Bar 1: close at high -> mfm = 1, signedVol = 2, vol = 2
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 12m, volume: 2m));
        // Bar 2: flat bar (H == L) -> signedVol = 0, vol = 6
        // Total signed = 2, total vol = 8 -> CMF = 0.25
        cmf.Update(Make.Bar(high: 10m, low: 10m, close: 10m, volume: 6m));

        Assert.True(cmf.IsInitialized);
        Assert.Equal(0.25m, cmf.Value);

        // Bar 3: another flat bar -> window has only flat bars, signed = 0, vol = 10 -> CMF = 0
        cmf.Update(Make.Bar(high: 10m, low: 10m, close: 10m, volume: 4m));
        Assert.Equal(0m, cmf.Value);
    }

    [Fact]
    public void Zero_volume_window_reports_zero_and_stays_initialized()
    {
        ChaikinMoneyFlow cmf = new(period: 2);

        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 12m, volume: 0m));
        Assert.False(cmf.IsInitialized);

        cmf.Update(Make.Bar(high: 15m, low: 9m, close: 9m, volume: 0m));
        Assert.True(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        // Subsequent positive volume recovers immediately without carrying stale zero state.
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 12m, volume: 5m));
        Assert.True(cmf.IsInitialized);
        Assert.Equal(1m, cmf.Value);
    }

    [Fact]
    public void Bounds_are_exact_at_high_low_and_midpoint_closes()
    {
        ChaikinMoneyFlow cmf = new(period: 3);

        for (int i = 0; i < 3; i++)
        {
            cmf.Update(Make.Bar(high: 20m, low: 10m, close: 20m, volume: 4m));
        }

        Assert.Equal(1m, cmf.Value);

        for (int i = 0; i < 3; i++)
        {
            cmf.Update(Make.Bar(high: 20m, low: 10m, close: 10m, volume: 4m));
        }

        Assert.Equal(-1m, cmf.Value);

        for (int i = 0; i < 3; i++)
        {
            cmf.Update(Make.Bar(high: 20m, low: 10m, close: 15m, volume: 4m));
        }

        Assert.Equal(0m, cmf.Value);
    }

    [Fact]
    public void Repeating_multiplier_fraction_is_exact_when_volume_cancels_denominator()
    {
        // (H=13, L=10, C=12, V=3) -> numerator = (12-10) - (13-12) = 1, range = 3, signedVol = (1 * 3) / 3 = 1
        // Total vol = 3 -> CMF = 1 / 3; with a second matching bar of vol 6: signed = 3, vol = 9 -> 1/3.
        // With (H=13, L=10, C=11, V=3) -> signedVol = -1; window signed = 0, vol = 6 -> exact 0.
        ChaikinMoneyFlow cmf = new(period: 2);
        cmf.Update(Make.Bar(high: 13m, low: 10m, close: 12m, volume: 3m));
        cmf.Update(Make.Bar(high: 13m, low: 10m, close: 11m, volume: 3m));

        Assert.Equal(0m, cmf.Value);
    }

    [Fact]
    public void Large_prices_and_volumes_stay_accurate_without_overflow_or_eviction_drift()
    {
        ChaikinMoneyFlow cmf = new(period: 2);

        // Large prices where 2 * close would overflow if computed naively, plus huge volumes.
        cmf.Update(Make.Bar(high: 4e28m, low: 2e28m, close: 4e28m, volume: 1e20m));
        cmf.Update(Make.Bar(high: 4e28m, low: 2e28m, close: 3e28m, volume: 1e20m));
        Assert.Equal(0.5m, cmf.Value);

        // Large volume evicted leaving small bars: window total must not retain rounding drift.
        ChaikinMoneyFlow drift = new(period: 2);
        drift.Update(Make.Bar(high: 12m, low: 8m, close: 12m, volume: 1e28m));
        drift.Update(Make.Bar(high: 12m, low: 8m, close: 8m, volume: 1m));
        drift.Update(Make.Bar(high: 12m, low: 8m, close: 12m, volume: 1m));
        Assert.Equal(0m, drift.Value);
    }

    [Fact]
    public void Refuses_inputs_without_bar_range_and_volume()
    {
        ChaikinMoneyFlow cmf = new(period: 2);

        Assert.Throws<NotSupportedException>(() => cmf.UpdateRaw(10m));
        Assert.Throws<NotSupportedException>(() => cmf.Update(Make.Quote(10m, 11m)));
        Assert.Throws<NotSupportedException>(() => cmf.Update(Make.Trade(10m)));
    }

    [Fact]
    public void Rejects_non_positive_period_and_invalid_factory_parameters()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChaikinMoneyFlow(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChaikinMoneyFlow(-5));

        BuiltinIndicatorFactory factory = new();
        Assert.Throws<ArgumentOutOfRangeException>(() => factory.Create("CMF", new Dictionary<string, string> { ["period"] = "0" }));
        Assert.Throws<ArgumentException>(() => factory.Create("CMF", new Dictionary<string, string> { ["period"] = "abc" }));
        Assert.IsType<ChaikinMoneyFlow>(factory.Create("cmf", new Dictionary<string, string>()));
    }
}
