using Bytex.Core.Model;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// KAMA convention from the issue spec: efficiency is |net change| over the sum of absolute changes
// across the lookback, the smoothing constant is the slow-to-fast EMA interpolation squared, and
// the seed is the mean of the first lookback prices - so the first adaptive value lands on input
// lookback + 1. A flat path has efficiency 0. Fast/slow constants are the EMA alphas 2 / (N + 1).
public class KaufmanAdaptiveMovingAverageTests
{
    [Fact]
    public void A_clean_trend_has_efficiency_one_and_uses_the_fast_constant_squared()
    {
        // lookback 2, fast 2 (alpha 2/3), slow 3 (alpha 1/2). Seed = mean(10, 10) = 10.
        // Efficiency = |14 - 10| / (|10 - 10| + |14 - 10|) = 1, smoothing = (2/3)^2 = 4/9,
        // value = 10 + 4/9 * (14 - 10) = 10 + 16/9.
        KaufmanAdaptiveMovingAverage kama = new(lookbackPeriod: 2, fastPeriod: 2, slowPeriod: 3);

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
    public void A_round_trip_has_efficiency_zero_and_uses_the_slow_constant_squared()
    {
        // Seed = mean(10, 12) = 11. Efficiency = |10 - 10| / (2 + 2) = 0,
        // smoothing = (1/2)^2 = 1/4, value = 11 + 1/4 * (10 - 11) = 10.75.
        KaufmanAdaptiveMovingAverage kama = new(lookbackPeriod: 2, fastPeriod: 2, slowPeriod: 3);

        kama.UpdateRaw(10m);
        kama.UpdateRaw(12m);
        kama.UpdateRaw(10m);

        Assert.True(kama.IsInitialized);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Assert.Equal(10.75m, kama.Value);
    }

    [Fact]
    public void It_keeps_adapting_after_the_first_value()
    {
        // Continuing 10, 10, 14 with another 14: window 10, 14, 14 still has efficiency 1,
        // smoothing 4/9, value = 106/9 + 4/9 * (14 - 106/9) = 1034/81.
        KaufmanAdaptiveMovingAverage kama = new(lookbackPeriod: 2, fastPeriod: 2, slowPeriod: 3);
        foreach (decimal price in new[] { 10m, 10m, 14m, 14m })
        {
            kama.UpdateRaw(price);
        }

        Check.Close(1034m / 81m, kama.Value);
    }

    [Fact]
    public void A_flat_series_has_zero_efficiency_and_stays_on_the_constant()
    {
        KaufmanAdaptiveMovingAverage kama = new(lookbackPeriod: 2, fastPeriod: 2, slowPeriod: 3);
        for (int i = 0; i < 10; i++)
        {
            kama.UpdateRaw(42.42m);
        }

        Assert.True(kama.IsInitialized);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Check.Close(42.42m, kama.Value);
    }

    [Fact]
    public void Warm_up_reports_the_running_mean_until_the_first_adaptive_value()
    {
        KaufmanAdaptiveMovingAverage kama = new(lookbackPeriod: 3, fastPeriod: 2, slowPeriod: 30);

        kama.UpdateRaw(10m);
        Assert.True(kama.HasInputs);
        Assert.False(kama.IsInitialized);
        Assert.Equal(10m, kama.Value);

        kama.UpdateRaw(20m);
        Assert.False(kama.IsInitialized);
        Assert.Equal(15m, kama.Value);

        kama.UpdateRaw(30m);
        Assert.False(kama.IsInitialized);
        Assert.Equal(20m, kama.Value); // the seed: mean of the first lookback prices

        kama.UpdateRaw(30m);
        Assert.True(kama.IsInitialized);
        Assert.Equal(4, kama.Count);
    }

    [Theory]
    [InlineData(2, 2, 3)]
    [InlineData(10, 2, 30)]
    [InlineData(5, 3, 6)]
    public void Values_match_a_naive_reference_on_a_long_series(int lookback, int fast, int slow)
    {
        decimal[] closes = Series.Closes;
        KaufmanAdaptiveMovingAverage kama = new(lookback, fast, slow);

        // 从零重算的朴素参考实现：种子、效率比、平方插值都按规格字面写，不复用被测代码的窗口逻辑。
        decimal fastConstant = 2m / (fast + 1);
        decimal slowConstant = 2m / (slow + 1);
        decimal reference = 0m;
        for (int i = 0; i < closes.Length; i++)
        {
            kama.UpdateRaw(closes[i]);
            if (i < lookback)
            {
                reference = closes.Take(i + 1).Average();
            }
            else
            {
                decimal path = 0m;
                for (int j = i - lookback + 1; j <= i; j++)
                {
                    path += Math.Abs(closes[j] - closes[j - 1]);
                }

                decimal efficiency = path == 0m ? 0m : Math.Abs(closes[i] - closes[i - lookback]) / path;
                decimal interpolated = efficiency * (fastConstant - slowConstant) + slowConstant;
                reference += interpolated * interpolated * (closes[i] - reference);
            }

            Check.Close(reference, kama.Value, because: $"index {i}");
        }
    }

    [Fact]
    public void On_a_trend_it_tracks_closer_than_on_noise_of_the_same_span()
    {
        KaufmanAdaptiveMovingAverage trending = new(lookbackPeriod: 10, fastPeriod: 2, slowPeriod: 30);
        KaufmanAdaptiveMovingAverage noisy = new(lookbackPeriod: 10, fastPeriod: 2, slowPeriod: 30);
        for (int i = 1; i <= 40; i++)
        {
            trending.UpdateRaw(i);
            noisy.UpdateRaw(i % 2 == 0 ? 40m : 1m);
        }

        Assert.Equal(1m, trending.EfficiencyRatio);
        Assert.True(trending.Value > 35m, $"trending value {trending.Value}");
        Assert.True(noisy.EfficiencyRatio < 0.1m, $"noisy efficiency {noisy.EfficiencyRatio}");
    }

    [Theory]
    [InlineData(0, 2, 30, "lookbackPeriod")]
    [InlineData(-1, 2, 30, "lookbackPeriod")]
    [InlineData(10, 0, 30, "fastPeriod")]
    [InlineData(10, 2, 0, "slowPeriod")]
    [InlineData(10, 2, -3, "slowPeriod")]
    [InlineData(int.MaxValue, 2, 30, "lookbackPeriod")]
    public void A_period_below_one_is_rejected_under_its_own_name(int lookback, int fast, int slow, string paramName)
    {
        Assert.Equal(paramName,
            Assert.Throws<ArgumentOutOfRangeException>(() => new KaufmanAdaptiveMovingAverage(lookback, fast, slow)).ParamName);
    }

    [Fact]
    public void Quotes_contribute_the_configured_side()
    {
        KaufmanAdaptiveMovingAverage kama = new(lookbackPeriod: 2, fastPeriod: 2, slowPeriod: 3, priceType: PriceType.Ask);

        kama.Update(Make.Quote(bid: 10m, ask: 10m));
        kama.Update(Make.Quote(bid: 10m, ask: 10m));
        kama.Update(Make.Quote(bid: 10m, ask: 14m));

        Check.Close(10m + 16m / 9m, kama.Value);
    }

    [Fact]
    public void The_factory_creates_it_under_KAMA_with_defaults_and_parameters()
    {
        BuiltinIndicatorFactory factory = new();

        Assert.Equal("KAMA(10,2,30)", factory.Create("KAMA", new Dictionary<string, string>()).Name);
        Assert.Equal("KAMA(2,2,3)", factory.Create("kama", new Dictionary<string, string>
        {
            ["period"] = "2",
            ["fast"] = "2",
            ["slow"] = "3",
        }).Name);
    }

    [Fact]
    public void Reset_makes_the_next_inputs_a_fresh_seed()
    {
        KaufmanAdaptiveMovingAverage kama = new(lookbackPeriod: 2, fastPeriod: 2, slowPeriod: 3);
        kama.UpdateRaw(1000m);
        kama.UpdateRaw(2000m);
        kama.UpdateRaw(3000m);

        kama.Reset();

        Assert.False(kama.HasInputs);
        Assert.False(kama.IsInitialized);
        Assert.Equal(0m, kama.Value);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Assert.Equal(0, kama.Count);

        kama.UpdateRaw(10m);
        kama.UpdateRaw(10m);
        kama.UpdateRaw(14m);
        Check.Close(10m + 16m / 9m, kama.Value);
    }
}
