using Bytex.Core.Model;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Kaufman's adaptive moving average (Kaufman, 1995):
//   ER = |x[t] - x[t - N]| / sum_{k=t-N+1..t} |x[k] - x[k - 1]|  (0 when the path sum is 0)
//   SC = (ER * (fastAlpha - slowAlpha) + slowAlpha)^2
//   KAMA[t] = KAMA[t - 1] + SC * (x[t] - KAMA[t - 1])
// Seeded with the simple mean of the first N observations; the first adaptive reading is on input N + 1.
public class KaufmanAdaptiveMovingAverageTests
{
    [Fact]
    public void Straight_trend_has_efficiency_one_and_matches_hand_derived_fraction()
    {
        // Lookback N = 2, fast = 2 (fastAlpha = 2/3), slow = 3 (slowAlpha = 1/2).
        // Inputs: 10, 10, 14
        //   After 2 inputs: seed = mean(10, 10) = 10, not yet initialized.
        //   On input 3 (14): net = |14 - 10| = 4, path = |10 - 10| + |14 - 10| = 4 -> ER = 1.
        //   SC = (1 * (2/3 - 1/2) + 1/2)^2 = (2/3)^2 = 4/9.
        //   KAMA = 10 + (4/9) * (14 - 10) = 10 + 16/9.
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 2, slowPeriod: 3);

        kama.UpdateRaw(10m);
        Assert.True(kama.HasInputs);
        Assert.False(kama.IsInitialized);

        kama.UpdateRaw(10m);
        Assert.False(kama.IsInitialized);

