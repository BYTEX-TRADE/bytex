using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

public class ChaikinMoneyFlowTests
{
    private static decimal ReferenceCmf(IReadOnlyList<Ohlcv> bars, int endIndex, int period)
    {
        decimal sumSigned = 0m;
        decimal sumVol = 0m;
        for (int i = endIndex - period + 1; i <= endIndex; i++)
        {
            Ohlcv b = bars[i];
            decimal range = b.High - b.Low;
            decimal signedVol = range == 0m ? 0m : b.Volume * (2m * b.Close - b.High - b.Low) / range;
            sumSigned += signedVol;
            sumVol += b.Volume;
        }

        return sumVol == 0m ? 0m : sumSigned / sumVol;
    }

    [Fact]
    public void It_matches_the_hand_derived_two_bar_example_exactly()
    {
        // Period 2: (12, 8, 11, 3) -> multiplier = (22 - 12 - 8) / 4 = 0.5 -> signedVol = 1.5
        //           (12, 8, 8, 1)  -> multiplier = (16 - 12 - 8) / 4 = -1.0 -> signedVol = -1.0
        // Sum signed volume = 0.5, total volume = 4 -> CMF = 0.5 / 4 = 0.125
        ChaikinMoneyFlow cmf = new(period: 2);

        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 11m, volume: 3m));
        Assert.True(cmf.HasInputs);
        Assert.False(cmf.IsInitialized);

        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 8m, volume: 1m));
        Assert.True(cmf.IsInitialized);
        Assert.Equal(0.125m, cmf.Value);
    }

    [Fact]
    public void It_matches_an_independent_rolling_window_reference_across_forty_bars()
    {
        const int period = 10;
        ChaikinMoneyFlow cmf = new(period);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            cmf.Update(Make.Bar(Series.Bars[i]));
            if (i < period - 1)
            {
                Assert.False(cmf.IsInitialized);
            }
            else
            {
                Assert.True(cmf.IsInitialized);
                decimal expected = ReferenceCmf(Series.Bars, i, period);
                Check.Close(expected, cmf.Value);
                Assert.InRange(cmf.Value, -1m, 1m);
            }
        }
    }

    [Fact]
    public void Zero_range_bar_contributes_zero_signed_volume_and_zero_volume_window_yields_zero()
    {
        // Bar 1: close at high -> signedVol = +10, vol = 10
        // Bar 2: flat bar (high == low) -> signedVol = 0, vol = 10
        // CMF = 10 / 20 = 0.5
        ChaikinMoneyFlow cmf = new(period: 2);
        cmf.Update(105m, 100m, 105m, 10m);
        cmf.Update(105m, 105m, 105m, 10m);
        Assert.True(cmf.IsInitialized);
        Assert.Equal(0.5m, cmf.Value);

        // Zero-volume window must not divide by zero and yields 0
        ChaikinMoneyFlow zeroVol = new(period: 2);
        zeroVol.Update(105m, 100m, 104m, 0m);
        zeroVol.Update(106m, 101m, 102m, 0m);
        Assert.True(zeroVol.IsInitialized);
        Assert.Equal(0m, zeroVol.Value);
    }

    [Fact]
    public void Non_positive_period_throws_ArgumentOutOfRangeException()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChaikinMoneyFlow(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChaikinMoneyFlow(-5));
    }

    [Fact]
    public void Reset_clears_state_and_replays_identically()
    {
        ChaikinMoneyFlow cmf = new(period: 5);
        for (int i = 0; i < 12; i++)
        {
            cmf.Update(Make.Bar(Series.Bars[i]));
        }

        decimal first = cmf.Value;
        Assert.True(cmf.IsInitialized);

        cmf.Reset();
        Assert.False(cmf.HasInputs);
        Assert.False(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        for (int i = 0; i < 12; i++)
        {
            cmf.Update(Make.Bar(Series.Bars[i]));
        }

        Assert.True(cmf.IsInitialized);
        Assert.Equal(first, cmf.Value);
    }
}
