using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

public class KaufmanAdaptiveMovingAverageTests
{
    [Fact]
    public void Initializes_on_bar_period_plus_one_with_exact_hand_calculated_values()
    {
        // period = 3, fast = 1 (fastSC = 2/2 = 1), slow = 3 (slowSC = 2/4 = 0.5)
        // Prices: [100, 102, 104, 106, 104]
        // Bar 1..3 (indices 0..2): warming up (IsInitialized = false)
        // Bar 4 (price = 106):
        //   direction = |106 - 100| = 6
        //   volatility = |102-100| + |104-102| + |106-104| = 2 + 2 + 2 = 6
        //   ER = 6 / 6 = 1
        //   SC = (1 * (1 - 0.5) + 0.5)^2 = 1^2 = 1
        //   priorKama = 104 (P_{N-1}) -> KAMA = 104 + 1 * (106 - 104) = 106
        // Bar 5 (price = 104):
        //   window prices = [102, 104, 106, 104]
        //   direction = |104 - 102| = 2
        //   volatility = |104-102| + |106-104| + |104-106| = 2 + 2 + 2 = 6
        //   ER = 2 / 6 = 1/3
        //   SC_root = (1/3) * 0.5 + 0.5 = 2/3 -> SC = 4/9
        //   KAMA = 106 + (4/9) * (104 - 106) = 106 - 8/9 = 946/9
        KaufmanAdaptiveMovingAverage kama = new(period: 3, fastPeriod: 1, slowPeriod: 3);

        decimal[] warmup = [100m, 102m, 104m];
        foreach (decimal p in warmup)
        {
            kama.UpdateRaw(p);
            Assert.True(kama.HasInputs);
            Assert.False(kama.IsInitialized);
            Assert.Equal(0m, kama.Value);
        }

        kama.UpdateRaw(106m);
        Assert.True(kama.IsInitialized);
        Assert.Equal(4, kama.Count);
        Check.Close(1m, kama.EfficiencyRatio);
        Check.Close(106m, kama.Value);

        kama.UpdateRaw(104m);
        Assert.Equal(5, kama.Count);
        Check.Close(1m / 3m, kama.EfficiencyRatio);
        Check.Close(946m / 9m, kama.Value);
    }

    [Fact]
    public void Matches_an_independent_from_scratch_reference_across_mixed_regimes()
    {
        decimal[] prices =
        [
            100m, 101.5m, 99.75m, 102.25m, 105m, 104.5m, 104.5m, 103m, 107.25m, 110m,
            112.5m, 115m, 114m, 114m, 114m, 114m, 114m, 112m, 114m, 112m,
            114m, 111.5m, 108m, 104.25m, 101m, 101.5m, 103m, 102m, 106m, 109.75m,
        ];

        const int period = 5;
        const int fast = 2;
        const int slow = 30;
        KaufmanAdaptiveMovingAverage kama = new(period, fast, slow);

        decimal fastSc = 2m / (fast + 1m);
        decimal slowSc = 2m / (slow + 1m);
        decimal refKama = 0m;

        for (int i = 0; i < prices.Length; i++)
        {
            kama.UpdateRaw(prices[i]);
            if (i < period)
            {
                Assert.False(kama.IsInitialized);
                continue;
            }

            decimal direction = Math.Abs(prices[i] - prices[i - period]);
            decimal volatility = 0m;
            for (int k = i - period + 1; k <= i; k++)
            {
                volatility += Math.Abs(prices[k] - prices[k - 1]);
            }

            decimal er = volatility == 0m ? 0m : direction / volatility;
            decimal scRoot = er * (fastSc - slowSc) + slowSc;
            decimal sc = scRoot * scRoot;
            decimal prior = i == period ? prices[i - 1] : refKama;
            refKama = prices[i] == prior ? prices[i] : prior + sc * (prices[i] - prior);

            Assert.True(kama.IsInitialized);
            Check.Close(er, kama.EfficiencyRatio, because: $"ER at bar {i}");
            Check.Close(refKama, kama.Value, because: $"KAMA at bar {i}");
        }
    }

