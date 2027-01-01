using System.Globalization;
using System.Numerics;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Marc Chaikin's Money Flow over a rolling window of N OHLCV bars:
//   MFM_i = ((close_i - low_i) - (high_i - close_i)) / (high_i - low_i),   0 when high_i == low_i
//   CMF   = sum(volume_i * MFM_i) / sum(volume_i),                         0 when sum(volume_i) == 0
public sealed class ChaikinMoneyFlowTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // N = 2
        // Bar 0: H=12, L=8,  C=11, V=3  -> MFM = (3 - 1) / 4 = +0.5,   MFV = +1.5
        // Bar 1: H=12, L=8,  C=8,  V=1  -> MFM = (0 - 4) / 4 = -1.0,   MFV = -1.0  -> sum = +0.5 / 4 = +0.125
        // Bar 2: H=10, L=10, C=10, V=3  -> flat: MFM = 0,               MFV = 0     -> sum = -1.0 / 4 = -0.25
        // Bar 3: H=20, L=10, C=20, V=1  -> MFM = +1.0,                  MFV = +1.0  -> sum = +1.0 / 4 = +0.25
        ChaikinMoneyFlow cmf = new(2);

        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 11m, volume: 3m));
        Assert.True(cmf.HasInputs);
        Assert.False(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 8m, volume: 1m));
        Assert.True(cmf.IsInitialized);
        Assert.Equal(0.125m, cmf.Value);

        // Flat bar contributes zero signed flow while its volume still enters the denominator.
        cmf.Update(Make.Bar(high: 10m, low: 10m, close: 10m, volume: 3m));
        Assert.Equal(-0.25m, cmf.Value);

        cmf.Update(Make.Bar(high: 20m, low: 10m, close: 20m, volume: 1m));
        Assert.Equal(0.25m, cmf.Value);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(20)]
    public void Values_match_the_naive_reference_on_the_bar_series(int period)
    {
        decimal?[] expected = Reference.ChaikinMoneyFlow(Series.Bars, period);
        ChaikinMoneyFlow cmf = new(period);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            cmf.Update(Make.Bar(Series.Bars[i]));
            Assert.Equal(expected[i].HasValue, cmf.IsInitialized);
            if (expected[i] is { } want)
            {
                Check.Close(want, cmf.Value, tolerance: 1e-24m, because: $"period {period}, index {i}");
            }
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(20)]
    [InlineData(50)]
    public void Values_match_an_independent_exact_rational_oracle_over_1024_chaotic_bars(int period)
    {
        // Deterministic LCG bar generator exercising repeating prime ranges (3, 7, 13, 97), flat bars,
        // zero-volume bars, and wide volume ratios across 1,024 bars.
        Ohlcv[] bars = GenerateDeterministicBars(1024, seed: 0x5EED_C0DE_2026UL);
        ChaikinMoneyFlow cmf = new(period);

        decimal maxAbsDiff = 0m;
        for (int i = 0; i < bars.Length; i++)
        {
            cmf.Update(Make.Bar(bars[i]));
            if (i < period - 1)
            {
                Assert.False(cmf.IsInitialized);
                continue;
            }

            Assert.True(cmf.IsInitialized);
            decimal oracle = ExactRationalCmf(bars, i - period + 1, period);
            decimal diff = Math.Abs(oracle - cmf.Value);
            if (diff > maxAbsDiff)
            {
                maxAbsDiff = diff;
            }

            Assert.True(diff <= 1e-28m, $"period {period}, bar {i}: oracle={oracle}, actual={cmf.Value}, diff={diff}");
        }

        Assert.True(maxAbsDiff <= 1e-28m, $"maxAbsDiff={maxAbsDiff}");
    }

    [Fact]
    public void Algebraic_invariants_hold_for_bounds_price_affine_volume_scale_and_reflection()
    {
        Ohlcv[] bars = GenerateDeterministicBars(240, seed: 0xA1B2_C3D4_E5F6UL);
        const int period = 14;
        const decimal priceScale = 3.5m;
        const decimal priceShift = 12_345.67m;
        const decimal volumeScale = 250m;
        const decimal mirrorPivot = 100_000m;

        ChaikinMoneyFlow baseline = new(period);
        ChaikinMoneyFlow affine = new(period);
        ChaikinMoneyFlow volScaled = new(period);
        ChaikinMoneyFlow reflected = new(period);

        for (int i = 0; i < bars.Length; i++)
        {
            Ohlcv b = bars[i];
            baseline.Update(RawBar(b.High, b.Low, b.Close, b.Volume, precision: 6));
            affine.Update(RawBar(b.High * priceScale + priceShift, b.Low * priceScale + priceShift, b.Close * priceScale + priceShift, b.Volume, precision: 6));
            volScaled.Update(RawBar(b.High, b.Low, b.Close, b.Volume * volumeScale, precision: 6));
            reflected.Update(RawBar(mirrorPivot - b.Low, mirrorPivot - b.High, mirrorPivot - b.Close, b.Volume, precision: 6));

            if (!baseline.IsInitialized)
            {
                continue;
            }

            // 1. Bounds: [-1, 1] whenever low <= close <= high.
            Assert.InRange(baseline.Value, -1m, 1m);

            // 2. Price affine invariance: CMF(a*P + b, V) == CMF(P, V).
            Assert.True(Math.Abs(baseline.Value - affine.Value) <= 1e-28m, $"affine mismatch at bar {i}: {baseline.Value} vs {affine.Value}");

            // 3. Positive volume scale invariance: CMF(P, c*V) == CMF(P, V).
            Assert.True(Math.Abs(baseline.Value - volScaled.Value) <= 1e-28m, $"volume scale mismatch at bar {i}: {baseline.Value} vs {volScaled.Value}");

            // 4. Vertical reflection anti-symmetry: CMF(K - L, K - H, K - C, V) == -CMF(H, L, C, V).
            Assert.True(Math.Abs(baseline.Value + reflected.Value) <= 1e-28m, $"reflection mismatch at bar {i}: {baseline.Value} vs {reflected.Value}");
        }
    }

    [Fact]
    public void Zero_volume_window_initializes_to_zero_and_recovers_when_volume_returns()
    {
        ChaikinMoneyFlow cmf = new(3);
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 12m, volume: 0m));
        cmf.Update(Make.Bar(high: 14m, low: 10m, close: 10m, volume: 0m));
        Assert.False(cmf.IsInitialized);

        cmf.Update(Make.Bar(high: 15m, low: 9m, close: 15m, volume: 0m));
        Assert.True(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        // Next bar brings positive volume at close == high -> +1.
        cmf.Update(Make.Bar(high: 20m, low: 10m, close: 20m, volume: 5m));
        Assert.Equal(1m, cmf.Value);

        // Next three zero-volume bars evict the positive-volume bar -> back to 0.
        cmf.Update(Make.Bar(high: 20m, low: 10m, close: 10m, volume: 0m));
        cmf.Update(Make.Bar(high: 20m, low: 10m, close: 10m, volume: 0m));
        Assert.Equal(1m, cmf.Value);

        cmf.Update(Make.Bar(high: 20m, low: 10m, close: 10m, volume: 0m));
        Assert.Equal(0m, cmf.Value);
    }

    [Fact]
    public void Inverted_high_below_low_is_rejected_atomically_without_mutating_state()
    {
        ChaikinMoneyFlow beforeWarmup = new(2);
        Assert.Throws<ArgumentOutOfRangeException>(() => beforeWarmup.Update(Make.Bar(high: 9m, low: 11m, close: 10m, volume: 5m)));
        Assert.False(beforeWarmup.HasInputs);
        Assert.False(beforeWarmup.IsInitialized);
        Assert.Equal(0m, beforeWarmup.Value);

        // Feed two valid bars so the indicator is initialized at 0.125.
        ChaikinMoneyFlow cmf = new(2);
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 11m, volume: 3m));
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 8m, volume: 1m));
        Assert.Equal(0.125m, cmf.Value);

        // Feed an inverted bar: must throw AND leave the rolling buffer untouched.
        Assert.Throws<ArgumentOutOfRangeException>(() => cmf.Update(Make.Bar(high: 7m, low: 12m, close: 9m, volume: 99m)));
        Assert.True(cmf.IsInitialized);
        Assert.Equal(0.125m, cmf.Value);

        // Continuing with a valid flat bar proves the ring head did not advance on the rejected bar.
        cmf.Update(Make.Bar(high: 10m, low: 10m, close: 10m, volume: 3m));
        Assert.Equal(-0.25m, cmf.Value);
    }

    [Fact]
    public void Extreme_volumes_do_not_overflow_and_evict_with_zero_cancellation_residual()
    {
        // 20 bars with volume 5e28m -> sumVolume = 1e30m (> decimal.MaxValue ~7.92e28m).
        ChaikinMoneyFlow large = new(20);
        for (int i = 0; i < 20; i++)
        {
            large.Update(RawBar(high: 7e28m, low: 0m, close: i < 15 ? 7e28m : 0m, volume: 5e28m, precision: 0));
        }

        // 15 bars at +1 and 5 bars at -1 with equal volume -> (15 - 5) / 20 = 0.5 exact.
        Assert.True(large.IsInitialized);
        Assert.Equal(0.5m, large.Value);

        // Eviction cancellation test: a 1e28m spike followed by tiny 1m bars leaves exact small-bar CMF.
        ChaikinMoneyFlow evict = new(3);
        evict.Update(RawBar(high: 100m, low: 90m, close: 100m, volume: 1e28m, precision: 0));
        evict.Update(RawBar(high: 100m, low: 90m, close: 90m, volume: 1m, precision: 0));
        evict.Update(RawBar(high: 100m, low: 90m, close: 90m, volume: 1m, precision: 0));
        evict.Update(RawBar(high: 100m, low: 90m, close: 90m, volume: 1m, precision: 0));
        Assert.Equal(-1m, evict.Value);

        // Tiny volumes at Quantity.MaxPrecision (1e-18m) preserve full 28-digit ratio accuracy.
        ChaikinMoneyFlow tiny = new(2);
        tiny.Update(RawBar(high: 12m, low: 9m, close: 11m, volume: 1e-18m, precision: 18)); // MFM = +1/3
        tiny.Update(RawBar(high: 12m, low: 9m, close: 11m, volume: 2e-18m, precision: 18)); // MFM = +1/3
        Assert.Equal(1m / 3m, tiny.Value);
    }

    [Fact]
    public void Ten_thousand_evictions_accumulate_zero_running_sum_drift()
    {
        const int period = 20;
        const int totalBars = 10_000;
        ChaikinMoneyFlow cmf = new(period);
        Ohlcv[] tail = new Ohlcv[period];

        ulong state = 0x1234_5678_9ABC_DEF0UL;
        for (int i = 0; i < totalBars; i++)
        {
            Ohlcv b = NextBar(ref state);
            cmf.Update(Make.Bar(b));
            if (i >= totalBars - period)
            {
                tail[i - (totalBars - period)] = b;
            }
        }

        decimal exactTail = ExactRationalCmf(tail, 0, period);
        Assert.True(Math.Abs(exactTail - cmf.Value) <= 1e-28m, $"10k drift: exact={exactTail}, actual={cmf.Value}");
    }

    [Fact]
    public void Single_price_quote_and_trade_inputs_are_refused_without_mutating_state()
    {
        ChaikinMoneyFlow cmf = new(2);
        Assert.Throws<NotSupportedException>(() => cmf.UpdateRaw(100m));
        Assert.Throws<NotSupportedException>(() => cmf.Update(Make.Quote(99m, 101m)));
        Assert.Throws<NotSupportedException>(() => cmf.Update(Make.Trade(100m, 5m)));
        Assert.False(cmf.HasInputs);
        Assert.False(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void Non_positive_period_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChaikinMoneyFlow(period));
    }

    [Fact]
    public void Reset_clears_state_and_replays_identically()
    {
        ChaikinMoneyFlow cmf = new(5);
        decimal[] firstPass = new decimal[Series.Bars.Length];
        for (int i = 0; i < Series.Bars.Length; i++)
        {
            cmf.Update(Make.Bar(Series.Bars[i]));
            firstPass[i] = cmf.Value;
        }

        Assert.True(cmf.IsInitialized);
        cmf.Reset();
        Assert.False(cmf.HasInputs);
        Assert.False(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            cmf.Update(Make.Bar(Series.Bars[i]));
            Assert.Equal(firstPass[i], cmf.Value);
        }
    }

    [Fact]
    public void Name_and_factory_parsing_are_invariant_under_comma_decimal_culture()
    {
        CultureInfo previous = CultureInfo.CurrentCulture;
        CultureInfo previousUi = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo comma = (CultureInfo)CultureInfo.InvariantCulture.Clone();
            comma.NumberFormat.NumberDecimalSeparator = ",";
            comma.NumberFormat.NumberGroupSeparator = ".";
            comma.NumberFormat.NegativeSign = "~";
            CultureInfo.CurrentCulture = comma;
            CultureInfo.CurrentUICulture = comma;

            Assert.Equal("0,5", 0.5m.ToString(CultureInfo.CurrentCulture));

            ChaikinMoneyFlow direct = new(20);
            Assert.Equal("CMF(20)", direct.Name);

            var fromFactory = Assert.IsType<ChaikinMoneyFlow>(
                new BuiltinIndicatorFactory().Create("CMF", new Dictionary<string, string> { ["period"] = "2" }));
            Assert.Equal("CMF(2)", fromFactory.Name);

            fromFactory.Update(Make.Bar(high: 12m, low: 8m, close: 11m, volume: 3m));
            fromFactory.Update(Make.Bar(high: 12m, low: 8m, close: 8m, volume: 1m));
            Assert.Equal(0.125m, fromFactory.Value);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
            CultureInfo.CurrentUICulture = previousUi;
        }
    }

    private static Bar RawBar(decimal high, decimal low, decimal close, decimal volume, byte precision)
    {
        UnixNanos t = Make.Epoch2024;
        return new Bar(
            Make.CandleSeries,
            new Price(close, precision),
            new Price(high, precision),
            new Price(low, precision),
            new Price(close, precision),
            new Quantity(volume, precision),
            t,
            t);
    }

    private static Ohlcv[] GenerateDeterministicBars(int count, ulong seed)
    {
        Ohlcv[] bars = new Ohlcv[count];
        ulong state = seed;
        for (int i = 0; i < count; i++)
        {
            bars[i] = NextBar(ref state);
        }

        return bars;
    }

    private static Ohlcv NextBar(ref ulong state)
    {
        static ulong Next(ref ulong s)
        {
            s = unchecked(s * 6364136223846793005UL + 1442695040888963407UL);
            return s >> 33;
        }

        int kind = (int)(Next(ref state) % 32);
        decimal low = 50m + (Next(ref state) % 100_000) / 1000m;

        // Exercise flat bars (~6%) and prime-denominator ranges (3, 7, 13, 97) to stress repeating fractions.
        decimal span = kind switch
        {
            0 or 1 => 0m,
            2 => 0.0003m,
            3 => 0.0007m,
            4 => 0.0013m,
            5 => 0.0097m,
            _ => (1m + (Next(ref state) % 5000)) / 1000m,
        };
        decimal high = low + span;
        decimal close = span == 0m ? low : low + decimal.Round(span * (Next(ref state) % 10_001) / 10_000m, 4, MidpointRounding.ToEven);
        if (close < low)
        {
            close = low;
        }
        else if (close > high)
        {
            close = high;
        }

        // Exercise zero-volume bars (~6%) alongside micro and large volumes.
        decimal volume = kind switch
        {
            6 or 7 => 0m,
            8 => 0.001m,
            9 => 999_999.125m,
            _ => (1m + (Next(ref state) % 50_000)) / 100m,
        };

        return new Ohlcv(close, high, low, close, volume);
    }

    // Completely independent exact rational oracle using reduced BigInteger fractions (Num / Den).
    // Shares no arithmetic code with ChaikinMoneyFlow.
    private static decimal ExactRationalCmf(IReadOnlyList<Ohlcv> bars, int start, int length)
    {
        ExactRational sumMfv = ExactRational.Zero;
        ExactRational sumVol = ExactRational.Zero;

        for (int i = start; i < start + length; i++)
        {
            Ohlcv b = bars[i];
            ExactRational h = ExactRational.FromDecimal(b.High);
            ExactRational l = ExactRational.FromDecimal(b.Low);
            ExactRational c = ExactRational.FromDecimal(b.Close);
            ExactRational v = ExactRational.FromDecimal(b.Volume);
            ExactRational range = h - l;
            if (!range.IsZero && !v.IsZero)
            {
                ExactRational mfm = ((c - l) - (h - c)) / range;
                sumMfv += mfm * v;
            }

            sumVol += v;
        }

        return sumVol.IsZero ? 0m : (sumMfv / sumVol).ToDecimalHalfEven();
    }

    private readonly struct ExactRational
    {
        public static readonly ExactRational Zero = new(BigInteger.Zero, BigInteger.One);
        private static readonly BigInteger DecMax = (BigInteger)decimal.MaxValue;

        public BigInteger Num { get; }
        public BigInteger Den { get; }
        public bool IsZero => Num.IsZero;

        private ExactRational(BigInteger num, BigInteger den)
        {
            if (den.Sign < 0)
            {
                num = -num;
                den = -den;
            }

            if (num.IsZero)
            {
                Num = BigInteger.Zero;
                Den = BigInteger.One;
            }
            else
            {
                BigInteger g = BigInteger.GreatestCommonDivisor(BigInteger.Abs(num), den);
                Num = num / g;
                Den = den / g;
            }
        }

        public static ExactRational FromDecimal(decimal value)
        {
            int[] bits = decimal.GetBits(value);
            BigInteger mantissa = ((BigInteger)(uint)bits[2] << 64) | ((BigInteger)(uint)bits[1] << 32) | (uint)bits[0];
            if ((bits[3] & int.MinValue) != 0)
            {
                mantissa = -mantissa;
            }

            int scale = (bits[3] >> 16) & 0x7F;
            return new ExactRational(mantissa, BigInteger.Pow(10, scale));
        }

        public static ExactRational operator +(ExactRational a, ExactRational b) => new(a.Num * b.Den + b.Num * a.Den, a.Den * b.Den);
        public static ExactRational operator -(ExactRational a, ExactRational b) => new(a.Num * b.Den - b.Num * a.Den, a.Den * b.Den);
        public static ExactRational operator *(ExactRational a, ExactRational b) => new(a.Num * b.Num, a.Den * b.Den);
        public static ExactRational operator /(ExactRational a, ExactRational b) => new(a.Num * b.Den, a.Den * b.Num);

        public decimal ToDecimalHalfEven()
        {
            if (Num.IsZero)
            {
                return 0m;
            }

            bool negative = Num.Sign < 0;
            BigInteger absNum = BigInteger.Abs(Num);
            for (int scale = 28; scale >= 0; scale--)
            {
                BigInteger scaled = absNum * BigInteger.Pow(10, scale);
                BigInteger q = BigInteger.DivRem(scaled, Den, out BigInteger r);
                int cmp = (r << 1).CompareTo(Den);
                if (cmp > 0 || (cmp == 0 && !q.IsEven))
                {
                    q++;
                }

                if (q <= DecMax)
                {
                    int finalScale = scale;
                    while (finalScale > 0 && (q % 10).IsZero)
                    {
                        q /= 10;
                        finalScale--;
                    }

                    if (q.IsZero)
                    {
                        return 0m;
                    }

                    return new decimal(
                        unchecked((int)(uint)(q & uint.MaxValue)),
                        unchecked((int)(uint)((q >> 32) & uint.MaxValue)),
                        unchecked((int)(uint)(q >> 64)),
                        negative,
                        (byte)finalScale);
                }
            }

            throw new OverflowException("Rational value exceeds decimal range.");
        }
    }
}
