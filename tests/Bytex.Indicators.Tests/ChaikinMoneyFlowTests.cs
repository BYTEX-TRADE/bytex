using System.Numerics;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Chaikin money flow: MFM = ((close - low) - (high - close)) / (high - low), money flow volume is MFM times the
// bar's volume, and the value is the window's signed total over its volume, so a close at the high gives +1 per
// unit of volume and a close at the low -1. A zero-range bar has no multiplier and contributes zero signed volume,
// while its volume still counts in the denominator.
public class ChaikinMoneyFlowTests
{
    [Fact]
    public void The_briefs_worked_example_reads_an_eighth()
    {
        // Period 2: (12, 8, 11, 3) has MFM ((11-8) - (12-11)) / 4 = 1/2, signed volume 3/2;
        // (12, 8, 8, 1) has MFM ((8-8) - (12-8)) / 4 = -1, signed volume -1. (3/2 - 1) / 4 = 1/8.
        ChaikinMoneyFlow cmf = new(2);

        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 11m, volume: 3m));
        Assert.False(cmf.IsInitialized);

        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 8m, volume: 1m));

        Assert.True(cmf.IsInitialized);
        Assert.Equal(0.125m, cmf.Value);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(7)]
    [InlineData(20)]
    public void Values_match_an_exact_rational_recomputation_on_the_bar_series(int period)
    {
        ChaikinMoneyFlow cmf = new(period);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            cmf.Update(Make.Bar(Series.Bars[i]));

            Assert.Equal(i >= period - 1, cmf.IsInitialized);
            if (i >= period - 1)
            {
                Check.Close(ExpectedCmf(i, period), cmf.Value, because: $"index {i}");
                Assert.InRange(cmf.Value, -1m, 1m);
            }
        }
    }

    [Fact]
    public void It_becomes_initialized_on_exactly_the_Nth_bar_and_not_before()
    {
        ChaikinMoneyFlow cmf = new(4);
        Assert.False(cmf.HasInputs);
        Assert.Equal(0m, cmf.Value);

        for (int i = 1; i <= 3; i++)
        {
            cmf.Update(Make.Bar(high: 11m, low: 9m, close: 10m, volume: 5m));
            Assert.True(cmf.HasInputs);
            Assert.False(cmf.IsInitialized, $"after {i} bars");
            Assert.Equal(0m, cmf.Value);
        }

        cmf.Update(Make.Bar(high: 11m, low: 9m, close: 10m, volume: 5m));
        Assert.True(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value); // every close in the middle: no pressure either way
    }

    [Fact]
    public void The_default_period_is_twenty()
    {
        ChaikinMoneyFlow cmf = new();

        Assert.Equal(20, ChaikinMoneyFlow.DefaultPeriod);
        Assert.Equal(20, cmf.Period);
        Assert.Equal("CMF(20)", cmf.Name);
    }

    [Fact]
    public void Bars_and_the_component_update_agree()
    {
        ChaikinMoneyFlow byBar = new(2);
        ChaikinMoneyFlow byParts = new(2);

        foreach ((decimal high, decimal low, decimal close, decimal volume) in new[]
        {
            (12m, 8m, 11m, 3m), (12m, 8m, 8m, 1m), (20m, 10m, 12m, 9m),
        })
        {
            byBar.Update(Make.Bar(high, low, close, volume));
            byParts.Update(high, low, close, volume);
        }

        Assert.Equal(byBar.IsInitialized, byParts.IsInitialized);
        Assert.Equal(byBar.Value, byParts.Value);
    }

    [Fact]
    public void A_zero_range_bar_adds_no_signed_volume_but_its_volume_still_counts()
    {
        // Signed volumes 3/2 and 0 over a total volume of 4: the flat bar dilutes 1/2 down to 3/8.
        ChaikinMoneyFlow cmf = new(2);
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 11m, volume: 3m));
        cmf.Update(Make.Bar(high: 10m, low: 10m, close: 10m, volume: 1m));

        Assert.True(cmf.IsInitialized);
        Assert.Equal(0.375m, cmf.Value);

        // A window of nothing but flat bars signed nothing, whatever its volume.
        ChaikinMoneyFlow flat = new(3);
        for (int i = 0; i < 3; i++)
        {
            flat.Update(Make.Bar(high: 50m, low: 50m, close: 50m, volume: 7m));
        }

        Assert.True(flat.IsInitialized);
        Assert.Equal(0m, flat.Value);
    }

    [Fact]
    public void A_window_with_no_volume_reads_zero_and_recovers_when_volume_returns()
    {
        ChaikinMoneyFlow cmf = new(3);
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 11m, volume: 0m));
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 8m, volume: 0m));
        Assert.False(cmf.IsInitialized);

        cmf.Update(Make.Bar(high: 20m, low: 10m, close: 20m, volume: 0m));

        // The window is full but nothing traded: defined as zero rather than undefined, and still initialized.
        Assert.True(cmf.HasInputs);
        Assert.True(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        // Only the new bar has volume: 5/2 over 5.
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 11m, volume: 5m));
        Assert.Equal(0.5m, cmf.Value);

        // The zero-volume bar has evicted: (5/2 - 5) over 10.
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 8m, volume: 5m));
        Assert.Equal(-0.25m, cmf.Value);
    }

    [Fact]
    public void Every_close_at_the_high_reads_one_and_every_close_at_the_low_reads_minus_one()
    {
        ChaikinMoneyFlow cmf = new(2);
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 12m, volume: 3m));
        cmf.Update(Make.Bar(high: 15m, low: 10m, close: 15m, volume: 7m));
        Assert.Equal(1m, cmf.Value);

        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 8m, volume: 3m));
        cmf.Update(Make.Bar(high: 15m, low: 10m, close: 10m, volume: 7m));
        Assert.Equal(-1m, cmf.Value);

        // With a period of one the value is the bar's own multiplier.
        ChaikinMoneyFlow single = new(1);
        single.Update(Make.Bar(high: 12m, low: 8m, close: 10m, volume: 9m));
        Assert.Equal(0m, single.Value);
    }

    [Fact]
    public void Evicted_bars_leave_the_window()
    {
        ChaikinMoneyFlow cmf = new(2);
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 11m, volume: 3m));
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 8m, volume: 1m));
        Assert.Equal(0.125m, cmf.Value);

        // The first bar has left: (-1 + 4) over 5.
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 12m, volume: 4m));
        Assert.Equal(0.6m, cmf.Value);

        // Signeds 4 and -4 over 8.
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 8m, volume: 4m));
        Assert.Equal(0m, cmf.Value);
    }

    [Fact]
    public void Repeated_evictions_do_not_drift_from_the_window_the_textbook_defines()
    {
        // Signed volumes 3/2, -1 and 0 over a volume of 6: 1/2 over 6 every time the window is exactly this pattern.
        ChaikinMoneyFlow cmf = new(3);
        decimal expected = 0.5m / 6m;

        for (int repetition = 0; repetition < 60; repetition++)
        {
            cmf.Update(Make.Bar(high: 12m, low: 8m, close: 11m, volume: 3m));
            cmf.Update(Make.Bar(high: 12m, low: 8m, close: 8m, volume: 1m));
            cmf.Update(Make.Bar(high: 12m, low: 8m, close: 10m, volume: 2m));

            Assert.Equal(expected, cmf.Value);
        }
    }

    [Fact]
    public void Prices_near_decimal_MaxValue_do_not_overflow()
    {
        // The worked example shifted up to the top of the decimal range: 2 * close would overflow, the
        // (close - low) - (high - close) form does not.
        const decimal top = decimal.MaxValue;
        ChaikinMoneyFlow cmf = new(2);
        cmf.Update(Make.Bar(high: top, low: top - 4m, close: top - 1m, volume: 3m));
        cmf.Update(Make.Bar(high: top, low: top - 4m, close: top - 4m, volume: 1m));

        Assert.Equal(0.125m, cmf.Value);

        // A single bar at the extreme, with the extreme as its volume too: half its volume signed over itself.
        ChaikinMoneyFlow single = new(1);
        single.Update(high: top, low: top - 4m, close: top - 1m, volume: top);

        Check.Close(0.5m, single.Value, 0.000000000000000000000001m);
    }

    [Fact]
    public void A_window_total_beyond_decimal_range_is_rejected_without_advancing()
    {
        // The two windows advance together: a bar whose volume would take the window total past decimal range is
        // refused whole and leaves the indicator where the accepted bars left it, as with the money flow index.
        ChaikinMoneyFlow control = new(2);
        ChaikinMoneyFlow subject = new(2);
        control.Update(Make.Bar(high: 12m, low: 8m, close: 11m, volume: 4e28m));
        subject.Update(Make.Bar(high: 12m, low: 8m, close: 11m, volume: 4e28m));

        Assert.Throws<OverflowException>(() => subject.Update(Make.Bar(high: 12m, low: 8m, close: 11m, volume: 4e28m)));
        Assert.Equal((control.HasInputs, control.IsInitialized, control.Value), (subject.HasInputs, subject.IsInitialized, subject.Value));

        control.Update(Make.Bar(high: 12m, low: 8m, close: 8m, volume: 1m));
        subject.Update(Make.Bar(high: 12m, low: 8m, close: 8m, volume: 1m));

        Assert.Equal(control.Value, subject.Value);
        Check.Close(0.5m, subject.Value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-20)]
    public void A_period_below_one_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChaikinMoneyFlow(period));
    }

    [Fact]
    public void Reset_forgets_the_window_and_a_replay_reproduces_the_first_run()
    {
        ChaikinMoneyFlow cmf = new(6);
        List<(bool Initialized, decimal Value)> first = [];
        foreach (Ohlcv bar in Series.Bars)
        {
            cmf.Update(Make.Bar(bar));
            first.Add((cmf.IsInitialized, cmf.Value));
        }

        cmf.Reset();

        Assert.False(cmf.HasInputs);
        Assert.False(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        List<(bool Initialized, decimal Value)> second = [];
        foreach (Ohlcv bar in Series.Bars)
        {
            cmf.Update(Make.Bar(bar));
            second.Add((cmf.IsInitialized, cmf.Value));
        }

        Assert.Equal(first, second);
    }

    [Fact]
    public void It_refuses_what_carries_no_volume()
    {
        ChaikinMoneyFlow cmf = new(2);

        Assert.Throws<NotSupportedException>(() => cmf.UpdateRaw(10m));
        Assert.Throws<NotSupportedException>(() => cmf.Update(Make.Quote(10m, 11m)));
        Assert.Throws<NotSupportedException>(() => cmf.Update(Make.Trade(10m)));

        Assert.False(cmf.HasInputs);
        Assert.False(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);
    }

    // ----- Exact rational recomputation over Series.Bars, sharing no arithmetic with the engine -----

    private readonly record struct Fraction(BigInteger Numerator, BigInteger Denominator)
    {
        public static Fraction Zero => new(0, 1);

        public static Fraction Of(BigInteger numerator, BigInteger denominator) => Normalize(numerator, denominator);

        public static Fraction operator +(Fraction left, Fraction right) =>
            Normalize(
                left.Numerator * right.Denominator + right.Numerator * left.Denominator,
                left.Denominator * right.Denominator);

        private static Fraction Normalize(BigInteger numerator, BigInteger denominator)
        {
            if (denominator < 0)
            {
                numerator = -numerator;
                denominator = -denominator;
            }

            if (numerator == 0)
            {
                return Zero;
            }

            BigInteger divisor = BigInteger.GreatestCommonDivisor(BigInteger.Abs(numerator), denominator);
            return new(numerator / divisor, denominator / divisor);
        }
    }

    private static decimal ExpectedCmf(int end, int period)
    {
        Fraction signed = Fraction.Zero;
        Fraction volume = Fraction.Zero;

        for (int j = end - period + 1; j <= end; j++)
        {
            Ohlcv bar = Series.Bars[j];
            (BigInteger highUnits, int highScale) = Scaled(bar.High);
            (BigInteger lowUnits, int lowScale) = Scaled(bar.Low);
            (BigInteger closeUnits, int closeScale) = Scaled(bar.Close);
            (BigInteger volumeUnits, int volumeScale) = Scaled(bar.Volume);

            int priceScale = Math.Max(highScale, Math.Max(lowScale, closeScale));
            BigInteger high = highUnits * Pow10(priceScale - highScale);
            BigInteger low = lowUnits * Pow10(priceScale - lowScale);
            BigInteger close = closeUnits * Pow10(priceScale - closeScale);

            volume += Fraction.Of(volumeUnits, Pow10(volumeScale));

            BigInteger range = high - low;
            if (range != 0)
            {
                BigInteger multiplier = (close - low) - (high - close);
                signed += Fraction.Of(multiplier * volumeUnits, range * Pow10(volumeScale));
            }
        }

        if (volume.Numerator == 0)
        {
            return 0m;
        }

        Fraction cmf = Fraction.Of(signed.Numerator * volume.Denominator, signed.Denominator * volume.Numerator);
        return ToDecimal(cmf);
    }

    private static (BigInteger Units, int Scale) Scaled(decimal value)
    {
        int[] bits = decimal.GetBits(value);
        BigInteger units = (BigInteger)(uint)bits[0]
            | ((BigInteger)(uint)bits[1] << 32)
            | ((BigInteger)(uint)bits[2] << 64);
        if (bits[3] < 0)
        {
            units = -units;
        }

        return (units, (bits[3] >> 16) & 0xFF);
    }

    private static decimal ToDecimal(Fraction value)
    {
        BigInteger scaled = BigInteger.Abs(value.Numerator) * Pow10(28);
        BigInteger quotient = BigInteger.DivRem(scaled, value.Denominator, out BigInteger remainder);
        if (2 * remainder >= value.Denominator)
        {
            quotient++;
        }

        decimal result = (decimal)quotient / 1e28m;
        return value.Numerator < 0 ? -result : result;
    }

    private static BigInteger Pow10(int exponent) => BigInteger.Pow(10, exponent);
}
