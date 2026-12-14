using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// KAMA (Kaufman, 1995): efficiency ratio ER = |net change| / summed |bar-to-bar changes| over the lookback,
// smoothing constant SC = (ER * (fastAlpha - slowAlpha) + slowAlpha)^2, KAMA += SC * (price - KAMA).
// The seed is the mean of the first window, so the first adaptive value lands on input period + 1.
// Every expectation below was computed by hand / with exact fractions, not read off the implementation.
public class KaufmanAdaptiveMovingAverageTests
{
    [Fact]
    public void A_clean_trend_has_efficiency_one_and_uses_the_fast_constant()
    {
        // Lookback 2, fast 2 (alpha 2/3), slow 3 (alpha 1/2). Prices 10, 10, 14:
        // seed = mean(10, 10) = 10; net = |14 - 10| = 4, path = 0 + 4 = 4, ER = 1;
        // SC = (2/3)^2 = 4/9; KAMA = 10 + 4/9 * 4 = 10 + 16/9.
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 2, slowPeriod: 3);

        kama.UpdateRaw(10m);
        kama.UpdateRaw(10m);
        Assert.False(kama.IsInitialized);
        Assert.Equal(10m, kama.Value);

        kama.UpdateRaw(14m);
        Assert.True(kama.IsInitialized);
        Assert.Equal(1m, kama.EfficiencyRatio);
        Check.Close(10m + 16m / 9m, kama.Value);
    }

    [Fact]
    public void A_round_trip_has_efficiency_zero_and_uses_the_slow_constant()
    {
        // Prices 10, 12, 10: seed = mean(10, 12) = 11; net = 0, path = 4, ER = 0;
        // SC = (1/2)^2 = 1/4; KAMA = 11 + 1/4 * (10 - 11) = 10.75.
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 2, slowPeriod: 3);

        kama.UpdateRaw(10m);
        kama.UpdateRaw(12m);
        kama.UpdateRaw(10m);

        Assert.Equal(0m, kama.EfficiencyRatio);
        Assert.Equal(10.75m, kama.Value);
    }

    [Fact]
    public void Values_match_an_exact_fraction_table()
    {
        // Period 3, fast 2 (alpha 2/3), slow 5 (alpha 1/3), prices 10, 11, 13, 12, 15, 14, 18.
        // Seed = 34/3. Then, with exact fractions:
        //   12: net 2, path 4, ER 1/2, SC (1/2)^2 = 1/4        -> 23/2
        //   15: net 4, path 6, ER 2/3, SC (5/9)^2 = 25/81      -> 1019/81
        //   14: net 1, path 7, ER 1/7, SC (8/21)^2 = 64/441    -> 1729/135
        //   18: net 6, path 8, ER 3/4, SC (7/12)^2 = 49/144    -> 56665/3888
        KaufmanAdaptiveMovingAverage kama = new(period: 3, fastPeriod: 2, slowPeriod: 5);
        decimal[] inputs = [10m, 11m, 13m, 12m, 15m, 14m, 18m];
        decimal[] want = [10m, 10.5m, 34m / 3m, 23m / 2m, 1019m / 81m, 1729m / 135m, 56665m / 3888m];

        for (int i = 0; i < inputs.Length; i++)
        {
            kama.UpdateRaw(inputs[i]);
            Check.Close(want[i], kama.Value, because: $"index {i}");
            Assert.Equal(i >= 3, kama.IsInitialized);
        }
    }

    [Fact]
    public void A_flat_path_reads_efficiency_zero_and_stays_put()
    {
        KaufmanAdaptiveMovingAverage kama = new(period: 3, fastPeriod: 2, slowPeriod: 5);

        for (int i = 0; i < 10; i++)
        {
            kama.UpdateRaw(42m);
        }

        Assert.True(kama.IsInitialized);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Assert.Equal(42m, kama.Value);
    }

    [Fact]
    public void It_tracks_a_trend_more_closely_than_the_slow_ema()
    {
        // On a straight ramp ER = 1, so KAMA smooths with the fast constant squared: (2/3)^2 = 4/9,
        // a steady-state lag of (1 - SC) / SC = 5/4 bars - far inside the slow EMA's 14.5.
        KaufmanAdaptiveMovingAverage kama = new();
        ExponentialMovingAverage slow = new(KaufmanAdaptiveMovingAverage.DefaultSlowPeriod);

        for (int i = 1; i <= 200; i++)
        {
            kama.UpdateRaw(i);
            slow.UpdateRaw(i);
        }

        Check.Close(1.25m, 200m - kama.Value, 0.000001m);
        Assert.True(200m - kama.Value < 200m - slow.Value);
    }

    [Fact]
    public void Reset_restores_the_seed_state()
    {
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 2, slowPeriod: 3);
        kama.UpdateRaw(10m);
        kama.UpdateRaw(12m);
        kama.UpdateRaw(10m);

        kama.Reset();

        Assert.False(kama.HasInputs);
        Assert.False(kama.IsInitialized);
        Assert.Equal(0, kama.Count);
        Assert.Equal(0m, kama.Value);
        Assert.Equal(0m, kama.EfficiencyRatio);

        kama.UpdateRaw(10m);
        kama.UpdateRaw(12m);
        kama.UpdateRaw(10m);
        Assert.Equal(10.75m, kama.Value);
    }

    [Theory]
    [InlineData(0, 2, 30)]
    [InlineData(10, 0, 30)]
    [InlineData(10, 2, 0)]
    [InlineData(-1, 2, 30)]
    public void Periods_below_one_are_refused(int period, int fastPeriod, int slowPeriod)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new KaufmanAdaptiveMovingAverage(period, fastPeriod, slowPeriod));
    }
}