        kama.UpdateRaw(14m);
        Assert.True(kama.IsInitialized);
        Assert.Equal(1m, kama.EfficiencyRatio);
        Check.Close(10m + 16m / 9m, kama.Value);
    }

    [Fact]
    public void Round_trip_chop_has_efficiency_zero_and_matches_exact_hand_value()
    {
        // Lookback N = 2, fast = 2 (fastAlpha = 2/3), slow = 3 (slowAlpha = 1/2).
        // Inputs: 10, 12, 10
        //   After 2 inputs: seed = mean(10, 12) = 11.
        //   On input 3 (10): net = |10 - 10| = 0, path = |12 - 10| + |10 - 12| = 4 -> ER = 0.
        //   SC = (0 * (2/3 - 1/2) + 1/2)^2 = (1/2)^2 = 1/4 = 0.25.
        //   KAMA = 11 + 0.25 * (10 - 11) = 10.75.
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 2, slowPeriod: 3);

        kama.UpdateRaw(10m);
        kama.UpdateRaw(12m);
        kama.UpdateRaw(10m);

        Assert.True(kama.IsInitialized);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Assert.Equal(10.75m, kama.Value);
    }

    [Fact]
    public void Multi_step_hand_computed_table_matches_every_bar()
    {
        // Lookback N = 2, fast = 1 (fastAlpha = 1), slow = 3 (slowAlpha = 1/2).
        // Inputs: [10, 14, 18, 14, 14]
        //   Seed after [10, 14] = 12.
        //   Bar 3 (18): net = |18 - 10| = 8, path = 4 + 4 = 8 -> ER = 1, SC = 1^2 = 1 -> KAMA = 12 + 1 * (18 - 12) = 18.
        //   Bar 4 (14): net = |14 - 14| = 0, path = 4 + 4 = 8 -> ER = 0, SC = (1/2)^2 = 1/4 -> KAMA = 18 + 0.25 * (14 - 18) = 17.
        //   Bar 5 (14): net = |14 - 18| = 4, path = 4 + 0 = 4 -> ER = 1, SC = 1^2 = 1 -> KAMA = 17 + 1 * (14 - 17) = 14.
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 1, slowPeriod: 3);

        kama.UpdateRaw(10m);
        kama.UpdateRaw(14m);
        Assert.False(kama.IsInitialized);

        kama.UpdateRaw(18m);
        Assert.Equal(1m, kama.EfficiencyRatio);
        Assert.Equal(18m, kama.Value);

        kama.UpdateRaw(14m);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Assert.Equal(17m, kama.Value);

        kama.UpdateRaw(14m);
        Assert.Equal(1m, kama.EfficiencyRatio);
        Assert.Equal(14m, kama.Value);
    }

    [Fact]
    public void A_flat_zero_length_price_path_yields_efficiency_zero_without_error()
    {
        KaufmanAdaptiveMovingAverage kama = new(period: 3, fastPeriod: 2, slowPeriod: 10);

        for (int i = 0; i < 6; i++)
        {
            kama.UpdateRaw(42.5m);
        }

        Assert.True(kama.IsInitialized);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Assert.Equal(42.5m, kama.Value);
    }

    [Theory]
    [InlineData(1, 2, 10)]
    [InlineData(2, 2, 3)]
    [InlineData(5, 2, 20)]
    [InlineData(10, 2, 30)]
    [InlineData(14, 3, 25)]
    public void Values_match_the_naive_reference_on_a_long_series(int period, int fastPeriod, int slowPeriod)
    {
        decimal[] closes = Series.Closes;
        (decimal?[] wantValues, decimal?[] wantEfficiency) = Reference.Kama(closes, period, fastPeriod, slowPeriod);
        KaufmanAdaptiveMovingAverage kama = new(period, fastPeriod, slowPeriod);

        for (int i = 0; i < closes.Length; i++)
        {
            kama.UpdateRaw(closes[i]);
            if (wantValues[i] is { } expectedValue)
            {
                Assert.True(kama.IsInitialized, $"index {i}");
                Check.Close(expectedValue, kama.Value, because: $"value at index {i}");
                Check.Close(wantEfficiency[i]!.Value, kama.EfficiencyRatio, because: $"efficiency at index {i}");
            }
            else
            {
                Assert.False(kama.IsInitialized, $"should not be initialized at index {i}");
            }
        }
    }

    [Fact]
    public void It_adapts_quickly_in_a_steady_trend_and_stays_calm_in_sideways_chop()
    {
        // In a steady upward ramp (ER = 1), KAMA's smoothing constant is fastAlpha^2, so it tracks closer to price
        // than a plain slow EMA. In alternating chop around 100 (ER = 0), its smoothing constant drops to slowAlpha^2,
        // so its excursions stay smaller than a plain fast EMA.
        KaufmanAdaptiveMovingAverage trendingKama = new(period: 10, fastPeriod: 2, slowPeriod: 30);
        ExponentialMovingAverage slowEma = new(30);
        for (int i = 1; i <= 80; i++)
        {
            trendingKama.UpdateRaw(100m + i);
            slowEma.UpdateRaw(100m + i);
        }

        Assert.Equal(1m, trendingKama.EfficiencyRatio);
        Assert.True(Math.Abs(180m - trendingKama.Value) < Math.Abs(180m - slowEma.Value));

        KaufmanAdaptiveMovingAverage choppyKama = new(period: 10, fastPeriod: 2, slowPeriod: 30);
        ExponentialMovingAverage fastEma = new(2);
        decimal maxKamaDrift = 0m;
        decimal maxFastDrift = 0m;
        for (int i = 0; i < 60; i++)
        {
            decimal price = i % 2 == 0 ? 105m : 95m;
            choppyKama.UpdateRaw(price);
            fastEma.UpdateRaw(price);
            if (choppyKama.IsInitialized)
            {
                maxKamaDrift = Math.Max(maxKamaDrift, Math.Abs(choppyKama.Value - 100m));
                maxFastDrift = Math.Max(maxFastDrift, Math.Abs(fastEma.Value - 100m));
            }
        }

        Assert.Equal(0m, choppyKama.EfficiencyRatio);
        Assert.True(maxKamaDrift < maxFastDrift / 10m, $"KAMA drift {maxKamaDrift} vs fast EMA drift {maxFastDrift}");
    }

    [Fact]
    public void Quote_updates_honor_configured_price_type()
    {
        KaufmanAdaptiveMovingAverage bidKama = new(period: 2, fastPeriod: 2, slowPeriod: 3, priceType: PriceType.Bid);
        bidKama.Update(Make.Quote(bid: 10m, ask: 20m));
        bidKama.Update(Make.Quote(bid: 12m, ask: 22m));
        bidKama.Update(Make.Quote(bid: 10m, ask: 20m));

        Assert.True(bidKama.IsInitialized);
        Assert.Equal(10.75m, bidKama.Value);
    }

    [Theory]
    [InlineData(0, 2, 30)]
    [InlineData(-1, 2, 30)]
    [InlineData(10, 0, 30)]
    [InlineData(10, -2, 30)]
    [InlineData(10, 2, 0)]
    [InlineData(10, 2, -5)]
    public void Any_period_below_one_is_rejected(int period, int fastPeriod, int slowPeriod)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new KaufmanAdaptiveMovingAverage(period, fastPeriod, slowPeriod));
    }

    [Fact]
    public void Reset_clears_seed_windows_and_reproduces_first_run_exactly()
    {
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 2, slowPeriod: 3);
        kama.UpdateRaw(500m);
        kama.UpdateRaw(700m);
        kama.UpdateRaw(900m);

        kama.Reset();

        Assert.False(kama.HasInputs);
        Assert.False(kama.IsInitialized);
        Assert.Equal(0m, kama.Value);
        Assert.Equal(0m, kama.EfficiencyRatio);

        kama.UpdateRaw(10m);
        kama.UpdateRaw(12m);
        kama.UpdateRaw(10m);

        Assert.True(kama.IsInitialized);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Assert.Equal(10.75m, kama.Value);
    }
}
