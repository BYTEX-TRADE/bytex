using System.Numerics;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Independently derived numerical checks for Chaikin Money Flow (CMF):
//   MFM = ((close - low) - (high - close)) / (high - low), or 0 when high == low
//   MFV = MFM * volume
//   CMF = sum(MFV over last N bars) / sum(volume over last N bars), or 0 when total volume == 0.
public class ChaikinMoneyFlowTests
{
    // Hand-worked starter check: period 2 with (12, 8, 11, 3) and (12, 8, 8, 1).
    // Bar 1: MFM = (3 - 1) / 4 = 0.5, MFV = 1.5, vol = 3
    // Bar 2: MFM = (0 - 4) / 4 = -1,  MFV = -1,  vol = 1
    // CMF = (1.5 - 1) / (3 + 1) = 0.5 / 4 = 0.125.
    [Fact]
    public void Chaikin_money_flow_matches_the_hand_worked_two_bar_example()
    {
        ChaikinMoneyFlow cmf = new(2);

        cmf.Update(Make.Bar(12m, 8m, 11m, volume: 3m));
        Assert.True(cmf.HasInputs);
        Assert.False(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        cmf.Update(Make.Bar(12m, 8m, 8m, volume: 1m));
        Assert.True(cmf.IsInitialized);
        Assert.Equal(0.125m, cmf.Value);

        // Bar 3 evicts bar 1: (10, 6, 10, 3) -> MFM = +1, MFV = +3, vol = 3.
        // Window is now bar 2 (-1, vol 1) + bar 3 (+3, vol 3) -> CMF = 2 / 4 = 0.5.
        cmf.Update(Make.Bar(10m, 6m, 10m, volume: 3m));
        Assert.Equal(0.5m, cmf.Value);
    }

    [Fact]
    public void Zero_range_bars_contribute_zero_signed_volume_but_still_count_toward_total_volume()
    {
        ChaikinMoneyFlow cmf = new(2);

        // Bar 1: close at high -> MFM = +1, MFV = +4, vol = 4.
        cmf.Update(Make.Bar(12m, 8m, 12m, volume: 4m));
        // Bar 2: flat bar (H == L == C == 10), vol = 4 -> MFV = 0, vol = 4.
        cmf.Update(Make.Bar(10m, 10m, 10m, volume: 4m));

        Assert.True(cmf.IsInitialized);
        Assert.Equal(0.5m, cmf.Value);
    }

    [Fact]
    public void A_zero_volume_window_reports_zero_and_recovers_when_volume_returns()
    {
        ChaikinMoneyFlow cmf = new(2);

        cmf.Update(Make.Bar(12m, 8m, 12m, volume: 0m));
        Assert.False(cmf.IsInitialized);

        cmf.Update(Make.Bar(12m, 8m, 8m, volume: 0m));
        Assert.True(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        // Next bar has positive volume closing at low -> window MFV = -5, total volume = 5 -> CMF = -1.
        cmf.Update(Make.Bar(12m, 8m, 8m, volume: 5m));
        Assert.True(cmf.IsInitialized);
        Assert.Equal(-1m, cmf.Value);
    }

    [Fact]
    public void Extremes_at_high_low_and_midpoint_hit_the_exact_bounds()
    {
        ChaikinMoneyFlow highCmf = new(3);
        ChaikinMoneyFlow lowCmf = new(3);
        ChaikinMoneyFlow midCmf = new(3);

        for (int i = 0; i < 3; i++)
        {
            highCmf.Update(Make.Bar(20m, 10m, 20m, volume: i + 1m));
            lowCmf.Update(Make.Bar(20m, 10m, 10m, volume: i + 1m));
            midCmf.Update(Make.Bar(20m, 10m, 15m, volume: i + 1m));
        }

        Assert.Equal(1m, highCmf.Value);
        Assert.Equal(-1m, lowCmf.Value);
        Assert.Equal(0m, midCmf.Value);
    }

    [Fact]
    public void Expired_rounded_signed_volumes_leave_no_residual_drift()
    {
        ChaikinMoneyFlow cmf = new(2);

        // (13, 10, 11, 1) has MFM = -1/3 (repeating decimal); once evicted by two flat/midpoint bars,
        // CMF must return to exact 0 rather than keeping a 1e-28 subtraction residual.
        cmf.Update(Make.Bar(13m, 10m, 11m, volume: 1m));
        cmf.Update(Make.Bar(12m, 8m, 10m, volume: 2m));
        cmf.Update(Make.Bar(12m, 8m, 10m, volume: 2m));

        Assert.Equal(0m, cmf.Value);
    }

    [Fact]
    public void Large_prices_and_volumes_near_the_decimal_boundary_stay_exact_and_bounded()
    {
        // High/low/close near 5e28 would overflow naive (2 * close - high - low).
        ChaikinMoneyFlow largePrice = new(1);
        largePrice.Update(50_000_000_000_000_000_000_000_000_004m, 50_000_000_000_000_000_000_000_000_000m, 50_000_000_000_000_000_000_000_000_003m, 10m);
        Assert.Equal(0.5m, largePrice.Value);

        // Two bars whose combined volume exceeds decimal.MaxValue (6e28 + 2e28 = 8e28).
        ChaikinMoneyFlow largeVolume = new(2);
        largeVolume.Update(12m, 8m, 11m, 6e28m); // MFM = +0.5 -> MFV = +3e28
        largeVolume.Update(12m, 8m, 8m, 2e28m);  // MFM = -1.0 -> MFV = -2e28 -> CMF = +1e28 / 8e28 = 0.125
        Assert.Equal(0.125m, largeVolume.Value);
    }

    [Fact]
    public void It_matches_an_exact_rational_reference_across_the_shared_forty_bar_series()
    {
        const int period = 6;
        ChaikinMoneyFlow cmf = new(period);
        Ohlcv[] bars = Series.Bars;

        for (int i = 0; i < bars.Length; i++)
        {
            cmf.Update(Make.Bar(bars[i]));
            if (i < period - 1)
            {
                Assert.False(cmf.IsInitialized);
                continue;
            }

            Assert.True(cmf.IsInitialized);
            decimal expected = ExactRationalCmf(bars, i - period + 1, period);
            Check.Close(expected, cmf.Value, 0.000000000000000001m, $"bar {i}");
        }
    }

    [Fact]
    public void It_refuses_inputs_without_bar_range_and_volume_and_invalid_raw_arguments()
    {
        ChaikinMoneyFlow cmf = new(5);

        Assert.Throws<NotSupportedException>(() => cmf.UpdateRaw(10m));
        Assert.Throws<NotSupportedException>(() => cmf.Update(Make.Quote(10m, 11m)));
        Assert.Throws<NotSupportedException>(() => cmf.Update(Make.Trade(10m)));
        Assert.Throws<ArgumentOutOfRangeException>(() => cmf.Update(8m, 12m, 10m, 1m));
        Assert.Throws<ArgumentOutOfRangeException>(() => cmf.Update(12m, 8m, 10m, -1m));
    }

    private static decimal ExactRationalCmf(Ohlcv[] bars, int start, int count)
    {
        // Scale every decimal to exact BigInteger tenths/ten-thousandths (10^4 covers Make.PricePrecision and SizePrecision).
        const int scale = 10_000;
        BigInteger totalSignedNum = BigInteger.Zero;
        BigInteger totalSignedDen = BigInteger.One;
        BigInteger totalVol = BigInteger.Zero;

        for (int j = start; j < start + count; j++)
        {
            BigInteger h = new(decimal.Truncate(bars[j].High * scale));
            BigInteger l = new(decimal.Truncate(bars[j].Low * scale));
            BigInteger c = new(decimal.Truncate(bars[j].Close * scale));
            BigInteger v = new(decimal.Truncate(bars[j].Volume * scale));
            totalVol += v;

            BigInteger range = h - l;
            if (range == BigInteger.Zero || v == BigInteger.Zero)
            {
                continue;
            }

            BigInteger num = ((c - l) - (h - c)) * v;
            totalSignedNum = totalSignedNum * range + num * totalSignedDen;
            totalSignedDen *= range;
            BigInteger gcd = BigInteger.GreatestCommonDivisor(BigInteger.Abs(totalSignedNum), totalSignedDen);
            if (gcd > BigInteger.One)
            {
                totalSignedNum /= gcd;
                totalSignedDen /= gcd;
            }
        }

        if (totalVol == BigInteger.Zero)
        {
            return 0m;
        }

        // Convert exact fraction totalSignedNum / (totalSignedDen * totalVol) to decimal with 24 decimal digits.
        BigInteger denom = totalSignedDen * totalVol;
        BigInteger scaled = BigInteger.Pow(10, 24);
        BigInteger quotient = BigInteger.DivRem(totalSignedNum * scaled, denom, out BigInteger rem);
        if (BigInteger.Abs(rem) * 2 >= denom)
        {
            quotient += totalSignedNum.Sign;
        }

        return (decimal)quotient / 1_000_000_000_000_000_000_000_000m;
    }
}
