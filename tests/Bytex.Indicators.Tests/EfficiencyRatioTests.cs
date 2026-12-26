namespace Bytex.Indicators.Tests;

public sealed class EfficiencyRatioTests
{
    private static EfficiencyRatio Feed(EfficiencyRatio indicator, params decimal[] values)
    {
        foreach (decimal value in values)
        {
            indicator.UpdateRaw(value);
        }

        return indicator;
    }

    [Fact]
    public void MonotonicMoveReadsOne()
    {
        EfficiencyRatio indicator = Feed(new EfficiencyRatio(period: 3), 10m, 12m, 15m, 19m);
        Assert.True(indicator.IsInitialized);
        Assert.Equal(1m, indicator.Value);
    }

    [Fact]
    public void FlatWindowReadsZero()
    {
        EfficiencyRatio indicator = Feed(new EfficiencyRatio(period: 2), 100m, 100m, 100m);
        Assert.True(indicator.IsInitialized);
        Assert.Equal(0m, indicator.Value);
    }

    [Fact]
    public void RoundTripReadsZero()
    {
        EfficiencyRatio indicator = Feed(new EfficiencyRatio(period: 2), 100m, 110m, 100m);
        Assert.Equal(0m, indicator.Value);
    }

    [Fact]
    public void ChoppyMoveIsNetChangeOverTotalMovement()
    {
        // Net +2 over movement 4 + 2 = 6.
        EfficiencyRatio indicator = Feed(new EfficiencyRatio(period: 2), 100m, 104m, 102m);
        Assert.Equal(2m / 6m, indicator.Value);
    }

    [Fact]
    public void WindowSlidesForward()
    {
        // First window 10,12,11,14: net 4 over 2+1+3=6. Next 12,11,14,13: net 1 over 1+3+1=5.
        var indicator = new EfficiencyRatio(period: 3);
        Feed(indicator, 10m, 12m, 11m, 14m);
        Assert.Equal(4m / 6m, indicator.Value);
        indicator.UpdateRaw(13m);
        Assert.Equal(0.2m, indicator.Value);
    }

    [Fact]
    public void NotInitializedUntilPeriodPlusOneInputs()
    {
        var indicator = new EfficiencyRatio(period: 3);
        Feed(indicator, 10m, 11m, 12m);
        Assert.False(indicator.IsInitialized);
        Assert.Equal(0m, indicator.Value);
        indicator.UpdateRaw(13m);
        Assert.True(indicator.IsInitialized);
    }

    [Fact]
    public void ResetClearsState()
    {
        EfficiencyRatio indicator = Feed(new EfficiencyRatio(period: 2), 100m, 101m, 102m);
        indicator.Reset();
        Assert.False(indicator.IsInitialized);
        Assert.Equal(0m, indicator.Value);
        Feed(indicator, 50m, 51m);
        Assert.False(indicator.IsInitialized);
    }

    [Fact]
    public void RejectsNonPositivePeriod()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new EfficiencyRatio(period: 0));
    }
}
