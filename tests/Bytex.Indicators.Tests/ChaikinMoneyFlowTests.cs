using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Marc Chaikin's Chaikin Money Flow:
// MFM = ((close - low) - (high - close)) / (high - low)  (0 when high == low)
// MFV = MFM * volume
// CMF(N) = Sum(MFV, N) / Sum(volume, N)                  (0 when Sum(volume) == 0), bounded in [-1, 1].
public class ChaikinMoneyFlowTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // period = 3
        // bar  H   L   C   V    MFM                 MFV     Sum(MFV)  Sum(V)  CMF
        // 1    12  8   12  100  ((4)-(0))/4 = +1    +100    +100      100     not initialized
        // 2    12  8   8   100  ((0)-(4))/4 = -1    -100       0      200     not initialized
        // 3    12  8   11  200  ((3)-(1))/4 = +0.5  +100    +100      400     +0.25
        // 4    10  10  10  100  flat -> 0              0       0      400      0.00
        // 5    20  10  10  100  ((0)-(10))/10 = -1  -100       0      400      0.00
        // 6    20  10  10  200  ((0)-(10))/10 = -1  -200    -300      400     -0.75
        ChaikinMoneyFlow cmf = new(3);

        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 12m, volume: 100m));
        Assert.False(cmf.IsInitialized);

        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 8m, volume: 100m));
        Assert.False(cmf.IsInitialized);

        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 11m, volume: 200m));
        Assert.True(cmf.IsInitialized);
        Check.Close(0.25m, cmf.Value);

        cmf.Update(Make.Bar(high: 10m, low: 10m, close: 10m, volume: 100m));
        Check.Close(0m, cmf.Value);

        cmf.Update(Make.Bar(high: 20m, low: 10m, close: 10m, volume: 100m));
        Check.Close(0m, cmf.Value);

        cmf.Update(Make.Bar(high: 20m, low: 10m, close: 10m, volume: 200m));
        Check.Close(-0.75m, cmf.Value);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(14)]
    [InlineData(20)]
    public void Matches_independent_naive_formula_over_fixture_series(int period)
    {
        ChaikinMoneyFlow cmf = new(period);
        for (int i = 0; i < Series.Bars.Length; i++)
        {
            cmf.Update(Make.Bar(Series.Bars[i]));
            if (i + 1 < period)
            {
                Assert.False(cmf.IsInitialized);
                continue;
            }

            Assert.True(cmf.IsInitialized);
            decimal sumMfv = 0m;
            decimal sumVol = 0m;
            for (int j = i - period + 1; j <= i; j++)
            {
                decimal h = Series.Bars[j].High;
                decimal l = Series.Bars[j].Low;
                decimal c = Series.Bars[j].Close;
                decimal v = Series.Bars[j].Volume;
                decimal range = h - l;
                decimal mfm = range == 0m ? 0m : ((c - l) - (h - c)) / range;
                sumMfv += mfm * v;
                sumVol += v;
            }

            decimal expected = sumVol == 0m ? 0m : sumMfv / sumVol;
            Check.Close(expected, cmf.Value, because: $"CMF, period {period}, index {i}");
        }
    }

    [Fact]
    public void Zero_volume_window_reports_zero_without_dividing_by_zero()
    {
        ChaikinMoneyFlow cmf = new(2);
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 11m, volume: 0m));
        cmf.Update(Make.Bar(high: 15m, low: 9m, close: 14m, volume: 0m));

        Assert.True(cmf.IsInitialized);
        Check.Close(0m, cmf.Value);
    }

    [Fact]
    public void Reset_clears_state_and_replays_identically()
    {
        ChaikinMoneyFlow cmf = new(3);
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 12m, volume: 100m));
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 8m, volume: 100m));
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 11m, volume: 200m));
        decimal first = cmf.Value;

        cmf.Reset();
        Assert.False(cmf.HasInputs);
        Assert.False(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 12m, volume: 100m));
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 8m, volume: 100m));
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 11m, volume: 200m));
        Check.Close(first, cmf.Value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public void Non_positive_period_is_refused(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChaikinMoneyFlow(period));
    }
}
