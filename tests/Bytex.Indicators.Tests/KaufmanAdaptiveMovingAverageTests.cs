using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// KAMA (Perry Kaufman): ER = |x - x[period ago]| / sum of |one-bar changes| over the period,
// SC = [ER * (2/3 - 2/31) + 2/31]^2, KAMA += SC * (x - KAMA), seeded with the SMA of the first
// period so the first value exists on input period + 1.
public class KaufmanAdaptiveMovingAverageTests
{
    [Fact]
    public void On_a_straight_trend_it_matches_a_hand_computed_table()
    {
        // Period 3, inputs 10 11 12 13 14: every bar moves the same way, so ER = 3/3 = 1 and
        // SC = (2/3)^2 = 4/9. Seed = SMA(10, 11, 12) = 11.
        // Input 13: 11 + 4/9 * 2 = 107/9. Input 14: 107/9 + 4/9 * (14 - 107/9) = 1039/81.
        KaufmanAdaptiveMovingAverage kama = new(3);
        foreach (decimal v in new[] { 10m, 11m, 12m })
        {
            kama.UpdateRaw(v);
            Assert.False(kama.IsInitialized);
        }

        kama.UpdateRaw(13m);
        Assert.True(kama.IsInitialized);
        Assert.Equal(1m, kama.EfficiencyRatio);
        Check.Close(107m / 9m, kama.Value);

        kama.UpdateRaw(14m);
        Check.Close(1039m / 81m, kama.Value);
    }

    [Fact]
    public void In_noise_the_efficiency_ratio_shrinks_the_step()
    {
        // Period 3, inputs 10 12 10 12: net move 2 against 2 + 2 + 2 travelled, so ER = 1/3.
        // SC = [1/3 * (2/3 - 2/31) + 2/31]^2 = (74/279)^2, seed = SMA(10, 12, 10) = 32/3,
        // KAMA = 32/3 + (74/279)^2 * (12 - 32/3) = 2512816/233523, barely off the seed.
        KaufmanAdaptiveMovingAverage kama = new(3);
        foreach (decimal v in new[] { 10m, 12m, 10m, 12m })
        {
            kama.UpdateRaw(v);
        }

        Check.Close(1m / 3m, kama.EfficiencyRatio);
        Check.Close(2512816m / 233523m, kama.Value);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(10)]
    [InlineData(14)]
    public void From_the_first_value_on_it_matches_the_naive_reference(int period)
    {
        decimal[] closes = Series.Closes;
        decimal?[] want = Reference.Kama(closes, period);
        KaufmanAdaptiveMovingAverage kama = new(period);
        int compared = 0;

        for (int i = 0; i < closes.Length; i++)
        {
            kama.UpdateRaw(closes[i]);
            Assert.Equal(want[i].HasValue, kama.IsInitialized);
            if (want[i] is { } expected)
            {
                Check.Close(expected, kama.Value, because: $"index {i}");
                compared++;
            }
        }

        Assert.Equal(closes.Length - period, compared);
    }

    [Fact]
    public void A_period_of_one_is_the_fast_constant_applied_to_every_move()
    {
        // One change is the whole window, so ER = 1 whenever price moves and SC = 4/9.
        // Seed = the first input: 10 + 4/9 * (14 - 10) = 106/9.
        KaufmanAdaptiveMovingAverage kama = new(1);
        kama.UpdateRaw(10m);
        Assert.False(kama.IsInitialized);

        kama.UpdateRaw(14m);
        Assert.True(kama.IsInitialized);
        Check.Close(106m / 9m, kama.Value);
    }

    [Fact]
    public void A_flat_market_reads_zero_efficiency_and_stays_on_the_price()
    {
        KaufmanAdaptiveMovingAverage kama = new(3);
        for (int i = 0; i < 10; i++)
        {
            kama.UpdateRaw(50m);
        }

        Assert.True(kama.IsInitialized);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Assert.Equal(50m, kama.Value);
    }

    [Fact]
    public void It_stays_within_the_range_of_the_prices_it_has_seen()
    {
        // Each step is a convex combination of the previous value and the new price, and the seed
        // is an average of seen prices, so the value can never leave their range.
        KaufmanAdaptiveMovingAverage kama = new(10);
        decimal low = decimal.MaxValue;
        decimal high = decimal.MinValue;
        foreach (decimal close in Series.Closes)
        {
            kama.UpdateRaw(close);
            low = Math.Min(low, close);
            high = Math.Max(high, close);
            Assert.InRange(kama.EfficiencyRatio, 0m, 1m);
            if (kama.IsInitialized)
            {
                Assert.InRange(kama.Value, low, high);
            }
        }
    }

    [Fact]
    public void With_custom_fast_and_slow_periods_it_matches_the_starter_issue_examples()
    {
        // Lookback 2, fast period 2, slow period 3, so the constants are 2/3 and 1/2.
        // Prices 10, 10, 14: efficiency 4/4 = 1, seed SMA(10, 10) = 10,
        // KAMA = 10 + (2/3)^2 * (14 - 10) = 10 + 16/9.
        KaufmanAdaptiveMovingAverage trending = new(2, fastPeriod: 2, slowPeriod: 3);
        foreach (decimal v in new[] { 10m, 10m, 14m })
        {
            trending.UpdateRaw(v);
        }

        Assert.Equal(1m, trending.EfficiencyRatio);
        Check.Close(10m + 16m / 9m, trending.Value);

        // A fresh instance receiving 10, 12, 10: efficiency 0/4 = 0, seed SMA(10, 12) = 11,
        // KAMA = 11 + (1/2)^2 * (10 - 11) = 10.75.
        KaufmanAdaptiveMovingAverage roundTrip = new(2, fastPeriod: 2, slowPeriod: 3);
        foreach (decimal v in new[] { 10m, 12m, 10m })
        {
            roundTrip.UpdateRaw(v);
        }

        Assert.Equal(0m, roundTrip.EfficiencyRatio);
        Check.Close(10.75m, roundTrip.Value);
    }

    [Theory]
    [InlineData(0, 30)]
    [InlineData(30, 2)]
    public void An_invalid_fast_or_slow_period_is_rejected(int fastPeriod, int slowPeriod)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new KaufmanAdaptiveMovingAverage(10, fastPeriod: fastPeriod, slowPeriod: slowPeriod));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-4)]
    public void A_period_below_one_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new KaufmanAdaptiveMovingAverage(period));
    }

    [Fact]
    public void Reset_clears_the_windows_and_the_ratio()
    {
        KaufmanAdaptiveMovingAverage kama = new(3);
        for (int i = 0; i < 10; i++)
        {
            kama.UpdateRaw(1000m + i);
        }

        kama.Reset();

        Assert.False(kama.HasInputs);
        Assert.False(kama.IsInitialized);
        Assert.Equal(0m, kama.Value);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Assert.Equal(0, kama.Count);

        foreach (decimal v in new[] { 10m, 11m, 12m, 13m })
        {
            kama.UpdateRaw(v);
        }

        Check.Close(107m / 9m, kama.Value);
    }
}
