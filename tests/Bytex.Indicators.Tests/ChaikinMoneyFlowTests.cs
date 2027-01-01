using System.Globalization;
using Bytex.Core.Indicators;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Independently derived exact values, BigInteger rational reference checks, edge-case invariants,
// extreme-magnitude arithmetic checks, and hostile-culture verification for ChaikinMoneyFlow.
public class ChaikinMoneyFlowTests
{
    // Hand-worked example from the specification:
    // Period 2, bars (H, L, C, V) = (12, 8, 11, 3), (12, 8, 8, 1).
    // Bar 1: MFM = (2*11 - 12 - 8) / (12 - 8) = 2 / 4 = +0.5; signed volume = +1.5.
    // Bar 2: MFM = (2*8  - 12 - 8) / (12 - 8) = -4 / 4 = -1.0; signed volume = -1.0.
    // Sum signed volume = 0.5, total volume = 4 -> CMF = 0.5 / 4 = 0.125.
    [Fact]
    public void Chaikin_money_flow_matches_the_hand_derived_worked_example()
    {
        ChaikinMoneyFlow cmf = new(period: 2);

        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 11m, volume: 3m));
        Assert.True(cmf.HasInputs);
        Assert.False(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 8m, volume: 1m));
        Assert.True(cmf.IsInitialized);
        Assert.Equal(0.125m, cmf.Value);
        Assert.Equal("0.125", cmf.Value.ToString(CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(14)]
    [InlineData(20)]
    [InlineData(40)]
    public void Rolling_values_match_exact_rational_arithmetic_across_the_shared_series(int period)
    {
        decimal?[] expected = Reference.CmfExactRational(Series.Bars, period);
        ChaikinMoneyFlow cmf = new(period);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            cmf.Update(Make.Bar(Series.Bars[i]));
            if (expected[i] is null)
            {
                Assert.False(cmf.IsInitialized, $"period {period}, bar {i}");
                Assert.Equal(0m, cmf.Value);
            }
            else
            {
                Assert.True(cmf.IsInitialized, $"period {period}, bar {i}");
                Assert.InRange(cmf.Value, -1m, 1m);
                Check.Close(expected[i]!.Value, cmf.Value, 0.000000000000000000000000001m, $"period {period}, bar {i}");
            }
        }
    }

    [Fact]
    public void Repeating_thirds_cancel_without_residual_rounding_drift()
    {
        // Three bars each with MFM = +1/3 and volume 1 -> exact sum +1.
        // Fourth bar with MFM = -1 and volume 1 -> exact sum 0, CMF = 0.
        ChaikinMoneyFlow cmf = new(period: 4);

        cmf.Update(12m, 9m, 11m, 1m);
        cmf.Update(12m, 9m, 11m, 1m);
        cmf.Update(12m, 9m, 11m, 1m);
        cmf.Update(12m, 9m, 9m, 1m);

        Assert.True(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        // One bar with MFM = -1/3 and volume 3 -> exact signed volume = -1, CMF = -1/3 over a single bar.
        ChaikinMoneyFlow single = new(period: 1);
        single.Update(12m, 9m, 10m, 3m);
        Assert.Equal(-1m / 3m, single.Value);
    }

    [Fact]
    public void A_zero_range_bar_contributes_zero_signed_volume_but_keeps_its_volume_in_the_window()
    {
        // Bar 1: MFM = +0.5, volume = 3 -> signed = +1.5.
        // Bar 2: High == Low (zero range), volume = 5 -> signed = 0, denominator = 3 + 5 = 8.
        // CMF = 1.5 / 8 = 0.1875.
        ChaikinMoneyFlow cmf = new(period: 2);

        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 11m, volume: 3m));
        cmf.Update(Make.Bar(high: 10m, low: 10m, close: 10m, volume: 5m));

        Assert.True(cmf.IsInitialized);
        Assert.Equal(0.1875m, cmf.Value);

        // Next bar is also zero-range -> window contains only zero-range bars -> CMF = 0.
        cmf.Update(Make.Bar(high: 10m, low: 10m, close: 10m, volume: 7m));
        Assert.True(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);
    }

    [Fact]
    public void A_zero_volume_window_reports_zero_and_recovers_when_volume_returns()
    {
        ChaikinMoneyFlow cmf = new(period: 2);

        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 12m, volume: 0m));
        Assert.False(cmf.IsInitialized);

        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 8m, volume: 0m));
        Assert.True(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        // Volume returns on a bullish bar: window has (0 vol) and (vol 4 at high) -> CMF = +1.
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 12m, volume: 4m));
        Assert.True(cmf.IsInitialized);
        Assert.Equal(1m, cmf.Value);

        // Two zero-volume bars evict the volume -> returns cleanly to 0 while remaining initialized.
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 12m, volume: 0m));
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 12m, volume: 0m));
        Assert.True(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);
    }

    [Fact]
    public void Extreme_closes_hit_the_exact_bounds_and_midpoint_is_zero()
    {
        ChaikinMoneyFlow cmf = new(period: 2);

        cmf.Update(100m, 90m, 100m, 5m);
        cmf.Update(110m, 100m, 110m, 15m);
        Assert.Equal(1m, cmf.Value);

        cmf.Update(110m, 100m, 100m, 15m);
        Assert.Equal(0m, cmf.Value);

        cmf.Update(100m, 90m, 90m, 25m);
        Assert.Equal(-1m, cmf.Value);

        cmf.Update(100m, 90m, 95m, 10m);
        cmf.Update(100m, 90m, 95m, 10m);
        Assert.Equal(0m, cmf.Value);
    }

    [Fact]
    public void Eviction_after_a_huge_volume_spike_leaves_no_residual_drift()
    {
        ChaikinMoneyFlow cmf = new(period: 2);

        cmf.Update(12m, 8m, 12m, 1e28m);
        cmf.Update(12m, 8m, 11m, 0.003m);
        cmf.Update(12m, 8m, 8m, 0.001m);

        Assert.Equal(0.125m, cmf.Value);
    }

    [Fact]
    public void Extreme_prices_and_volumes_near_decimal_limits_stay_exact_without_overflow()
    {
        // Total volume 6e28 + 2e28 = 8e28 exceeds decimal.MaxValue (~7.92e28),
        // yet the ratio (6e28 - 2e28) / (6e28 + 2e28) = 0.5 is exact.
        ChaikinMoneyFlow cmf = new(period: 2);
        cmf.Update(5e28m, 4e28m, 5e28m, 6e28m);
        cmf.Update(5e28m, 4e28m, 4e28m, 2e28m);

        Assert.True(cmf.IsInitialized);
        Assert.Equal(0.5m, cmf.Value);

        // Sub-unit volumes down to the smallest representable positive decimal.
        ChaikinMoneyFlow tiny = new(period: 2);
        tiny.Update(12m, 8m, 11m, 3e-28m);
        tiny.Update(12m, 8m, 8m, 1e-28m);
        Assert.Equal(0.125m, tiny.Value);
    }

    [Fact]
    public void Price_translation_and_volume_scaling_leave_cmf_invariant()
    {
        ChaikinMoneyFlow baseline = new(period: 10);
        ChaikinMoneyFlow shifted = new(period: 10);
        ChaikinMoneyFlow scaledVolume = new(period: 10);

        foreach (Ohlcv bar in Series.Bars)
        {
            baseline.Update(bar.High, bar.Low, bar.Close, bar.Volume);
            shifted.Update(bar.High + 1_000_000m, bar.Low + 1_000_000m, bar.Close + 1_000_000m, bar.Volume);
            scaledVolume.Update(bar.High, bar.Low, bar.Close, bar.Volume * 1_000m);

            Assert.Equal(baseline.Value, shifted.Value);
            Assert.Equal(baseline.Value, scaledVolume.Value);
        }
    }

    [Fact]
    public void Invalid_bar_inputs_are_rejected_without_corrupting_state()
    {
        ChaikinMoneyFlow cmf = new(period: 2);
        cmf.Update(12m, 8m, 11m, 3m);

        Assert.Throws<ArgumentOutOfRangeException>(() => cmf.Update(12m, 8m, 10m, -1m));
        Assert.Throws<ArgumentOutOfRangeException>(() => cmf.Update(7m, 8m, 7.5m, 2m));

        Assert.False(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        cmf.Update(12m, 8m, 8m, 1m);
        Assert.True(cmf.IsInitialized);
        Assert.Equal(0.125m, cmf.Value);
    }

    [Fact]
    public void Non_bar_inputs_are_refused()
    {
        ChaikinMoneyFlow cmf = new(period: 5);

        Assert.Throws<NotSupportedException>(() => cmf.UpdateRaw(100m));
        Assert.Throws<NotSupportedException>(() => cmf.Update(Make.Quote(99m, 101m)));
        Assert.Throws<NotSupportedException>(() => cmf.Update(Make.Trade(100m)));
        Assert.False(cmf.HasInputs);
        Assert.False(cmf.IsInitialized);
    }

    [Fact]
    public void Large_period_runs_in_constant_time_per_bar()
    {
        const int period = 20_000;
        ChaikinMoneyFlow cmf = new(period);

        for (int i = 0; i < period; i++)
        {
            // Alternating +0.5 and -0.5 with equal volume cancels to 0.
            decimal close = (i % 2 == 0) ? 11m : 9m;
            cmf.Update(12m, 8m, close, 2m);
        }

        Assert.True(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        // Evict one +0.5 bar (signed +1) and add a +1.0 bar (signed +2) -> net signed +1 over volume 40_000.
        cmf.Update(12m, 8m, 12m, 2m);
        Assert.Equal(1m / 40_000m, cmf.Value);
    }

    [Fact]
    public void Construction_factory_and_values_are_invariant_under_comma_decimal_culture()
    {
        CultureInfo previousCulture = CultureInfo.CurrentCulture;
        CultureInfo previousUiCulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo comma = (CultureInfo)CultureInfo.InvariantCulture.Clone();
            comma.NumberFormat.NumberDecimalSeparator = ",";
            comma.NumberFormat.NumberGroupSeparator = ".";
            comma.NumberFormat.NegativeSign = "~";
            CultureInfo.CurrentCulture = comma;
            CultureInfo.CurrentUICulture = comma;

            Assert.Equal("~0,5", (-0.5m).ToString(CultureInfo.CurrentCulture));

            BuiltinIndicatorFactory factory = new();
            IIndicator created = factory.Create("cmf", new Dictionary<string, string> { ["period"] = "2" });
            ChaikinMoneyFlow cmf = Assert.IsType<ChaikinMoneyFlow>(created);
            Assert.Equal("CMF(2)", cmf.Name);

            cmf.Update(Make.Bar(12m, 8m, 11m, 3m));
            cmf.Update(Make.Bar(12m, 8m, 8m, 1m));
            Assert.Equal(0.125m, cmf.Value);
            Assert.Equal("0.125", cmf.Value.ToString(CultureInfo.InvariantCulture));
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
            CultureInfo.CurrentUICulture = previousUiCulture;
        }
    }
}
