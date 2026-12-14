using Bytex.Core.Model;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// KAMA convention:
//   ER_t = |P_t - P_{t-N}| / sum_{i=t-N+1..t} |P_i - P_{i-1}|  (0 when denominator is 0)
//   SC_t = (ER_t * (2/(fast+1) - 2/(slow+1)) + 2/(slow+1))^2
//   Seed = mean of first N inputs; first adaptive step on bar N + 1 sets IsInitialized = true.
public class KaufmanAdaptiveMovingAverageTests
{
    [Fact]
    public void Efficiency_one_matches_hand_computed_value()
    {
        // lookback = 2, fast = 2 (alpha = 2/3), slow = 3 (alpha = 1/2)
        // First window [10, 10] -> seed = 10
        // Bar 3 = 14 -> net = |14 - 10| = 4, path = |10 - 10| + |14 - 10| = 4 -> ER = 1
        // SC = (2/3)^2 = 4/9 -> KAMA = 10 + (4/9) * (14 - 10) = 10 + 16/9
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 2, slowPeriod: 3);

        kama.UpdateRaw(10m);
        Assert.True(kama.HasInputs);
        Assert.False(kama.IsInitialized);

        kama.UpdateRaw(10m);
        Assert.False(kama.IsInitialized);
        Check.Close(10m, kama.Value);

        kama.UpdateRaw(14m);
        Assert.True(kama.IsInitialized);
        Check.Close(1m, kama.EfficiencyRatio);
        Check.Close(10m + 16m / 9m, kama.Value);
    }

    [Fact]
    public void Efficiency_zero_matches_hand_computed_value()
    {
        // lookback = 2, fast = 2, slow = 3
        // First window [10, 12] -> seed = 11
        // Bar 3 = 10 -> net = |10 - 10| = 0, path = 2 + 2 = 4 -> ER = 0
        // SC = (1/2)^2 = 1/4 -> KAMA = 11 + 0.25 * (10 - 11) = 10.75
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 2, slowPeriod: 3);

        kama.UpdateRaw(10m);
        kama.UpdateRaw(12m);
        Assert.False(kama.IsInitialized);

        kama.UpdateRaw(10m);
        Assert.True(kama.IsInitialized);
        Check.Close(0m, kama.EfficiencyRatio);
        Check.Close(10.75m, kama.Value);
    }

    [Fact]
    public void Zero_length_price_path_gives_efficiency_zero_and_keeps_constant()
    {
        KaufmanAdaptiveMovingAverage kama = new(period: 4, fastPeriod: 2, slowPeriod: 10);

        for (int i = 0; i < 12; i++)
        {
            kama.UpdateRaw(50m);
        }

        Assert.True(kama.IsInitialized);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Assert.Equal(50m, kama.Value);
    }

    [Fact]
    public void Monotonic_series_has_efficiency_one()
    {
        KaufmanAdaptiveMovingAverage kama = new(period: 5, fastPeriod: 2, slowPeriod: 30);

        for (int i = 1; i <= 20; i++)
        {
            kama.UpdateRaw(100m + i * 2.5m);
        }

        Assert.True(kama.IsInitialized);
        Check.Close(1m, kama.EfficiencyRatio);
        Assert.True(kama.Value < 150m);
        Assert.True(kama.Value > 102.5m);
    }

    [Theory]
    [InlineData(2, 2, 3)]
    [InlineData(5, 2, 15)]
    [InlineData(10, 2, 30)]
    public void Values_match_independent_reference_on_a_long_series(int period, int fast, int slow)
    {
        decimal[] closes = Series.Closes;
        (decimal Value, decimal Er)?[] expected = ReferenceKama(closes, period, fast, slow);
        KaufmanAdaptiveMovingAverage kama = new(period, fast, slow);

        for (int i = 0; i < closes.Length; i++)
        {
            kama.UpdateRaw(closes[i]);
            Assert.Equal(expected[i].HasValue, kama.IsInitialized);
            if (expected[i] is { } want)
            {
                Check.Close(want.Er, kama.EfficiencyRatio, because: $"ER at index {i}");
                Check.Close(want.Value, kama.Value, because: $"Value at index {i}");
            }
        }
    }

    [Theory]
    [InlineData(0, 2, 30, "period")]
    [InlineData(-3, 2, 30, "period")]
    [InlineData(10, 0, 30, "fastPeriod")]
    [InlineData(10, 2, 0, "slowPeriod")]
    public void Non_positive_periods_are_rejected_under_their_parameter_name(int period, int fast, int slow, string paramName)
    {
        ArgumentOutOfRangeException ex = Assert.Throws<ArgumentOutOfRangeException>(() => new KaufmanAdaptiveMovingAverage(period, fast, slow));
        Assert.Equal(paramName, ex.ParamName);
    }

    [Fact]
    public void Quotes_contribute_the_configured_price_type()
    {
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 2, slowPeriod: 3, priceType: PriceType.Ask);

        kama.Update(Make.Quote(bid: 1m, ask: 10m));
        kama.Update(Make.Quote(bid: 1m, ask: 10m));
        kama.Update(Make.Quote(bid: 1m, ask: 14m));

        Assert.True(kama.IsInitialized);
        Check.Close(10m + 16m / 9m, kama.Value);
    }

    [Fact]
    public void Reset_clears_state_and_replays_cleanly()
    {
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 2, slowPeriod: 3);
        kama.UpdateRaw(100m);
        kama.UpdateRaw(200m);
        kama.UpdateRaw(300m);

        kama.Reset();

        Assert.False(kama.HasInputs);
        Assert.False(kama.IsInitialized);
        Assert.Equal(0m, kama.Value);
        Assert.Equal(0m, kama.EfficiencyRatio);

        kama.UpdateRaw(10m);
        kama.UpdateRaw(12m);
        kama.UpdateRaw(10m);
        Assert.True(kama.IsInitialized);
        Check.Close(10.75m, kama.Value);
    }

    private static (decimal Value, decimal Er)?[] ReferenceKama(decimal[] prices, int period, int fast, int slow)
    {
        (decimal Value, decimal Er)?[] result = new (decimal, decimal)?[prices.Length];
        if (prices.Length <= period)
        {
            return result;
        }

        decimal fastAlpha = 2m / (fast + 1);
        decimal slowAlpha = 2m / (slow + 1);
        decimal sum = 0m;
        for (int i = 0; i < period; i++)
        {
            sum += prices[i];
        }

        decimal kama = sum / period;
        for (int i = period; i < prices.Length; i++)
        {
            decimal direction = Math.Abs(prices[i] - prices[i - period]);
            decimal volatility = 0m;
            for (int j = i - period + 1; j <= i; j++)
            {
                volatility += Math.Abs(prices[j] - prices[j - 1]);
            }

            decimal er = volatility == 0m ? 0m : direction / volatility;
            decimal sc = er * (fastAlpha - slowAlpha) + slowAlpha;
            sc *= sc;
            kama += sc * (prices[i] - kama);
            result[i] = (kama, er);
        }

        return result;
    }
}
