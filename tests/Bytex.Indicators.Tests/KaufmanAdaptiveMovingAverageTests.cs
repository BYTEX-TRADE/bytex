using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// KAMA (Kaufman, 1995): efficiency = |net change| / sum(|one-bar changes|) over the lookback;
// smoothing = (efficiency * (fast - slow) + slow)^2 with fast = 2/(fastPeriod+1), slow = 2/(slowPeriod+1).
// Seeded with the mean of the first window, so the first adaptive value is input period+1.
public class KaufmanAdaptiveMovingAverageTests
{
    [Fact]
    public void A_clean_trend_has_efficiency_one_and_uses_the_fast_constant_squared()
    {
        // Lookback 2, fast 2 (constant 2/3), slow 3 (constant 1/2). Prices 10, 10 seed the mean 10.
        // The move to 14 is all net change and no wasted path, so efficiency is 1, the smoothing
        // constant is (2/3)^2 = 4/9, and KAMA = 10 + 4/9 * (14 - 10) = 10 + 16/9.
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 2, slowPeriod: 3);

        kama.UpdateRaw(10m);
        kama.UpdateRaw(10m);
        Assert.False(kama.IsInitialized);
        Assert.Equal(10m, kama.Value);

        kama.UpdateRaw(14m);

        Assert.True(kama.IsInitialized);
        Assert.Equal(1m, kama.EfficiencyRatio);
        Assert.Equal(10m + 16m / 9m, kama.Value);
    }

    [Fact]
    public void A_round_trip_has_efficiency_zero_and_uses_the_slow_constant_squared()
    {
        // Prices 10, 12 seed the mean 11. Returning to 10 wastes the whole path: net change over
        // the lookback is 0 while the path is 4, so efficiency is 0, the smoothing constant is
        // (1/2)^2 = 1/4, and KAMA = 11 + 1/4 * (10 - 11) = 10.75.
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 2, slowPeriod: 3);

        kama.UpdateRaw(10m);
        kama.UpdateRaw(12m);
        kama.UpdateRaw(10m);

        Assert.True(kama.IsInitialized);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Assert.Equal(10.75m, kama.Value);
    }

    [Fact]
    public void A_flat_window_has_zero_efficiency_and_stays_at_the_price()
    {
        // Zero-length price path: efficiency is defined as 0 rather than 0/0, and with no gap
        // between price and the seeded mean the value cannot move anyway.
        KaufmanAdaptiveMovingAverage kama = new(period: 3, fastPeriod: 2, slowPeriod: 30);

        for (int i = 0; i < 6; i++)
        {
            kama.UpdateRaw(42m);
        }

        Assert.True(kama.IsInitialized);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Assert.Equal(42m, kama.Value);
    }

    [Fact]
    public void It_becomes_initialized_on_exactly_the_period_plus_one_input()
    {
        KaufmanAdaptiveMovingAverage kama = new(period: 4, fastPeriod: 2, slowPeriod: 30);

        for (int i = 1; i <= 4; i++)
        {
            kama.UpdateRaw(i);
            Assert.True(kama.HasInputs);
            Assert.False(kama.IsInitialized, $"after {i} inputs");
        }

        kama.UpdateRaw(5m);
        Assert.True(kama.IsInitialized);
        Assert.Equal(5, kama.Count);
        // A unit ramp is perfectly efficient, so the lag settles at (1 - sc) / sc with
        // sc = (2/3)^2 = 4/9 once the seed washes out; after one adaptive step from the seed
        // mean 2.5 the value is 2.5 + 4/9 * (5 - 2.5).
        Assert.Equal(1m, kama.EfficiencyRatio);
        Check.Close(2.5m + 4m / 9m * 2.5m, kama.Value); // exact formula; decimal rounding differs in the last digit
    }

    [Theory]
    [InlineData(0, 2, 30)]
    [InlineData(10, 0, 30)]
    [InlineData(10, 2, 0)]
    [InlineData(-1, 2, 30)]
    public void A_period_below_one_is_rejected(int period, int fastPeriod, int slowPeriod)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new KaufmanAdaptiveMovingAverage(period, fastPeriod, slowPeriod));
    }

    [Fact]
    public void Reset_clears_the_seed_window_and_efficiency()
    {
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 2, slowPeriod: 3);
        kama.UpdateRaw(10m);
        kama.UpdateRaw(10m);
        kama.UpdateRaw(14m);

        kama.Reset();

        Assert.False(kama.HasInputs);
        Assert.False(kama.IsInitialized);
        Assert.Equal(0m, kama.Value);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Assert.Equal(0, kama.Count);

        // Replaying the same inputs reproduces the same value, so no state survived the reset.
        kama.UpdateRaw(10m);
        kama.UpdateRaw(10m);
        kama.UpdateRaw(14m);
        Assert.Equal(10m + 16m / 9m, kama.Value);
    }
}
