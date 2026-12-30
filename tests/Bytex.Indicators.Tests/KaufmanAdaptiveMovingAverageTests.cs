using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Independent KAMA reference, computed from the published definition rather than from the indicator:
// seed = mean of the first `period` prices; then ER = |net| / sum(|step|), SC = [ER*(fastSC-slowSC)+slowSC]^2,
// KAMA = previous + SC * (price - previous). A zero path length yields ER 0.
public class KaufmanAdaptiveMovingAverageTests
{
    [Fact]
    public void Starter_vectors_match_the_hand_computed_values()
    {
        KaufmanAdaptiveMovingAverage trend = new(period: 2, fastPeriod: 2, slowPeriod: 3);
        foreach (decimal price in new[] { 10m, 10m, 14m })
        {
            trend.UpdateRaw(price);
        }

        Assert.True(trend.IsInitialized);
        Check.Close(10m + 16m / 9m, trend.Value, because: "10,10,14 with ER 1");
        Check.Close(1m, trend.Efficiency);

        KaufmanAdaptiveMovingAverage chop = new(period: 2, fastPeriod: 2, slowPeriod: 3);
        foreach (decimal price in new[] { 10m, 12m, 10m })
        {
            chop.UpdateRaw(price);
        }

        Assert.True(chop.IsInitialized);
        Check.Close(10.75m, chop.Value, because: "10,12,10 with ER 0");
        Check.Close(0m, chop.Efficiency);
    }

    [Fact]
    public void A_zero_length_path_keeps_efficiency_at_zero()
    {
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 2, slowPeriod: 3);
        foreach (decimal price in new[] { 10m, 10m, 10m })
        {
            kama.UpdateRaw(price);
        }

        Assert.True(kama.IsInitialized);
        Check.Close(0m, kama.Efficiency);
        Check.Close(10m, kama.Value);
    }

    [Theory]
    [InlineData(2, 2, 3)]
    [InlineData(10, 2, 30)]
    public void Values_match_the_independent_reference_on_a_long_series(int period, int fast, int slow)
    {
        decimal[] closes = Series.Closes;
        decimal[] want = ReferenceKama(closes, period, fast, slow);
        KaufmanAdaptiveMovingAverage kama = new(period, fast, slow);

        for (int i = 0; i < closes.Length; i++)
        {
            kama.UpdateRaw(closes[i]);
            Assert.Equal(i + 1 >= period + 1, kama.IsInitialized);
            if (kama.IsInitialized)
            {
                Check.Close(want[i], kama.Value, because: $"index {i}");
            }
        }
    }

    [Fact]
    public void It_becomes_initialized_on_the_input_after_the_seed_window()
    {
        KaufmanAdaptiveMovingAverage kama = new(period: 3, fastPeriod: 2, slowPeriod: 5);
        kama.UpdateRaw(10m);
        kama.UpdateRaw(11m);
        kama.UpdateRaw(12m);
        Assert.False(kama.IsInitialized);
        Assert.True(kama.HasInputs);

        kama.UpdateRaw(13m);
        Assert.True(kama.IsInitialized);
    }

    [Fact]
    public void Reset_returns_the_indicator_to_a_fresh_state()
    {
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 2, slowPeriod: 3);
        foreach (decimal price in new[] { 10m, 12m, 10m, 11m })
        {
            kama.UpdateRaw(price);
        }

        kama.Reset();

        Assert.False(kama.HasInputs);
        Assert.False(kama.IsInitialized);
        Assert.Equal(0m, kama.Value);
        Assert.Equal(0m, kama.Efficiency);
    }

    [Theory]
    [InlineData(0, 2, 30)]
    [InlineData(10, 0, 30)]
    [InlineData(10, 2, 0)]
    [InlineData(10, 5, 5)]
    [InlineData(10, 6, 5)]
    public void Invalid_periods_are_refused(int period, int fast, int slow)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new KaufmanAdaptiveMovingAverage(period, fast, slow));
    }

    private static decimal[] ReferenceKama(decimal[] prices, int period, int fast, int slow)
    {
        decimal[] values = new decimal[prices.Length];
        decimal fastSc = 2m / (fast + 1m);
        decimal slowSc = 2m / (slow + 1m);
        decimal kama = 0m;

        for (int i = 0; i < prices.Length; i++)
        {
            if (i + 1 < period)
            {
                continue;
            }

            if (i + 1 == period)
            {
                decimal sum = 0m;
                for (int j = 0; j < period; j++)
                {
                    sum += prices[j];
                }

                kama = sum / period;
                values[i] = kama;
                continue;
            }

            decimal change = Math.Abs(prices[i] - prices[i - period]);
            decimal volatility = 0m;
            for (int j = i - period + 1; j <= i; j++)
            {
                volatility += Math.Abs(prices[j] - prices[j - 1]);
            }

            decimal efficiency = volatility == 0m ? 0m : change / volatility;
            decimal scaled = efficiency * (fastSc - slowSc) + slowSc;
            kama += scaled * scaled * (prices[i] - kama);
            values[i] = kama;
        }

        return values;
    }
}
