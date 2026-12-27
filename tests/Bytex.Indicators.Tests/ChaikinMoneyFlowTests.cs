using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Chaikin Money Flow (Marc Chaikin):
//   MFM = ((Close - Low) - (High - Close)) / (High - Low), or 0 when High <= Low
//   MFV = MFM * Volume
//   CMF = Sum(MFV, period) / Sum(Volume, period), or 0 when Sum(Volume) == 0
public class ChaikinMoneyFlowTests
{
    private static decimal ReferenceCmf(ReadOnlySpan<Ohlcv> window)
    {
        decimal flowSum = 0m;
        decimal volumeSum = 0m;
        foreach (Ohlcv bar in window)
        {
            decimal range = bar.High - bar.Low;
            decimal mfm = range <= 0m
                ? 0m
                : Math.Clamp(((bar.Close - bar.Low) - (bar.High - bar.Close)) / range, -1m, 1m);
            flowSum += mfm * bar.Volume;
            volumeSum += bar.Volume;
        }

        return volumeSum == 0m ? 0m : flowSum / volumeSum;
    }

    [Fact]
    public void Constructor_exposes_period_and_name_and_rejects_non_positive_periods()
    {
        ChaikinMoneyFlow defaults = new();
        Assert.Equal(ChaikinMoneyFlow.DefaultPeriod, defaults.Period);
        Assert.Equal("CMF(20)", defaults.Name);

        ChaikinMoneyFlow custom = new(7);
        Assert.Equal(7, custom.Period);
        Assert.Equal("CMF(7)", custom.Name);

        Assert.Throws<ArgumentOutOfRangeException>(() => new ChaikinMoneyFlow(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChaikinMoneyFlow(-5));

        BuiltinIndicatorFactory factory = new();
        Assert.Throws<ArgumentOutOfRangeException>(() => factory.Create("CMF", new Dictionary<string, string> { ["period"] = "0" }));
    }

    [Fact]
    public void Matches_independent_from_scratch_reference_across_a_rolling_ohlcv_series()
    {
        const int period = 5;
        ChaikinMoneyFlow cmf = new(period);
        Ohlcv[] bars = Series.Bars;

        for (int i = 0; i < bars.Length; i++)
        {
            cmf.Update(Make.Bar(bars[i]));
            Assert.True(cmf.HasInputs);

            if (i < period - 1)
            {
                Assert.False(cmf.IsInitialized);
                Assert.Equal(0m, cmf.Value);
            }
            else
            {
                Assert.True(cmf.IsInitialized);
                decimal expected = ReferenceCmf(bars.AsSpan(i - period + 1, period));
                Check.Close(expected, cmf.Value, 0.000000000001m, $"bar {i}");
                Assert.InRange(cmf.Value, -1m, 1m);
            }
        }
    }

    [Fact]
    public void Hand_derived_five_bar_sequence_matches_independent_arithmetic()
    {
        // Independently worked 5-bar sequence (period 4):
        // Bar 1: H=24.00, L=20.00, C=23.00, V=1000 => MFM=(3-1)/4=+0.50, MFV=+500
        // Bar 2: H=25.00, L=21.00, C=22.00, V=1500 => MFM=(1-3)/4=-0.50, MFV=-750
        // Bar 3: H=26.00, L=22.00, C=26.00, V=2000 => MFM=(4-0)/4=+1.00, MFV=+2000
        // Bar 4: H=25.00, L=23.00, C=24.00, V=500  => MFM=(1-1)/2= 0.00, MFV= 0
        //   Window [1..4]: flow = +1750, vol = 5000 => CMF = 1750 / 5000 = +0.35
        // Bar 5: H=24.00, L=20.00, C=20.00, V=1000 => MFM=(0-4)/4=-1.00, MFV=-1000
        //   Window [2..5]: flow = -750 + 2000 + 0 - 1000 = +250, vol = 5000 => CMF = 250 / 5000 = +0.05
        ChaikinMoneyFlow cmf = new(4);

        cmf.Update(Make.Bar(24m, 20m, 23m, volume: 1000m));
        cmf.Update(Make.Bar(25m, 21m, 22m, volume: 1500m));
        cmf.Update(Make.Bar(26m, 22m, 26m, volume: 2000m));
        Assert.False(cmf.IsInitialized);

        cmf.Update(Make.Bar(25m, 23m, 24m, volume: 500m));
        Assert.True(cmf.IsInitialized);
        Assert.Equal(0.35m, cmf.Value);

        cmf.Update(Make.Bar(24m, 20m, 20m, volume: 1000m));
        Assert.Equal(0.05m, cmf.Value);
    }

    [Fact]
    public void Two_bar_signed_volume_example_produces_exact_one_eighth()
    {
        // Period 2 with (high, low, close, volume) = (12, 8, 11, 3) and (12, 8, 8, 1):
        // Bar 1: MFM = (3 - 1) / 4 = +0.5, signed volume = +1.5
        // Bar 2: MFM = (0 - 4) / 4 = -1.0, signed volume = -1.0
        // Sum(MFV) = 0.5, Sum(Volume) = 4 => CMF = 0.5 / 4 = 0.125 exact.
        ChaikinMoneyFlow cmf = new(2);
        cmf.Update(Make.Bar(12m, 8m, 11m, volume: 3m));
        Assert.False(cmf.IsInitialized);

        cmf.Update(Make.Bar(12m, 8m, 8m, volume: 1m));
        Assert.True(cmf.IsInitialized);
        Assert.Equal(0.125m, cmf.Value);
    }

    [Fact]
    public void Extremes_at_high_low_and_midpoint_yield_exact_bounds()
    {
        ChaikinMoneyFlow highClose = new(3);
        ChaikinMoneyFlow lowClose = new(3);
        ChaikinMoneyFlow midClose = new(3);

        for (int i = 0; i < 3; i++)
        {
            highClose.Update(Make.Bar(20m, 10m, 20m, volume: 50m + i * 10m));
            lowClose.Update(Make.Bar(20m, 10m, 10m, volume: 50m + i * 10m));
            midClose.Update(Make.Bar(20m, 10m, 15m, volume: 50m + i * 10m));
        }

        Assert.Equal(1m, highClose.Value);
        Assert.Equal(-1m, lowClose.Value);
        Assert.Equal(0m, midClose.Value);
    }

    [Fact]
    public void Flat_bar_contributes_zero_flow_but_its_volume_still_dilutes_the_window()
    {
        // Bar 1: H=12, L=10, C=12 => MFM = +1, V=100 => MFV = +100
        // Bar 2: H=12, L=12, C=12 => flat (range 0) => MFV = 0, V=300
        // CMF = 100 / (100 + 300) = 0.25
        ChaikinMoneyFlow cmf = new(2);
        cmf.Update(Make.Bar(12m, 10m, 12m, volume: 100m));
        cmf.Update(Make.Bar(12m, 12m, 12m, volume: 300m));

        Assert.True(cmf.IsInitialized);
        Assert.Equal(0.25m, cmf.Value);
    }

    [Fact]
    public void Malformed_bars_with_inverted_range_or_close_outside_range_stay_bounded()
    {
        ChaikinMoneyFlow cmf = new(1);

        // Close above High -> clamped to +1
        cmf.Update(Make.Bar(high: 12m, low: 10m, close: 15m, volume: 100m));
        Assert.Equal(1m, cmf.Value);

        // Close below Low -> clamped to -1
        cmf.Update(Make.Bar(high: 12m, low: 10m, close: 8m, volume: 100m));
        Assert.Equal(-1m, cmf.Value);

        // Inverted range (High < Low) -> treated as zero flow rather than flipping sign
        cmf.Update(Make.Bar(high: 10m, low: 12m, close: 11m, volume: 100m));
        Assert.Equal(0m, cmf.Value);
    }

    [Fact]
    public void Zero_volume_window_reports_neutral_zero_and_recovers_when_volume_returns()
    {
        ChaikinMoneyFlow cmf = new(2);
        cmf.Update(Make.Bar(12m, 10m, 12m, volume: 0m));
        cmf.Update(Make.Bar(14m, 10m, 10m, volume: 0m));

        Assert.True(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        // Next bar has positive volume closing at its high => flow = +50, vol = 50 => CMF = +1
        cmf.Update(Make.Bar(15m, 11m, 15m, volume: 50m));
        Assert.Equal(1m, cmf.Value);
    }

    [Fact]
    public void Expired_high_volume_inexact_bar_leaves_exact_remaining_window_ratio()
    {
        // Bar 1 has a repeating-decimal flow (1e14 / 3) so a naive running-sum subtraction
        // could lose low digits of smaller bars added alongside it.
        // After Bar 1 expires, the active window holds only Bar 2 (+1 * 2) and Bar 3 (0 * 2) => exact 0.5.
        ChaikinMoneyFlow cmf = new(2);
        cmf.Update(Make.Bar(13m, 10m, 12m, volume: 100_000_000_000_000m)); // MFM = +1/3
        cmf.Update(Make.Bar(20m, 10m, 20m, volume: 2m));                   // MFM = +1, MFV = +2
        cmf.Update(Make.Bar(20m, 10m, 15m, volume: 2m));                   // MFM = 0,  MFV = 0; Bar 1 evicted

        Assert.Equal(0.5m, cmf.Value);
    }

    [Fact]
    public void Exact_ratio_avoids_intermediate_rounding_when_volume_cancels_range()
    {
        // Bar 1: range = 3, numerator = 1, volume = 300 => numerator * volume / range = 100m exact
        //        (whereas (1m / 3m) * 300m rounds to 99.99999999999999999999999999m).
        // Bar 2: neutral midpoint with volume = 100 => flowSum = 100m, volumeSum = 400m => exact 0.25m.
        ChaikinMoneyFlow cmf = new(2);
        cmf.Update(Make.Bar(13m, 10m, 12m, volume: 300m));
        cmf.Update(Make.Bar(20m, 10m, 15m, volume: 100m));

        Assert.Equal(0.25m, cmf.Value);
    }

    [Fact]
    public void Large_price_and_volume_products_use_overflow_fallback_and_volume_overflow_is_atomic()
    {
        // numerator = 1e18, volume = 1e12 => numerator * volume = 1e30 > decimal.MaxValue,
        // exercising the (numerator / range) * volume fallback without overflowing.
        ChaikinMoneyFlow cmf = new(2);
        cmf.Update(Make.Bar(1e18m, 0m, 1e18m, volume: 1e12m));
        cmf.Update(Make.Bar(1e18m, 0m, 0m, volume: 1e12m));

        Assert.True(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        // Atomicity on rolling volume overflow: previous state stays intact.
        ChaikinMoneyFlow atomic = new(2);
        atomic.Update(Make.Bar(12m, 10m, 12m, volume: 5e28m));
        Assert.False(atomic.IsInitialized);
        Assert.Throws<OverflowException>(() => atomic.Update(Make.Bar(12m, 10m, 10m, volume: 5e28m)));
        Assert.False(atomic.IsInitialized);
        Assert.Equal(0m, atomic.Value);

        // Subsequent representable bar completes the 2-bar window with the original first bar intact.
        atomic.Update(Make.Bar(12m, 10m, 10m, volume: 1e28m));
        Assert.True(atomic.IsInitialized);
        Check.Close(4e28m / 6e28m, atomic.Value);
    }

    [Fact]
    public void Period_one_initializes_on_the_first_bar()
    {
        ChaikinMoneyFlow cmf = new(1);
        cmf.Update(Make.Bar(14m, 10m, 13m, volume: 25m)); // MFM = (3 - 1) / 4 = 0.5

        Assert.True(cmf.IsInitialized);
        Assert.Equal(0.5m, cmf.Value);
    }

    [Fact]
    public void Refuses_inputs_without_bar_range_and_volume_and_leaves_HasInputs_false()
    {
        ChaikinMoneyFlow cmf = new(2);

        Assert.Throws<NotSupportedException>(() => cmf.UpdateRaw(10m));
        Assert.Throws<NotSupportedException>(() => cmf.Update(Make.Quote(10m, 11m)));
        Assert.Throws<NotSupportedException>(() => cmf.Update(Make.Trade(10m, 5m)));
        Assert.False(cmf.HasInputs);
        Assert.False(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);
    }

    [Fact]
    public void Reset_restores_initial_state_and_replays_identically()
    {
        ChaikinMoneyFlow cmf = new(3);
        Ohlcv[] sample = Series.Bars[..10];

        decimal[] first = new decimal[sample.Length];
        for (int i = 0; i < sample.Length; i++)
        {
            cmf.Update(Make.Bar(sample[i]));
            first[i] = cmf.Value;
        }

        cmf.Reset();
        Assert.False(cmf.HasInputs);
        Assert.False(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        for (int i = 0; i < sample.Length; i++)
        {
            cmf.Update(Make.Bar(sample[i]));
            Assert.Equal(first[i], cmf.Value);
        }
    }
}
