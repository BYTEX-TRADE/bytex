using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// KAMA (Kaufman, 1995) as specified for the indicator track:
//   ER = |close - close[lookback]| / sum(|close[i] - close[i-1]|) over the lookback (0 when the path length is 0)
//   SC = (ER * (fastSC - slowSC) + slowSC)^2, fastSC = 2 / (fast + 1), slowSC = 2 / (slow + 1)
//   KAMA = previous KAMA + SC * (close - previous KAMA)
// The seed is the mean of the first lookback inputs; the first adapted value arrives on input lookback + 1.
public class KaufmanAdaptiveMovingAverageTests
{
    [Fact]
    public void A_straight_move_has_efficiency_one_and_matches_the_specified_value()
    {
        // lookback 2, fast 2, slow 3: fastSC = 2/3, slowSC = 1/2.
        // Seed after 10, 10 is 10. On 14: change 4, path 0 + 4 = 4, ER = 1.
        // SC = (1 * (2/3 - 1/2) + 1/2)^2 = (2/3)^2 = 4/9. KAMA = 10 + 4/9 * 4 = 10 + 16/9.
        KaufmanAdaptiveMovingAverage kama = new(lookback: 2, fastPeriod: 2, slowPeriod: 3);
        foreach (decimal price in new[] { 10m, 10m, 14m })
        {
            kama.UpdateRaw(price);
        }

        Assert.Equal(1m, kama.EfficiencyRatio);
        Assert.Equal(10m + 16m / 9m, kama.Value);
        Assert.True(kama.IsInitialized);
    }

    [Fact]
    public void A_round_trip_has_efficiency_zero_and_matches_the_specified_value()
    {
        // Seed after 10, 12 is 11. On 10: change |10 - 10| = 0, path 2 + 2 = 4, ER = 0.
        // SC = (1/2)^2 = 1/4. KAMA = 11 + 1/4 * (10 - 11) = 10.75.
        KaufmanAdaptiveMovingAverage kama = new(lookback: 2, fastPeriod: 2, slowPeriod: 3);
        foreach (decimal price in new[] { 10m, 12m, 10m })
        {
            kama.UpdateRaw(price);
        }

        Assert.Equal(0m, kama.EfficiencyRatio);
        Assert.Equal(10.75m, kama.Value);
    }

    [Fact]
    public void A_zero_length_path_has_efficiency_zero()
    {
        KaufmanAdaptiveMovingAverage kama = new(lookback: 3, fastPeriod: 2, slowPeriod: 30);
        foreach (decimal price in new[] { 5m, 5m, 5m, 5m, 5m })
        {
            kama.UpdateRaw(price);
        }

        Assert.Equal(0m, kama.EfficiencyRatio);
        Assert.Equal(5m, kama.Value);
    }

    [Fact]
    public void The_seed_is_the_mean_of_the_first_window_and_initialization_waits_for_one_more_input()
    {
        KaufmanAdaptiveMovingAverage kama = new(lookback: 3);
        kama.UpdateRaw(3m);
        Assert.True(kama.HasInputs);
        kama.UpdateRaw(6m);
        Assert.False(kama.IsInitialized);
        kama.UpdateRaw(9m);
        Assert.Equal(6m, kama.Value);
        Assert.False(kama.IsInitialized);
        kama.UpdateRaw(12m);
        Assert.True(kama.IsInitialized);
        Assert.Equal(4, kama.Count);
    }

    [Theory]
    [InlineData(2, 2, 3)]
    [InlineData(10, 2, 30)]
    [InlineData(5, 3, 20)]
    public void Values_match_an_independent_reference_on_a_long_series(int lookback, int fast, int slow)
    {
        decimal[] closes = Series.Closes;
        decimal[] want = ReferenceKama(closes, lookback, fast, slow);
        KaufmanAdaptiveMovingAverage kama = new(lookback, fast, slow);

        for (int i = 0; i < closes.Length; i++)
        {
            kama.UpdateRaw(closes[i]);
            if (i + 1 >= lookback)
            {
                Check.Close(want[i], kama.Value, because: $"index {i}");
            }
        }
    }

    [Fact]
    public void Reset_returns_the_indicator_to_its_fresh_state()
    {
        KaufmanAdaptiveMovingAverage kama = new(lookback: 2, fastPeriod: 2, slowPeriod: 3);
        foreach (decimal price in new[] { 10m, 12m, 10m, 11m })
        {
            kama.UpdateRaw(price);
        }

        kama.Reset();

        Assert.False(kama.HasInputs);
        Assert.False(kama.IsInitialized);
        Assert.Equal(0, kama.Count);
        Assert.Equal(0m, kama.Value);
        Assert.Equal(0m, kama.EfficiencyRatio);

        foreach (decimal price in new[] { 10m, 10m, 14m })
        {
            kama.UpdateRaw(price);
        }

        Assert.Equal(10m + 16m / 9m, kama.Value);
    }

    [Theory]
    [InlineData(0, 2, 30)]
    [InlineData(10, 0, 30)]
    [InlineData(10, 2, 0)]
    [InlineData(-1, 2, 30)]
    public void A_period_below_one_is_refused(int lookback, int fast, int slow)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new KaufmanAdaptiveMovingAverage(lookback, fast, slow));
    }

    [Fact]
    public void The_conventional_defaults_are_ten_two_and_thirty()
    {
        KaufmanAdaptiveMovingAverage kama = new();
        Assert.Equal(10, kama.Lookback);
        Assert.Equal(2, kama.FastPeriod);
        Assert.Equal(30, kama.SlowPeriod);
        Assert.Equal("KAMA(10)", kama.Name);
    }

    // Independent decimal reference written directly from the definition, with a naive window (no rolling buffer).
    private static decimal[] ReferenceKama(decimal[] prices, int lookback, int fast, int slow)
    {
        decimal[] p = prices;
        decimal[] result = new decimal[p.Length];
        decimal fastSc = 2m / (fast + 1);
        decimal slowSc = 2m / (slow + 1);
        decimal kama = 0m;
        for (int i = 0; i < p.Length; i++)
        {
            if (i + 1 < lookback)
            {
                continue;
            }

            if (i + 1 == lookback)
            {
                kama = p.Take(lookback).Sum() / lookback;
                result[i] = kama;
                continue;
            }

            decimal change = Math.Abs(p[i] - p[i - lookback]);
            decimal path = 0m;
            for (int j = i - lookback + 1; j <= i; j++)
            {
                path += Math.Abs(p[j] - p[j - 1]);
            }

            decimal er = path == 0m ? 0m : change / path;
            decimal scRaw = er * (fastSc - slowSc) + slowSc;
            decimal sc = scRaw * scRaw;
            kama += sc * (p[i] - kama);
            result[i] = kama;
        }

        return result;
    }
}
