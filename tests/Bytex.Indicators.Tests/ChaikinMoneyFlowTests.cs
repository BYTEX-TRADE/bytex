using Bytex.Indicators.Tests.Support;
using Xunit;

namespace Bytex.Indicators.Tests;

public sealed class ChaikinMoneyFlowTests
{
    [Fact]
    public void HandComputedPeriodThree()
    {
        // Every bar is high 10, low 0, volume 10, so the multiplier is (2*close - 10) / 10.
        // close:      5     7.5   6.25  8.75
        // multiplier: 0     0.5   0.25  0.75
        // flow:       0     5     2.5   7.5
        // First window:  (0 + 5 + 2.5) / 30 = 0.25. Second: (5 + 2.5 + 7.5) / 30 = 0.5.
        var cmf = new ChaikinMoneyFlow(3);

        cmf.Update(Make.Bar(10m, 0m, 5m, 10m));
        cmf.Update(Make.Bar(10m, 0m, 7.5m, 10m));
        Assert.False(cmf.IsInitialized);

        cmf.Update(Make.Bar(10m, 0m, 6.25m, 10m));
        Assert.True(cmf.IsInitialized);
        Check.Close(0.25m, cmf.Value);

        cmf.Update(Make.Bar(10m, 0m, 8.75m, 10m));
        Check.Close(0.5m, cmf.Value);
    }

    [Fact]
    public void FlatBarContributesVolumeButNoFlow()
    {
        // Flat bar: high == low, so the multiplier denominator is zero and the multiplier is 0;
        // its volume 30 still counts. Close on the high gives multiplier 1, flow 10.
        // CMF = (0 + 10) / (30 + 10) = 0.25.
        var cmf = new ChaikinMoneyFlow(2);

        cmf.Update(Make.Bar(5m, 5m, 5m, 30m));
        cmf.Update(Make.Bar(10m, 0m, 10m, 10m));

        Assert.True(cmf.IsInitialized);
        Check.Close(0.25m, cmf.Value);
    }

    [Fact]
    public void ZeroVolumeIsNotInitializedUntilVolumeArrives()
    {
        var cmf = new ChaikinMoneyFlow(2);

        cmf.Update(Make.Bar(10m, 0m, 10m, 0m));
        cmf.Update(Make.Bar(10m, 0m, 10m, 0m));
        Assert.False(cmf.IsInitialized);

        // Window is now one zero-volume bar and one close-on-the-high bar: 10 / 10 = 1.
        cmf.Update(Make.Bar(10m, 0m, 10m, 10m));
        Assert.True(cmf.IsInitialized);
        Check.Close(1m, cmf.Value);
    }

    [Fact]
    public void RefusesRawQuoteAndTrade()
    {
        var cmf = new ChaikinMoneyFlow();

        Assert.Throws<NotSupportedException>(() => cmf.UpdateRaw(1m));
        Assert.Throws<NotSupportedException>(() => cmf.Update(Make.Quote(1m, 2m)));
        Assert.Throws<NotSupportedException>(() => cmf.Update(Make.Trade(1m)));
    }

    [Fact]
    public void ResetClears()
    {
        var cmf = new ChaikinMoneyFlow(2);
        cmf.Update(Make.Bar(10m, 0m, 10m, 10m));
        cmf.Update(Make.Bar(10m, 0m, 10m, 10m));
        Assert.True(cmf.IsInitialized);
        Check.Close(1m, cmf.Value);

        cmf.Reset();

        Assert.False(cmf.IsInitialized);
        Assert.False(cmf.HasInputs);
        Check.Close(0m, cmf.Value);

        cmf.Update(Make.Bar(10m, 0m, 0m, 10m));
        Assert.False(cmf.IsInitialized);
        cmf.Update(Make.Bar(10m, 0m, 0m, 10m));
        Assert.True(cmf.IsInitialized);
        Check.Close(-1m, cmf.Value);
    }
}
