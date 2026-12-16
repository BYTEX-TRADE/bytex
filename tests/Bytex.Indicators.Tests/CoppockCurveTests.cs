using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Coppock = WMA(wma) of ROC(long) + ROC(short), each ROC in percent.
// Hand table, wma=2, long=2, short=1, prices 100 100 110 121:
//   at 110: ROC(2)=+10%, ROC(1)=+10%, sum=20 (WMA not yet full)
//   at 121: ROC(2)=+21%, ROC(1)=+10%, sum=31; WMA(2)=(20*1+31*2)/3=27.333...
public class CoppockCurveTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        CoppockCurve coppock = new(wmaPeriod: 2, longRocPeriod: 2, shortRocPeriod: 1);

        foreach (decimal v in new[] { 100m, 100m, 110m })
        {
            coppock.UpdateRaw(v);
            Assert.True(coppock.HasInputs);
            Assert.False(coppock.IsInitialized);
            Assert.Equal(0m, coppock.Value);
        }

        coppock.UpdateRaw(121m);

        Assert.True(coppock.IsInitialized);
        Check.Close(82m / 3m, coppock.Value, because: "WMA(2) of 20 and 31");
    }

    [Fact]
    public void A_constant_series_gives_zero_once_initialized()
    {
        CoppockCurve coppock = new();
        for (int i = 0; i < 40; i++)
        {
            coppock.UpdateRaw(50m);
        }

        Assert.True(coppock.IsInitialized);
        Assert.Equal(0m, coppock.Value);
    }

    [Fact]
    public void Default_periods_need_long_roc_plus_wma_inputs()
    {
        CoppockCurve coppock = new();
        // ROC(14) first exists at input 15; WMA(10) then needs 9 more sums: input 24.
        for (int i = 0; i < 23; i++)
        {
            coppock.UpdateRaw(100m + i);
            Assert.False(coppock.IsInitialized, $"input #{i + 1}");
        }

        coppock.UpdateRaw(123m);
        Assert.True(coppock.IsInitialized);
        Assert.True(coppock.Value > 0m);
    }

    [Fact]
    public void Reset_clears_state()
    {
        CoppockCurve coppock = new(wmaPeriod: 2, longRocPeriod: 2, shortRocPeriod: 1);
        foreach (decimal v in new[] { 100m, 100m, 110m, 121m })
        {
            coppock.UpdateRaw(v);
        }

        Assert.True(coppock.IsInitialized);

        coppock.Reset();

        Assert.False(coppock.HasInputs);
        Assert.False(coppock.IsInitialized);
        Assert.Equal(0m, coppock.Value);
    }

    [Theory]
    [InlineData(0, 14, 11)]
    [InlineData(10, 0, 11)]
    [InlineData(10, 14, 0)]
    public void Non_positive_periods_throw(int wma, int longRoc, int shortRoc)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new CoppockCurve(wma, longRoc, shortRoc));
    }
}
