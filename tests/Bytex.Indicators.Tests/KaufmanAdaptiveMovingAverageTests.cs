using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// KAMA (Perry Kaufman): seeded with SMA(period); then
// ER = |price - price[period ago]| / sum |daily changes| over the period,
// SC = [ER * (2/3 - 2/31) + 2/31]^2, KAMA += SC * (price - KAMA).
// Expected values below were computed independently with decimal arithmetic.
public class KaufmanAdaptiveMovingAverageTests
{
    [Fact]
    public void Trend_values_match_an_independent_computation()
    {
        KaufmanAdaptiveMovingAverage kama = new(10);
        foreach (decimal v in new[] { 100m, 101m, 102m, 103m, 104m, 105m, 106m, 107m, 108m })
        {
            kama.UpdateRaw(v);
            Assert.False(kama.IsInitialized);
        }

        kama.UpdateRaw(109m);
        Assert.True(kama.IsInitialized);
        Check.Close(104.5m, kama.Value); // SMA seed

        kama.UpdateRaw(110m); // ER = 1 in a straight line
        Check.Close(1m, kama.EfficiencyRatio);
        Check.Close(106.9444444444444444444444444m, kama.Value);

        kama.UpdateRaw(111m);
        Check.Close(108.7469135802469135802469136m, kama.Value);

        kama.UpdateRaw(110m);
        Check.Close(109.1208024619987467330127368m, kama.Value);
    }

    [Fact]
    public void Flat_market_then_jump_moves_by_the_fast_constant()
    {
        KaufmanAdaptiveMovingAverage kama = new(10);
        for (int i = 0; i < 11; i++)
        {
            kama.UpdateRaw(50m);
        }

        Check.Close(50m, kama.Value);
        Check.Close(0m, kama.EfficiencyRatio);

        kama.UpdateRaw(60m); // ER = 1: SC = (2/3)^2 = 4/9
        Check.Close(54.44444444444444444444444444m, kama.Value);
    }

    [Fact]
    public void Noise_barely_moves_the_average()
    {
        KaufmanAdaptiveMovingAverage kama = new(10);
        foreach (decimal v in new[] { 100m, 90m, 100m, 90m, 100m, 90m, 100m, 90m, 100m, 90m })
        {
            kama.UpdateRaw(v);
        }

        Check.Close(95m, kama.Value);

        kama.UpdateRaw(100m); // ER = 0: SC = (2/31)^2, almost no movement
        Check.Close(0m, kama.EfficiencyRatio);
        Check.Close(95.02081165452653485952133195m, kama.Value);
    }

    [Fact]
    public void Reset_clears_state()
    {
        KaufmanAdaptiveMovingAverage kama = new(10);
        for (int i = 0; i < 15; i++)
        {
            kama.UpdateRaw(100m + i);
        }

        kama.Reset();
        Assert.False(kama.IsInitialized);
        Check.Close(0m, kama.Value);
        Check.Close(0m, kama.EfficiencyRatio);
    }

    [Fact]
    public void Period_below_two_is_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new KaufmanAdaptiveMovingAverage(1));
    }
}
