using Bytex.Core.Model;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Kaufman's adaptive moving average: ER = |net change| / sum of absolute changes over the
// lookback; smoothing = (ER * (fastConstant - slowConstant) + slowConstant)^2 with EMA
// constants 2/(N+1); KAMA += smoothing * (price - KAMA). Seeded with the mean of the first
// window, so the first adaptive update is input period+1. Expected values below are exact
// fractions worked from that definition, not read back from the implementation.
public class KaufmanAdaptiveMovingAverageTests
{
    [Fact]
    public void Starter_vector_clean_trend_has_efficiency_one()
    {
        // Seed mean(10, 10) = 10. ER = |14-10| / (0+4) = 1, fast constant 2/3,
        // smoothing (2/3)^2 = 4/9, KAMA = 10 + 4/9 * 4 = 10 + 16/9.
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 2, slowPeriod: 3);

        kama.UpdateRaw(10m);
        kama.UpdateRaw(10m);
        Assert.Equal(10m, kama.Value);
        Assert.True(kama.IsInitialized);

        kama.UpdateRaw(14m);

        Assert.Equal(1m, kama.EfficiencyRatio);
        Check.Close(10m + 16m / 9m, kama.Value);
    }

    [Fact]
    public void Starter_vector_round_trip_has_efficiency_zero()
    {
        // Seed mean(10, 12) = 11. ER = |10-10| / (2+2) = 0, slow constant 1/2,
        // smoothing (1/2)^2 = 1/4, KAMA = 11 + 1/4 * (10-11) = 10.75.
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 2, slowPeriod: 3);

        kama.UpdateRaw(10m);
        kama.UpdateRaw(12m);
        kama.UpdateRaw(10m);

        Assert.Equal(0m, kama.EfficiencyRatio);
        Assert.Equal(10.75m, kama.Value);
    }

    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // Period 3, fast 2 (constant 2/3), slow 3 (constant 1/2). Seed mean(10,11,13) = 34/3.
        // 12: ER 2/4 = 1/2, smoothing 49/144, KAMA 2497/216.
        // 15: ER 4/6 = 2/3, smoothing 121/324, KAMA 898931/69984.
        // 15: ER 3/6 = 1/2, smoothing 49/144, KAMA 136836685/10077696.
        //  9: ER 3/9 = 1/3, smoothing 25/81,  KAMA 1241291995/102036672.
        KaufmanAdaptiveMovingAverage kama = new(period: 3, fastPeriod: 2, slowPeriod: 3);
        decimal[] inputs = [10m, 11m, 13m, 12m, 15m, 15m, 9m];
        decimal[] want =
        [
            10m, 10.5m, 34m / 3m, 2497m / 216m, 898931m / 69984m,
            136836685m / 10077696m, 1241291995m / 102036672m,
        ];

        for (int i = 0; i < inputs.Length; i++)
        {
            kama.UpdateRaw(inputs[i]);
            Check.Close(want[i], kama.Value, because: $"input #{i + 1}");
            Assert.Equal(i >= 2, kama.IsInitialized);
        }
    }

    [Theory]
    [InlineData(2, 2, 3)]
    [InlineData(10, 2, 30)]
    [InlineData(14, 5, 34)]
    public void Values_match_the_naive_reference_on_a_long_series(int period, int fast, int slow)
    {
        decimal[] closes = Series.Closes;
        KaufmanAdaptiveMovingAverage kama = new(period, fast, slow);

        for (int i = 0; i < closes.Length; i++)
        {
            kama.UpdateRaw(closes[i]);
            if (i >= period)
            {
                Check.Close(Reference(closes, i, period, fast, slow), kama.Value, because: $"index {i}");
            }
        }
    }

    // From-scratch textbook recomputation for one index; shares no code with the engine.
    private static decimal Reference(decimal[] prices, int index, int period, int fast, int slow)
    {
        decimal value = 0m;
        for (int i = 0; i < period; i++)
        {
            value += prices[i];
        }

        value /= period;
        decimal fastConstant = 2m / (fast + 1m);
        decimal slowConstant = 2m / (slow + 1m);
        for (int i = period; i <= index; i++)
        {
            decimal volatility = 0m;
            for (int j = i - period + 1; j <= i; j++)
            {
                volatility += Math.Abs(prices[j] - prices[j - 1]);
            }

            decimal efficiency = volatility == 0m ? 0m : Math.Abs(prices[i] - prices[i - period]) / volatility;
            decimal smoothing = efficiency * (fastConstant - slowConstant) + slowConstant;
            value += smoothing * smoothing * (prices[i] - value);
        }

        return value;
    }

    [Fact]
    public void A_flat_series_stays_on_the_constant_with_zero_efficiency()
    {
        KaufmanAdaptiveMovingAverage kama = new();
        for (int i = 0; i < 50; i++)
        {
            kama.UpdateRaw(42.42m);
        }

        Assert.True(kama.IsInitialized);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Check.Close(42.42m, kama.Value);
    }

    [Fact]
    public void In_chop_it_moves_far_less_than_in_a_clean_trend()
    {
        KaufmanAdaptiveMovingAverage trend = new(period: 10, fastPeriod: 2, slowPeriod: 30);
        KaufmanAdaptiveMovingAverage chop = new(period: 10, fastPeriod: 2, slowPeriod: 30);
        for (int i = 0; i < 40; i++)
        {
            trend.UpdateRaw(100m + i);
            chop.UpdateRaw(i % 2 == 0 ? 100m : 101m);
        }

        Assert.Equal(1m, trend.EfficiencyRatio);
        Assert.True(chop.EfficiencyRatio < 0.2m, $"chop ER {chop.EfficiencyRatio}");
        Assert.True(trend.Value > 130m, $"trend KAMA {trend.Value} should track the rise");
        Assert.True(Math.Abs(chop.Value - 100.5m) < 0.5m, $"chop KAMA {chop.Value} should sit mid-range");
    }

    [Fact]
    public void A_period_of_one_seeds_on_the_first_input()
    {
        KaufmanAdaptiveMovingAverage kama = new(period: 1, fastPeriod: 2, slowPeriod: 3);

        kama.UpdateRaw(10m);
        Assert.True(kama.IsInitialized);
        Assert.Equal(10m, kama.Value);

        kama.UpdateRaw(14m); // ER 1, smoothing 4/9
        Check.Close(10m + 16m / 9m, kama.Value);
    }

    [Theory]
    [InlineData(0, 2, 30)]
    [InlineData(-1, 2, 30)]
    [InlineData(10, 0, 30)]
    [InlineData(10, 2, 0)]
    public void Periods_below_one_are_rejected(int period, int fast, int slow)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new KaufmanAdaptiveMovingAverage(period, fast, slow));
    }

    [Fact]
    public void Quotes_contribute_the_configured_side()
    {
        KaufmanAdaptiveMovingAverage kama = new(period: 1, fastPeriod: 2, slowPeriod: 3, priceType: PriceType.Ask);

        kama.Update(Make.Quote(bid: 10m, ask: 12m));
        Assert.Equal(12m, kama.Value);

        kama.Update(Make.Quote(bid: 10m, ask: 16m)); // ER 1, smoothing 4/9: 12 + 4/9 * 4
        Check.Close(12m + 16m / 9m, kama.Value);
    }

    [Fact]
    public void Reset_clears_the_seed_and_efficiency()
    {
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 2, slowPeriod: 3);
        kama.UpdateRaw(10m);
        kama.UpdateRaw(12m);
        kama.UpdateRaw(20m);

        kama.Reset();

        Assert.False(kama.HasInputs);
        Assert.False(kama.IsInitialized);
        Assert.Equal(0m, kama.Value);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Assert.Equal(0, kama.Count);

        kama.UpdateRaw(8m);
        kama.UpdateRaw(10m);
        Assert.Equal(9m, kama.Value); // fresh seed mean(8, 10)
    }

    [Fact]
    public void The_factory_builds_it_by_name_with_string_parameters()
    {
        BuiltinIndicatorFactory factory = new();

        KaufmanAdaptiveMovingAverage defaults = Assert.IsType<KaufmanAdaptiveMovingAverage>(
            factory.Create("KAMA", new Dictionary<string, string>()));
        Assert.Equal("KAMA(10)", defaults.Name);
        Assert.Equal(10, defaults.Period);
        Assert.Equal(2, defaults.FastPeriod);
        Assert.Equal(30, defaults.SlowPeriod);

        KaufmanAdaptiveMovingAverage custom = Assert.IsType<KaufmanAdaptiveMovingAverage>(
            factory.Create("kama", new Dictionary<string, string> { ["period"] = "14", ["fast"] = "5", ["slow"] = "34" }));
        Assert.Equal(14, custom.Period);
        Assert.Equal(5, custom.FastPeriod);
        Assert.Equal(34, custom.SlowPeriod);
    }
}
