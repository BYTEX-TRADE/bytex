using Bytex.Core.Indicators;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// KAMA (Perry Kaufman): the first Period inputs seed the value with their simple average, then each
// input moves it by SC^2 of the distance to the price, where SC interpolates between the slow and
// fast alphas by the efficiency ratio |price - price[Period ago]| / sum of |changes| over Period bars.
public class KaufmanAdaptiveMovingAverageTests
{
    [Fact]
    public void A_clean_move_adapts_at_the_fast_rate()
    {
        // Period 2, fast 2, slow 3: seed SMA(10, 10) = 10. The move to 14 is all signal, so the
        // efficiency ratio is 1, SC is the fast alpha 2/3, and KAMA = 10 + (2/3)^2 * 4 = 10 + 16/9.
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 2, slowPeriod: 3);
        kama.UpdateRaw(10m);
        kama.UpdateRaw(10m);
        Assert.False(kama.IsInitialized);
        Check.Close(10m, kama.Value);

        kama.UpdateRaw(14m);

        Assert.True(kama.IsInitialized);
        Check.Close(1m, kama.EfficiencyRatio);
        Check.Close(10m + 16m / 9m, kama.Value);
    }

    [Fact]
    public void A_round_trip_adapts_at_the_slow_rate()
    {
        // Seed SMA(10, 12) = 11. Back at 10 the net change over the window is zero, so the
        // efficiency ratio is 0, SC is the slow alpha 1/2, and KAMA = 11 + (1/2)^2 * (10 - 11).
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 2, slowPeriod: 3);
        kama.UpdateRaw(10m);
        kama.UpdateRaw(12m);
        kama.UpdateRaw(10m);

        Assert.True(kama.IsInitialized);
        Check.Close(0m, kama.EfficiencyRatio);
        Check.Close(10.75m, kama.Value);
    }

    [Fact]
    public void It_is_not_initialized_until_the_first_full_efficiency_window()
    {
        KaufmanAdaptiveMovingAverage kama = new(period: 3, fastPeriod: 2, slowPeriod: 5);
        foreach (decimal v in new[] { 10m, 11m, 12m })
        {
            kama.UpdateRaw(v);
            Assert.True(kama.HasInputs);
            Assert.False(kama.IsInitialized);
        }

        Check.Close(11m, kama.Value); // the seed average, not yet an adaptive value

        kama.UpdateRaw(13m);

        Assert.True(kama.IsInitialized);
        Assert.Equal(4, kama.Count);
    }

    [Fact]
    public void A_flat_series_stays_flat_with_zero_efficiency()
    {
        KaufmanAdaptiveMovingAverage kama = new(period: 3, fastPeriod: 2, slowPeriod: 5);
        for (int i = 0; i < 8; i++)
        {
            kama.UpdateRaw(42m);
        }

        Assert.True(kama.IsInitialized);
        Check.Close(0m, kama.EfficiencyRatio);
        Check.Close(42m, kama.Value);
    }

    [Fact]
    public void From_initialization_on_it_matches_the_naive_reference()
    {
        decimal[] closes = [.. Series.Bars.Select(b => b.Close)];
        const int period = 6;
        decimal fastAlpha = 2m / (3m + 1m);
        decimal slowAlpha = 2m / (20m + 1m);
        decimal expected = closes.Take(period).Average();

        KaufmanAdaptiveMovingAverage kama = new(period: period, fastPeriod: 3, slowPeriod: 20);
        for (int i = 0; i < closes.Length; i++)
        {
            kama.UpdateRaw(closes[i]);
            if (i < period)
            {
                continue;
            }

            decimal volatility = 0m;
            for (int j = i - period + 1; j <= i; j++)
            {
                volatility += Math.Abs(closes[j] - closes[j - 1]);
            }

            decimal efficiency = volatility == 0m ? 0m : Math.Abs(closes[i] - closes[i - period]) / volatility;
            decimal smoothing = efficiency * (fastAlpha - slowAlpha) + slowAlpha;
            expected += smoothing * smoothing * (closes[i] - expected);

            Assert.True(kama.IsInitialized, $"index {i}");
            Check.Close(efficiency, kama.EfficiencyRatio, because: $"index {i}");
            Check.Close(expected, kama.Value, because: $"index {i}");
        }
    }

    [Theory]
    [InlineData(0, 2, 30)]
    [InlineData(10, 0, 30)]
    [InlineData(10, 2, 0)]
    [InlineData(10, 30, 30)]
    [InlineData(10, 31, 30)]
    public void Invalid_parameters_are_rejected(int period, int fastPeriod, int slowPeriod)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new KaufmanAdaptiveMovingAverage(period, fastPeriod, slowPeriod));
    }

    [Fact]
    public void The_factory_builds_it_with_string_parameters()
    {
        IIndicator indicator = new BuiltinIndicatorFactory().Create(
            "KAMA",
            new Dictionary<string, string> { ["period"] = "5", ["fast"] = "3", ["slow"] = "20" });

        KaufmanAdaptiveMovingAverage kama = Assert.IsType<KaufmanAdaptiveMovingAverage>(indicator);
        Assert.Equal("KAMA(5)", kama.Name);
        Assert.Equal(5, kama.Period);
        Assert.Equal(3, kama.FastPeriod);
        Assert.Equal(20, kama.SlowPeriod);
    }

    [Fact]
    public void Reset_returns_it_to_the_seed_state()
    {
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 2, slowPeriod: 3);
        foreach (decimal v in new[] { 10m, 12m, 14m, 13m })
        {
            kama.UpdateRaw(v);
        }

        kama.Reset();

        Assert.False(kama.HasInputs);
        Assert.False(kama.IsInitialized);
        Assert.Equal(0m, kama.Value);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Assert.Equal(0, kama.Count);

        foreach (decimal v in new[] { 10m, 10m, 14m })
        {
            kama.UpdateRaw(v);
        }

        Check.Close(10m + 16m / 9m, kama.Value);
    }
}
