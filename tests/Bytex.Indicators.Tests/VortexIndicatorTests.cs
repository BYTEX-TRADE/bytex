using System.Numerics;
using Bytex.Core.Indicators;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Botes & Siepman's Vortex Indicator (2010):
//   +VM = |high - previousLow|, -VM = |low - previousHigh|
//   VI+ = sum(+VM, N) / sum(TR, N), VI- = sum(-VM, N) / sum(TR, N), Value = VI+ - VI-
//   The first bar provides only the reference high/low/close, so N transitions require N + 1 bars.
public class VortexIndicatorTests
{
    private static readonly BigInteger DecimalScale = BigInteger.Pow(10, 28);

    [Fact]
    public void Two_transitions_match_hand_computed_ratios()
    {
        // (10,8,9) -> reference bar
        // (12,9,11) -> TR = max(3, |12-9|, |9-9|) = 3, +VM = |12-8| = 4, -VM = |9-10| = 1
        // (13,10,12) -> TR = max(3, |13-11|, |10-11|) = 3, +VM = |13-9| = 4, -VM = |10-12| = 2
        // Summed over 2 transitions: TR = 6, +VM = 8, -VM = 3 -> VI+ = 8/6, VI- = 3/6, Value = 5/6.
        VortexIndicator vortex = new(period: 2);

        vortex.Update(10m, 8m, 9m);
        Assert.True(vortex.HasInputs);
        Assert.False(vortex.IsInitialized);
        Assert.Equal(0m, vortex.ViPlus);
        Assert.Equal(0m, vortex.ViMinus);
        Assert.Equal(0m, vortex.Value);

        vortex.Update(12m, 9m, 11m);
        Assert.False(vortex.IsInitialized);
        Assert.Equal(0m, vortex.ViPlus);
        Assert.Equal(0m, vortex.ViMinus);
        Assert.Equal(0m, vortex.Value);

        vortex.Update(13m, 10m, 12m);
        Assert.True(vortex.IsInitialized);
        Check.Close(8m / 6m, vortex.ViPlus);
        Check.Close(3m / 6m, vortex.ViMinus);
        Check.Close(5m / 6m, vortex.Value);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(14)]
    [InlineData(21)]
    public void Matches_independent_reference_across_shared_series(int period)
    {
        (decimal?[] wantPlus, decimal?[] wantMinus) = Reference.Vortex(Series.Bars, period);
        VortexIndicator vortex = new(period);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            vortex.Update(Make.Bar(Series.Bars[i]));
            if (wantPlus[i] is { } expectedPlus)
            {
                decimal expectedMinus = wantMinus[i]!.Value;
                Assert.True(vortex.IsInitialized, $"expected initialized at index {i}");
                Check.Close(expectedPlus, vortex.ViPlus, because: $"VI+, period={period}, index={i}");
                Check.Close(expectedMinus, vortex.ViMinus, because: $"VI-, period={period}, index={i}");
                Check.Close(expectedPlus - expectedMinus, vortex.Value, because: $"Value, period={period}, index={i}");
            }
            else
            {
                Assert.False(vortex.IsInitialized, $"expected uninitialized at index {i}");
            }
        }
    }

    [Fact]
    public void Matches_exact_rational_arithmetic_across_extreme_magnitude_swings()
    {
        // Interleave huge (1e8) and tiny (1e-4) bars so a naive float/decimal running sum without exact retention
        // would lose low-order precision once the large spikes roll off the window.
        const int period = 5;
        List<(decimal H, decimal L, decimal C)> bars = [];
        for (int i = 0; i < 210; i++)
        {
            if (i % 13 == 4)
            {
                bars.Add((100_000_000.0005m, 100_000_000.0001m, 100_000_000.0003m));
            }
            else if (i % 13 == 5)
            {
                bars.Add((100_000_000.0009m, 99_999_999.9999m, 100_000_000.0002m));
            }
            else
            {
                decimal basePx = 1.0000m + (i % 7) * 0.0003m;
                decimal h = basePx + 0.0004m + (i % 3) * 0.0001m;
                decimal l = basePx - 0.0002m;
                decimal c = basePx + ((i % 2 == 0) ? 0.0001m : -0.0001m);
                bars.Add((h, l, c));
            }
        }

        VortexIndicator vortex = new(period);
        for (int i = 0; i < bars.Count; i++)
        {
            vortex.Update(bars[i].H, bars[i].L, bars[i].C);
            if (i < period)
            {
                Assert.False(vortex.IsInitialized);
                continue;
            }

            BigInteger sumTr = BigInteger.Zero;
            BigInteger sumPlus = BigInteger.Zero;
            BigInteger sumMinus = BigInteger.Zero;
            for (int j = i - period + 1; j <= i; j++)
            {
                BigInteger h = ToScaled(bars[j].H);
                BigInteger l = ToScaled(bars[j].L);
                BigInteger ph = ToScaled(bars[j - 1].H);
                BigInteger pl = ToScaled(bars[j - 1].L);
                BigInteger pc = ToScaled(bars[j - 1].C);

                BigInteger tr = BigInteger.Max(h - l, BigInteger.Max(BigInteger.Abs(h - pc), BigInteger.Abs(l - pc)));
                sumTr += tr;
                sumPlus += BigInteger.Abs(h - pl);
                sumMinus += BigInteger.Abs(l - ph);
            }

            decimal wantPlus = sumTr.IsZero ? 0m : DivideToDecimal(sumPlus, sumTr);
            decimal wantMinus = sumTr.IsZero ? 0m : DivideToDecimal(sumMinus, sumTr);

            Assert.True(vortex.IsInitialized);
            Check.Close(wantPlus, vortex.ViPlus, tolerance: 0.0000000000000000001m, because: $"exact VI+ at i={i}");
            Check.Close(wantMinus, vortex.ViMinus, tolerance: 0.0000000000000000001m, because: $"exact VI- at i={i}");
            Check.Close(wantPlus - wantMinus, vortex.Value, tolerance: 0.0000000000000000002m, because: $"exact Value at i={i}");
        }
    }

    [Fact]
    public void Period_one_handles_gap_up_gap_down_and_flat_bar()
    {
        // Gap up: bar0=(10,9,9.5), bar1=(15,14,14.5)
        //   TR = max(1, |15-9.5|, |14-9.5|) = 5.5, +VM = |15-9| = 6, -VM = |14-10| = 4
        VortexIndicator gapUp = new(period: 1);
        gapUp.Update(10m, 9m, 9.5m);
        Assert.False(gapUp.IsInitialized);
        gapUp.Update(15m, 14m, 14.5m);
        Assert.True(gapUp.IsInitialized);
        Check.Close(6m / 5.5m, gapUp.ViPlus);
        Check.Close(4m / 5.5m, gapUp.ViMinus);
        Check.Close(2m / 5.5m, gapUp.Value);

        // Gap down: bar0=(15,14,14.5), bar1=(10,9,9.5)
        //   TR = max(1, |10-14.5|, |9-14.5|) = 5.5, +VM = |10-14| = 4, -VM = |9-15| = 6
        VortexIndicator gapDown = new(period: 1);
        gapDown.Update(15m, 14m, 14.5m);
        gapDown.Update(10m, 9m, 9.5m);
        Assert.True(gapDown.IsInitialized);
        Check.Close(4m / 5.5m, gapDown.ViPlus);
        Check.Close(6m / 5.5m, gapDown.ViMinus);
        Check.Close(-2m / 5.5m, gapDown.Value);

        // Flat bar sitting at previous close: TR = 0 -> reports 0 for all outputs
        VortexIndicator flat = new(period: 1);
        flat.Update(10m, 10m, 10m);
        flat.Update(10m, 10m, 10m);
        Assert.True(flat.IsInitialized);
        Assert.Equal(0m, flat.ViPlus);
        Assert.Equal(0m, flat.ViMinus);
        Assert.Equal(0m, flat.Value);
    }

    [Fact]
    public void Zero_true_range_window_reports_zero_and_recovers_on_next_nonzero_bar()
    {
        VortexIndicator vortex = new(period: 2);

        vortex.Update(10m, 10m, 10m);
        vortex.Update(10m, 10m, 10m);
        vortex.Update(10m, 10m, 10m);

        Assert.True(vortex.IsInitialized);
        Assert.Equal(0m, vortex.ViPlus);
        Assert.Equal(0m, vortex.ViMinus);
        Assert.Equal(0m, vortex.Value);

        // Transition 3: (12, 9, 11) after (10, 10, 10) -> TR = 3, +VM = 2, -VM = 1
        // Window is now [flat(0,0,0), (3,2,1)] -> sumTR = 3, VI+ = 2/3, VI- = 1/3, Value = 1/3
        vortex.Update(12m, 9m, 11m);
        Assert.True(vortex.IsInitialized);
        Check.Close(2m / 3m, vortex.ViPlus);
        Check.Close(1m / 3m, vortex.ViMinus);
        Check.Close(1m / 3m, vortex.Value);

        // Transition 4: (13, 10, 12) after (12, 9, 11) -> TR = 3, +VM = 4, -VM = 2
        // Window is now [(3,2,1), (3,4,2)] -> sumTR = 6, VI+ = 6/6 = 1, VI- = 3/6 = 0.5, Value = 0.5
        vortex.Update(13m, 10m, 12m);
        Check.Close(1m, vortex.ViPlus);
        Check.Close(0.5m, vortex.ViMinus);
        Check.Close(0.5m, vortex.Value);
    }

    [Fact]
    public void Respects_scale_shift_and_reflection_invariants()
    {
        const int period = 7;
        const decimal scaleUp = 100m;
        const decimal scaleDown = 0.01m;
        const decimal shift = 5000m;
        const decimal mirror = 1000m;

        VortexIndicator baseline = new(period);
        VortexIndicator scaledUp = new(period);
        VortexIndicator scaledDown = new(period);
        VortexIndicator shifted = new(period);
        VortexIndicator reflected = new(period);

        foreach (Ohlcv bar in Series.Bars)
        {
            baseline.Update(bar.High, bar.Low, bar.Close);
            scaledUp.Update(bar.High * scaleUp, bar.Low * scaleUp, bar.Close * scaleUp);
            scaledDown.Update(bar.High * scaleDown, bar.Low * scaleDown, bar.Close * scaleDown);
            shifted.Update(bar.High + shift, bar.Low + shift, bar.Close + shift);
            reflected.Update(mirror - bar.Low, mirror - bar.High, mirror - bar.Close);

            Assert.Equal(baseline.IsInitialized, scaledUp.IsInitialized);
            Assert.Equal(baseline.IsInitialized, scaledDown.IsInitialized);
            Assert.Equal(baseline.IsInitialized, shifted.IsInitialized);
            Assert.Equal(baseline.IsInitialized, reflected.IsInitialized);

            if (!baseline.IsInitialized)
            {
                continue;
            }

            Assert.True(baseline.ViPlus >= 0m);
            Assert.True(baseline.ViMinus >= 0m);

            Check.Close(baseline.ViPlus, scaledUp.ViPlus);
            Check.Close(baseline.ViMinus, scaledUp.ViMinus);
            Check.Close(baseline.Value, scaledUp.Value);

            Check.Close(baseline.ViPlus, scaledDown.ViPlus);
            Check.Close(baseline.ViMinus, scaledDown.ViMinus);
            Check.Close(baseline.Value, scaledDown.Value);

            Check.Close(baseline.ViPlus, shifted.ViPlus);
            Check.Close(baseline.ViMinus, shifted.ViMinus);
            Check.Close(baseline.Value, shifted.Value);

            // Mirroring vertically swaps +VM <-> -VM while preserving TR.
            Check.Close(baseline.ViPlus, reflected.ViMinus);
            Check.Close(baseline.ViMinus, reflected.ViPlus);
            Check.Close(-baseline.Value, reflected.Value);
        }
    }

    [Fact]
    public void Steady_uptrend_and_downtrend_separate_the_two_lines()
    {
        VortexIndicator up = new(period: 3);
        VortexIndicator down = new(period: 3);

        for (int i = 0; i < 10; i++)
        {
            decimal pUp = 100m + i;
            up.Update(pUp + 1m, pUp - 1m, pUp);

            decimal pDown = 200m - i;
            down.Update(pDown + 1m, pDown - 1m, pDown);
        }

        Assert.True(up.IsInitialized);
        Assert.True(up.ViPlus > up.ViMinus);
        Assert.True(up.Value > 0m);
        Assert.True(down.IsInitialized);
        Assert.True(down.ViMinus > down.ViPlus);
        Assert.True(down.Value < 0m);
    }

    [Fact]
    public void Non_bar_inputs_are_refused_without_mutating_state()
    {
        VortexIndicator vortex = new(period: 3);

        Assert.Throws<NotSupportedException>(() => vortex.UpdateRaw(100m));
        Assert.Throws<NotSupportedException>(() => vortex.Update(Make.Quote(bid: 99m, ask: 101m)));
        Assert.Throws<NotSupportedException>(() => vortex.Update(Make.Trade(100m)));

        Assert.False(vortex.HasInputs);
        Assert.False(vortex.IsInitialized);
        Assert.Equal(0m, vortex.ViPlus);
        Assert.Equal(0m, vortex.ViMinus);
        Assert.Equal(0m, vortex.Value);
    }

    [Fact]
    public void Bar_overload_matches_ohlc_overload_bit_for_bit()
    {
        VortexIndicator fromBars = new(period: 5);
        VortexIndicator fromOhlc = new(period: 5);

        foreach (Ohlcv bar in Series.Bars)
        {
            fromBars.Update(Make.Bar(bar));
            fromOhlc.Update(bar.High, bar.Low, bar.Close);

            Assert.Equal(fromOhlc.HasInputs, fromBars.HasInputs);
            Assert.Equal(fromOhlc.IsInitialized, fromBars.IsInitialized);
            Assert.Equal(fromOhlc.ViPlus, fromBars.ViPlus);
            Assert.Equal(fromOhlc.ViMinus, fromBars.ViMinus);
            Assert.Equal(fromOhlc.Value, fromBars.Value);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-14)]
    public void Period_below_one_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new VortexIndicator(period));
    }

    [Fact]
    public void Reset_after_full_warmup_and_mid_warmup_clears_state_and_replays_identically()
    {
        VortexIndicator vortex = new(period: 2);
        vortex.Update(10m, 8m, 9m);
        Assert.True(vortex.HasInputs);
        Assert.False(vortex.IsInitialized);

        // Mid-warmup reset must discard the reference bar so the next bar is again bar 1.
        vortex.Reset();
        Assert.False(vortex.HasInputs);
        Assert.False(vortex.IsInitialized);

        vortex.Update(10m, 8m, 9m);
        vortex.Update(12m, 9m, 11m);
        Assert.False(vortex.IsInitialized);
        vortex.Update(13m, 10m, 12m);
        Assert.True(vortex.IsInitialized);
        decimal firstPlus = vortex.ViPlus;
        decimal firstMinus = vortex.ViMinus;
        decimal firstValue = vortex.Value;

        vortex.Reset();
        Assert.False(vortex.HasInputs);
        Assert.False(vortex.IsInitialized);
        Assert.Equal(0m, vortex.ViPlus);
        Assert.Equal(0m, vortex.ViMinus);
        Assert.Equal(0m, vortex.Value);

        vortex.Update(10m, 8m, 9m);
        vortex.Update(12m, 9m, 11m);
        Assert.False(vortex.IsInitialized);
        vortex.Update(13m, 10m, 12m);
        Assert.True(vortex.IsInitialized);
        Assert.Equal(firstPlus, vortex.ViPlus);
        Assert.Equal(firstMinus, vortex.ViMinus);
        Assert.Equal(firstValue, vortex.Value);
    }

    [Fact]
    public void Factory_builds_default_custom_case_insensitive_and_rejects_invalid_period()
    {
        BuiltinIndicatorFactory factory = new();

        IIndicator def = factory.Create("VORTEX", new Dictionary<string, string>());
        Assert.IsType<VortexIndicator>(def);
        Assert.Equal("VORTEX(14)", def.Name);

        IIndicator custom = factory.Create("vortex", new Dictionary<string, string> { ["period"] = "2" });
        Assert.Equal("VORTEX(2)", custom.Name);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            factory.Create("VORTEX", new Dictionary<string, string> { ["period"] = "0" }));
    }

    private static BigInteger ToScaled(decimal value)
    {
        decimal whole = decimal.Truncate(value);
        return (BigInteger)whole * DecimalScale + (BigInteger)((value - whole) * 1e28m);
    }

    private static decimal DivideToDecimal(BigInteger numerator, BigInteger denominator)
    {
        BigInteger scaled = BigInteger.Abs(numerator) * DecimalScale;
        BigInteger quotient = BigInteger.DivRem(scaled, denominator, out BigInteger remainder);
        if (2 * remainder >= denominator)
        {
            quotient++;
        }

        // Convert rounded fixed-point value back to decimal at 28 fractional digits.
        BigInteger whole = BigInteger.DivRem(quotient, DecimalScale, out BigInteger frac);
        decimal result = (decimal)whole + (decimal)frac / 1e28m;
        return numerator.Sign < 0 ? -result : result;
    }
}
