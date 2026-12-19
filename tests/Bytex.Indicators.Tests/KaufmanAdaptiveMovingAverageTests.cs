using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// KAMA (Kaufman, 1995): efficiency = |net change| / sum |changes| over the lookback, the smoothing
// constant interpolates between the slow and fast EMA constants by that ratio and is squared, and the
// recursion is seeded with the mean of the first window. The seed is not a KAMA value, so the first
// initialized input is the (period + 1)-th.
public class KaufmanAdaptiveMovingAverageTests
{
    [Fact]
    public void A_straight_move_has_efficiency_one_and_uses_the_fast_constant()
    {
        // Lookback 2, fast 2, slow 3: seed = mean(10, 10) = 10. The move to 14 travels the whole path,
        // so efficiency is 4 / 4 = 1, the interpolated constant is the fast 2/3, squared is 4/9, and
        // KAMA = 10 + (4/9) * (14 - 10) = 10 + 16/9.
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 2, slowPeriod: 3);

        kama.UpdateRaw(10m);
        kama.UpdateRaw(10m);
        Assert.False(kama.IsInitialized);
        Assert.Equal(10m, kama.Value); // the seed, reported but not yet an adaptive average

        kama.UpdateRaw(14m);

        Assert.True(kama.IsInitialized);
        Assert.Equal(1m, kama.EfficiencyRatio);
        Check.Close(10m + 16m / 9m, kama.Value);
    }

    [Fact]
    public void A_round_trip_has_efficiency_zero_and_uses_the_slow_constant()
    {
        // Lookback 2, fast 2, slow 3: seed = mean(10, 12) = 11. Price returns to 10, so the net change
        // is 0 over a path of 4, efficiency is 0, the constant is the slow 2/4 = 1/2, squared is 1/4,
        // and KAMA = 11 + (1/4) * (10 - 11) = 10.75.
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 2, slowPeriod: 3);

        kama.UpdateRaw(10m);
        kama.UpdateRaw(12m);
        kama.UpdateRaw(10m);

        Assert.True(kama.IsInitialized);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Assert.Equal(10.75m, kama.Value);
    }

    [Fact]
    public void A_price_that_never_moves_has_efficiency_zero_and_holds_still()
    {
        // The path is zero long, which has no direction: efficiency is defined as 0 rather than a
        // division by nothing, and the average stays on the price it was seeded with.
        KaufmanAdaptiveMovingAverage kama = new(period: 3, fastPeriod: 2, slowPeriod: 30);

        for (int i = 0; i < 10; i++)
        {
            kama.UpdateRaw(42m);
        }

        Assert.True(kama.IsInitialized);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Assert.Equal(42m, kama.Value);
    }

    [Theory]
    [InlineData(2, 2, 3)]
    [InlineData(10, 2, 30)]
    [InlineData(6, 3, 7)]
    public void Values_match_the_naive_reference_on_a_long_series(int period, int fastPeriod, int slowPeriod)
    {
        decimal[] closes = Series.Closes;
        decimal?[] want = Reference.Kama(closes, period, fastPeriod, slowPeriod);
        KaufmanAdaptiveMovingAverage kama = new(period, fastPeriod, slowPeriod);

        for (int i = 0; i < closes.Length; i++)
        {
            kama.UpdateRaw(closes[i]);
            if (want[i] is decimal expected)
            {
                Assert.True(kama.IsInitialized, $"index {i}");
                Check.Close(expected, kama.Value, because: $"index {i}");
                Assert.InRange(kama.EfficiencyRatio, 0m, 1m);
            }
            else
            {
                Assert.False(kama.IsInitialized, $"index {i}");
            }
        }
    }

    [Fact]
    public void It_becomes_initialized_on_the_input_after_the_seed_window()
    {
        KaufmanAdaptiveMovingAverage kama = new(period: 4, fastPeriod: 2, slowPeriod: 30);

        for (int i = 1; i <= 4; i++)
        {
            kama.UpdateRaw(100m + i);
            Assert.True(kama.HasInputs);
            Assert.False(kama.IsInitialized, $"after {i} inputs");
        }

        kama.UpdateRaw(105m);
        Assert.True(kama.IsInitialized);
        Assert.Equal(5, kama.Count);
    }

    [Theory]
    [InlineData(0, 2, 30)]
    [InlineData(-1, 2, 30)]
    [InlineData(10, 0, 30)]
    [InlineData(10, 2, 0)]
    [InlineData(10, 30, 30)]
    [InlineData(10, 31, 30)]
    public void Periods_that_cannot_define_the_average_are_rejected(int period, int fastPeriod, int slowPeriod)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new KaufmanAdaptiveMovingAverage(period, fastPeriod, slowPeriod));
    }

    [Fact]
    public void Reset_clears_the_seed_and_the_window()
    {
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 2, slowPeriod: 3);
        kama.UpdateRaw(900m);
        kama.UpdateRaw(100m);
        kama.UpdateRaw(500m);

        kama.Reset();

        Assert.False(kama.HasInputs);
        Assert.False(kama.IsInitialized);
        Assert.Equal(0m, kama.Value);
        Assert.Equal(0m, kama.EfficiencyRatio);

        // A replay of the hand-computed case must land on the same value as a fresh instance.
        kama.UpdateRaw(10m);
        kama.UpdateRaw(10m);
        kama.UpdateRaw(14m);
        Check.Close(10m + 16m / 9m, kama.Value);
    }
}
