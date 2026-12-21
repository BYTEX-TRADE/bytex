namespace Bytex.Indicators.Tests;

public sealed class KaufmanAdaptiveMovingAverageTests
{
    [Fact]
    public void DefaultsMatchKaufmanClassicParameters()
    {
        var kama = new KaufmanAdaptiveMovingAverage();

        Assert.Equal(10, kama.Period);
        Assert.Equal(2, kama.FastPeriod);
        Assert.Equal(30, kama.SlowPeriod);
        Assert.Equal("KAMA(10)", kama.Name);
        Assert.Equal(PriceType.Last, kama.PriceType);
        Assert.False(kama.IsInitialized);
    }

    [Fact]
    public void WarmupNeedsPeriodPlusOnePrices()
    {
        var kama = new KaufmanAdaptiveMovingAverage(period: 2, fastPeriod: 3, slowPeriod: 7);
        kama.Update(10m);
        Assert.False(kama.IsInitialized);
        kama.Update(11m);
        Assert.False(kama.IsInitialized);
        Assert.Equal(2, kama.Count);

        kama.Update(12m);
        Assert.True(kama.IsInitialized);
        Assert.True(kama.HasInputs);
        Assert.Equal(3, kama.Count);
    }

    [Fact]
    public void CleanTrendHasEfficiencyRatioOne()
    {
        KaufmanAdaptiveMovingAverage kama = Feed(12m, 11m, 10m);

        // ER = |10 - 12| / (1 + 1) = 1; scaled = 0.5; SC = 0.25; seed is 12.
        Assert.Equal(1m, kama.EfficiencyRatio);
        Assert.Equal(0.5m, kama.FastSmoothingConstant);
        Assert.Equal(0.25m, kama.SmoothingConstant);
        Assert.Equal(11.5m, kama.Value);
    }

    [Fact]
    public void NoisyMarketSlowsTheSmoothingConstant()
    {
        KaufmanAdaptiveMovingAverage kama = Feed(10m, 13m, 12m);

        // ER = 2 / (1 + 3) = 0.5; scaled = 0.5 * (0.5 - 0.25) + 0.25 = 0.375.
        Assert.Equal(0.5m, kama.EfficiencyRatio);
        Assert.Equal(0.25m, kama.SlowSmoothingConstant);
        Assert.Equal(0.140625m, kama.SmoothingConstant);
        Assert.Equal(10.28125m, kama.Value);

        kama.Update(12m);

        // Window 13, 12, 12: ER = 1 and SC = 0.25 again.
        Assert.Equal(1m, kama.EfficiencyRatio);
        Assert.Equal(10.7109375m, kama.Value);
    }

    [Fact]
    public void FlatMarketHasZeroEfficiencyRatio()
    {
        KaufmanAdaptiveMovingAverage kama = Feed(10m, 10m, 10m, 10m);

        Assert.Equal(0m, kama.EfficiencyRatio);
        Assert.Equal(0.0625m, kama.SmoothingConstant);
        Assert.Equal(10m, kama.Value);
    }

    [Fact]
    public void ResetClearsStateAndRewarmsToTheSameValue()
    {
        KaufmanAdaptiveMovingAverage kama = Feed(10m, 13m, 12m);
        kama.Reset();
        Assert.False(kama.IsInitialized);
        Assert.False(kama.HasInputs);
        Assert.Equal(0, kama.Count);
        Assert.Equal(0m, kama.Value);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Assert.Equal(0m, kama.SmoothingConstant);

        foreach (decimal price in new[] { 10m, 13m, 12m })
        {
            kama.Update(price);
        }

        Assert.Equal(10.28125m, kama.Value);
    }

    [Theory]
    [InlineData(0, 2, 30)]
    [InlineData(10, 0, 30)]
    [InlineData(10, 2, 0)]
    [InlineData(10, 30, 30)]
    public void InvalidParametersThrow(int period, int fastPeriod, int slowPeriod)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new KaufmanAdaptiveMovingAverage(period, fastPeriod, slowPeriod));
    }

    // Fast 3 / slow 7 give exact constants: 2 / (3 + 1) = 0.5, 2 / (7 + 1) = 0.25.
    private static KaufmanAdaptiveMovingAverage Feed(params decimal[] prices)
    {
        var kama = new KaufmanAdaptiveMovingAverage(period: 2, fastPeriod: 3, slowPeriod: 7);
        foreach (decimal price in prices)
        {
            kama.Update(price);
        }

        return kama;
    }
}
