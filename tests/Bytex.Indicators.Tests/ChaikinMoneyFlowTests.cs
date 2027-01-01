using System.Numerics;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// CMF = sum(volume * (2 * close - high - low) / (high - low)) / sum(volume) over the last N bars.
// Two kinds of expectation are used, and neither comes from the class: worked examples small enough to do by hand, and
// the published formula evaluated as an exact fraction of integers, which has no rounding to share with the decimal code.
public class ChaikinMoneyFlowTests
{
    [Fact]
    public void It_is_signed_volume_over_total_volume()
    {
        ChaikinMoneyFlow cmf = new(2);

        // (22 - 12 - 8) / 4 = 0.5 of a volume of 3 is 1.5.
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 11m, volume: 3m));

        // (16 - 12 - 8) / 4 = -1 of a volume of 1 is -1, so (1.5 - 1) / (3 + 1).
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 8m, volume: 1m));
        Assert.Equal(0.125m, cmf.Value);

        // The first bar leaves. (28 - 14 - 10) / 4 = 1 of a volume of 3 is 3, so (3 - 1) / (1 + 3).
        cmf.Update(Make.Bar(high: 14m, low: 10m, close: 14m, volume: 3m));
        Assert.Equal(0.5m, cmf.Value);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(7)]
    [InlineData(20)]
    [InlineData(40)]
    public void It_matches_the_exact_fraction_on_the_shared_series(int period) =>
        AssertMatchesExactly(Series.Bars, period);

    [Theory]
    [InlineData(1)]
    [InlineData(20)]
    [InlineData(200)]
    public void It_does_not_drift_over_thousands_of_evictions(int period) =>
        AssertMatchesExactly(LongSeries(5_000), period);

    [Fact]
    public void A_streamed_value_equals_one_built_from_the_window_alone()
    {
        const int period = 20;
        Ohlcv[] bars = LongSeries(1_000);
        ChaikinMoneyFlow streamed = new(period);

        for (int i = 0; i < bars.Length; i++)
        {
            streamed.Update(Make.Bar(bars[i]));
            if (i < period - 1)
            {
                continue;
            }

            ChaikinMoneyFlow window = new(period);
            for (int j = i - period + 1; j <= i; j++)
            {
                window.Update(Make.Bar(bars[j]));
            }

            Assert.Equal(window.Value, streamed.Value);
        }
    }

    [Fact]
    public void It_is_ready_on_the_bar_that_fills_the_window_and_reports_zero_before()
    {
        ChaikinMoneyFlow cmf = new(3);

        for (int i = 0; i < 2; i++)
        {
            cmf.Update(Make.Bar(high: 12m, low: 8m, close: 12m));
            Assert.True(cmf.HasInputs);
            Assert.False(cmf.IsInitialized);
            Assert.Equal(0m, cmf.Value);
        }

        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 12m));
        Assert.True(cmf.IsInitialized);
        Assert.Equal(1m, cmf.Value);
    }

    [Fact]
    public void A_period_of_one_is_the_close_location_of_the_current_bar()
    {
        ChaikinMoneyFlow cmf = new(1);

        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 9m, volume: 7m));
        Assert.True(cmf.IsInitialized);
        Assert.Equal(-0.5m, cmf.Value);

        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 12m, volume: 900m));
        Assert.Equal(1m, cmf.Value);
    }

    [Fact]
    public void A_bar_without_range_adds_volume_and_no_pressure()
    {
        ChaikinMoneyFlow cmf = new(2);

        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 12m, volume: 2m));
        cmf.Update(Make.Bar(high: 10m, low: 10m, close: 10m, volume: 6m));
        Assert.Equal(0.25m, cmf.Value);
    }

    [Fact]
    public void A_window_without_volume_is_zero_and_the_next_trade_is_measured_alone()
    {
        ChaikinMoneyFlow cmf = new(2);

        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 11m, volume: 3m));
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 12m, volume: 0m));
        Assert.Equal(0.5m, cmf.Value);

        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 8m, volume: 0m));
        Assert.True(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 9m, volume: 5m));
        Assert.Equal(-0.5m, cmf.Value);
    }

    [Fact]
    public void A_close_too_large_to_double_is_still_measured()
    {
        // 2 * 7e28 is past the largest decimal. (14 - 7.5 - 5.5) / 2 = 0.5 and (12 - 7.5 - 5.5) / 2 = -0.5.
        ChaikinMoneyFlow cmf = new(2);

        cmf.Update(Make.Bar(high: 7.5e28m, low: 5.5e28m, close: 7e28m, volume: 6e28m));
        cmf.Update(Make.Bar(high: 7.5e28m, low: 5.5e28m, close: 6e28m, volume: 1e28m));
        Check.Close(2.5m / 7m, cmf.Value);
    }

    [Fact]
    public void A_dominant_bar_leaves_nothing_behind_when_it_is_evicted()
    {
        ChaikinMoneyFlow cmf = new(2);

        cmf.Update(Make.Bar(high: 3m, low: 0m, close: 2m, volume: 7e28m));
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 11m, volume: 0.003m));
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 8m, volume: 0.001m));
        Assert.Equal(0.125m, cmf.Value);
    }

    [Fact]
    public void A_volume_total_past_the_decimal_range_is_refused_without_changing_anything()
    {
        ChaikinMoneyFlow cmf = new(2);

        Assert.Throws<OverflowException>(() =>
        {
            cmf.Update(Make.Bar(high: 12m, low: 8m, close: 11m, volume: 5e28m));
            cmf.Update(Make.Bar(high: 12m, low: 8m, close: 12m, volume: 5e28m));
        });
        Assert.False(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        // The refused bar is not in the window: (0.5 * 5 - 1 * 1) / (5 + 1).
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 8m, volume: 1e28m));
        Assert.True(cmf.IsInitialized);
        Assert.Equal(0.25m, cmf.Value);
    }

    [Fact]
    public void Reset_part_way_through_a_window_forgets_it()
    {
        ChaikinMoneyFlow used = new(5);
        for (int i = 0; i < 8; i++)
        {
            used.Update(Make.Bar(Series.Bars[i]));
        }

        used.Reset();
        Assert.False(used.HasInputs);
        Assert.False(used.IsInitialized);
        Assert.Equal(0m, used.Value);

        ChaikinMoneyFlow fresh = new(5);
        foreach (Ohlcv bar in Series.Bars.Reverse())
        {
            used.Update(Make.Bar(bar));
            fresh.Update(Make.Bar(bar));
            Assert.Equal(fresh.IsInitialized, used.IsInitialized);
            Assert.Equal(fresh.Value, used.Value);
        }
    }

    [Fact]
    public void It_refuses_everything_but_a_bar()
    {
        ChaikinMoneyFlow cmf = new(2);

        Assert.Throws<NotSupportedException>(() => cmf.UpdateRaw(10m));
        Assert.Throws<NotSupportedException>(() => cmf.Update(Make.Quote(10m, 11m)));
        Assert.Throws<NotSupportedException>(() => cmf.Update(Make.Trade(10m)));
        Assert.False(cmf.HasInputs);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void It_refuses_a_period_below_one(int period) =>
        Assert.Equal("period", Assert.Throws<ArgumentOutOfRangeException>(() => new ChaikinMoneyFlow(period)).ParamName);

    /// <summary>Runs the indicator and checks every ready value against the exact fraction for its window.</summary>
    private static void AssertMatchesExactly(IReadOnlyList<Ohlcv> bars, int period)
    {
        ChaikinMoneyFlow cmf = new(period);
        for (int i = 0; i < bars.Count; i++)
        {
            cmf.Update(Make.Bar(bars[i]));
            Assert.Equal(i >= period - 1, cmf.IsInitialized);
            if (!cmf.IsInitialized)
            {
                continue;
            }

            Fraction expected = Exact(bars, i - period + 1, period);
            Fraction error = Fraction.Of(cmf.Value) - expected;

            // |error| <= 1e-26, cross-multiplied so that the comparison itself is in integers.
            Assert.True(
                BigInteger.Abs(error.Numerator) * BigInteger.Pow(10, 26) <= error.Denominator,
                $"bar {i}: {cmf.Value} is not {expected.Numerator}/{expected.Denominator}");
        }
    }

    /// <summary>The published formula over one window, without rounding.</summary>
    private static Fraction Exact(IReadOnlyList<Ohlcv> bars, int start, int period)
    {
        Fraction signed = Fraction.Of(0m);
        Fraction total = Fraction.Of(0m);
        for (int i = start; i < start + period; i++)
        {
            Fraction high = Fraction.Of(bars[i].High);
            Fraction low = Fraction.Of(bars[i].Low);
            Fraction close = Fraction.Of(bars[i].Close);
            Fraction volume = Fraction.Of(bars[i].Volume);
            total += volume;
            if (bars[i].High != bars[i].Low)
            {
                signed += volume * (close + close - high - low) / (high - low);
            }
        }

        return total.Numerator.IsZero ? total : signed / total;
    }

    /// <summary>
    /// Repeatable bars with no random generator: small coprime strides give ranges of 0 to 1.12, a close anywhere in the
    /// range, and volumes from 0 to 9,999.999.
    /// </summary>
    private static Ohlcv[] LongSeries(int count) => Enumerable.Range(1, count).Select(i =>
    {
        long n = i;
        decimal low = 100m + n * 7_919 % 5_003 / 100m;
        int ticks = (int)(n * 31 % 113);
        decimal close = low + (ticks == 0 ? 0 : n * 17 % (ticks + 1)) / 100m;
        decimal volume = n % 11 == 0 ? 0m : n * 104_729 % 10_000_000 / 1_000m;
        return new Ohlcv(low, low + ticks / 100m, low, close, volume);
    }).ToArray();

    /// <summary>A ratio of two integers in lowest terms, with a positive denominator.</summary>
    private readonly record struct Fraction
    {
        private Fraction(BigInteger numerator, BigInteger denominator)
        {
            BigInteger divisor = BigInteger.GreatestCommonDivisor(numerator, denominator) * denominator.Sign;
            Numerator = numerator / divisor;
            Denominator = denominator / divisor;
        }

        public BigInteger Numerator { get; }

        public BigInteger Denominator { get; }

        /// <summary>A decimal is an integer over a power of ten, so this is exact.</summary>
        public static Fraction Of(decimal value)
        {
            int[] bits = decimal.GetBits(value);
            BigInteger digits = ((BigInteger)(uint)bits[2] << 64) | ((BigInteger)(uint)bits[1] << 32) | (uint)bits[0];
            return new Fraction(value < 0m ? -digits : digits, BigInteger.Pow(10, value.Scale));
        }

        public static Fraction operator +(Fraction a, Fraction b) =>
            new(a.Numerator * b.Denominator + b.Numerator * a.Denominator, a.Denominator * b.Denominator);

        public static Fraction operator -(Fraction a, Fraction b) =>
            new(a.Numerator * b.Denominator - b.Numerator * a.Denominator, a.Denominator * b.Denominator);

        public static Fraction operator *(Fraction a, Fraction b) =>
            new(a.Numerator * b.Numerator, a.Denominator * b.Denominator);

        public static Fraction operator /(Fraction a, Fraction b) =>
            new(a.Numerator * b.Denominator, a.Denominator * b.Numerator);
    }
}