    [Fact]
    public void Flat_prices_yield_zero_efficiency_ratio_and_preserve_the_exact_level()
    {
        KaufmanAdaptiveMovingAverage kama = new(period: 4, fastPeriod: 2, slowPeriod: 30);
        for (int i = 0; i < 10; i++)
        {
            kama.UpdateRaw(42.125m);
        }

        Assert.True(kama.IsInitialized);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Assert.Equal(42.125m, kama.Value);
    }

    [Fact]
    public void Pure_whipsaw_returning_to_origin_uses_slow_smoothing_constant()
    {
        // period = 4, fast = 2, slow = 30 -> slowSC = 2/31, SC = (2/31)^2 = 4/961
        // Prices: 100, 105, 100, 105, 100 -> direction = |100 - 100| = 0, volatility = 20 -> ER = 0
        // prior = 105 -> KAMA = 105 + (4/961) * (100 - 105) = 105 - 20/961
        KaufmanAdaptiveMovingAverage kama = new(period: 4, fastPeriod: 2, slowPeriod: 30);
        foreach (decimal p in new[] { 100m, 105m, 100m, 105m, 100m })
        {
            kama.UpdateRaw(p);
        }

        Assert.True(kama.IsInitialized);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Check.Close(105m - 20m / 961m, kama.Value);
    }

    [Fact]
    public void Rejects_invalid_periods_and_names_the_offending_parameter()
    {
        Assert.Equal("period", Assert.Throws<ArgumentOutOfRangeException>(() => new KaufmanAdaptiveMovingAverage(0, 2, 30)).ParamName);
        Assert.Equal("fastPeriod", Assert.Throws<ArgumentOutOfRangeException>(() => new KaufmanAdaptiveMovingAverage(10, 0, 30)).ParamName);
        Assert.Equal("slowPeriod", Assert.Throws<ArgumentOutOfRangeException>(() => new KaufmanAdaptiveMovingAverage(10, 2, 0)).ParamName);
        Assert.Equal("fastPeriod", Assert.Throws<ArgumentOutOfRangeException>(() => new KaufmanAdaptiveMovingAverage(10, 31, 30)).ParamName);
    }

    [Fact]
    public void Reset_restores_initial_state_and_replays_identically()
    {
        decimal[] series = [10m, 12m, 11m, 14m, 16m, 15m, 18m];
        KaufmanAdaptiveMovingAverage kama = new(3, 2, 10);

        foreach (decimal p in series)
        {
            kama.UpdateRaw(p);
        }

        decimal firstValue = kama.Value;
        decimal firstEr = kama.EfficiencyRatio;

        kama.Reset();
        Assert.False(kama.HasInputs);
        Assert.False(kama.IsInitialized);
        Assert.Equal(0m, kama.Value);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Assert.Equal(0, kama.Count);

        foreach (decimal p in series)
        {
            kama.UpdateRaw(p);
        }

        Assert.Equal(firstValue, kama.Value);
        Assert.Equal(firstEr, kama.EfficiencyRatio);
    }

    [Fact]
    public void Overflowing_input_leaves_state_unchanged()
    {
        KaufmanAdaptiveMovingAverage kama = new(2, 2, 10);
        kama.UpdateRaw(100m);
        kama.UpdateRaw(101m);
        kama.UpdateRaw(102m);

        decimal beforeValue = kama.Value;
        decimal beforeEr = kama.EfficiencyRatio;
        int beforeCount = kama.Count;

        Assert.Throws<OverflowException>(() => kama.UpdateRaw(decimal.MaxValue));
        Assert.Equal(beforeValue, kama.Value);
        Assert.Equal(beforeEr, kama.EfficiencyRatio);
        Assert.Equal(beforeCount, kama.Count);
    }
}
