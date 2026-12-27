using Bytex.Core.Indicators;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// KAMA (Kaufman): er = |p[t] - p[t-n]| / sum(|p[i] - p[i-1]|), sc = (er * (2/(fast+1) - 2/(slow+1)) + 2/(slow+1))^2,
// kama[t] = kama[t-1] + sc * (p[t] - kama[t-1]). The seed is the mean of the first n inputs.
// The expectations below are worked out by hand or by an independent reference written in this file.
public class KaufmanAdaptiveMovingAverageTests
{
    [Fact]
    public void The_starter_issue_trend_case_matches_the_published_expectation()
    {
        // n = 2, fast = 2, slow = 3. Prices 10, 10, 14.
        // Seed = (10 + 10) / 2 = 10.
        // er = |14 - 10| / (|10 - 10| + |14 - 10|) = 4 / 4 = 1.
        // fastSc = 2/3, slowSc = 2/4 = 1/2. sc = (1 * (2/3 - 1/2) + 1/2)^2 = (2/3)^2 = 4/9.
        // kama = 10 + 4/9 * (14 - 10) = 10 + 16/9.
        KaufmanAdaptiveMovingAverage kama = new(2, 2, 3);
        foreach (decimal p in new[] { 10m, 10m, 14m })
        {
            kama.UpdateRaw(p);
        }

        Assert.Equal(10m + 16m / 9m, kama.Value);
        Assert.Equal(1m, kama.EfficiencyRatio);
        Assert.True(kama.IsInitialized);
    }

    [Fact]
    public void The_starter_issue_flat_case_matches_the_published_expectation()
    {
        // n = 2, fast = 2, slow = 3. Prices 10, 12, 10.
        // Seed = (10 + 12) / 2 = 11.
        // er = |10 - 10| / (|12 - 10| + |10 - 12|) = 0 / 4 = 0.
        // sc = (1/2)^2 = 1/4. kama = 11 + 1/4 * (10 - 11) = 10.75.
        KaufmanAdaptiveMovingAverage kama = new(2, 2, 3);
        foreach (decimal p in new[] { 10m, 12m, 10m })
        {
            kama.UpdateRaw(p);
        }

        Assert.Equal(10.75m, kama.Value);
        Assert.Equal(0m, kama.EfficiencyRatio);
    }

    [Fact]
    public void A_hand_computed_table_matches_for_the_default_constants()
    {
        // n = 3, fast = 2 (2/3), slow = 30 (2/31).
        // Prices: 10, 11, 12, 13, 12, 12, 15
        // Seed on input 3: (10 + 11 + 12) / 3 = 11.
        // Input 13: er = |13-10| / (|11-10| + |12-11| + |13-12|) = 3/3 = 1. sc = (2/3)^2 = 4/9.
        //           kama = 11 + 4/9 * 2 = 107/9.
        // Input 12: er = |12-11| / (|12-11| + |13-12| + |12-13|) = 1/3.
        //           sc = ((1/3) * (2/3 - 2/31) + 2/31)^2 = ((1/3) * (56/93) + 2/31)^2 = (56/279 + 18/279)^2 = (74/279)^2.
        //           kama = 107/9 + (74/279)^2 * (12 - 107/9).
        // Input 12: er = |12-12| / (|13-12| + |12-13| + |12-12|) = 0. sc = (2/31)^2 = 4/961.
        //           kama = previous + 4/961 * (12 - previous).
        // Input 15: er = |15-13| / (|12-13| + |12-12| + |15-12|) = 2/4 = 1/2.
        //           sc = ((1/2) * (56/93) + 2/31)^2 = (28/93 + 6/93)^2 = (34/93)^2.
        KaufmanAdaptiveMovingAverage kama = new(3);
        decimal[] inputs = [10m, 11m, 12m, 13m, 12m, 12m, 15m];
        List<decimal> got = [];
        foreach (decimal p in inputs)
        {
            kama.UpdateRaw(p);
            got.Add(kama.Value);
        }

        decimal k3 = 11m;
        decimal k4 = 107m / 9m;
        decimal sc5 = (74m / 279m) * (74m / 279m);
        decimal k5 = k4 + sc5 * (12m - k4);
        decimal k6 = k5 + (4m / 961m) * (12m - k5);
        decimal sc7 = (34m / 93m) * (34m / 93m);
        decimal k7 = k6 + sc7 * (15m - k6);

        Check.Close(k3, got[2], 0.0000000001m);
        Check.Close(k4, got[3], 0.0000000001m);
        Check.Close(k5, got[4], 0.0000000001m);
        Check.Close(k6, got[5], 0.0000000001m);
        Check.Close(k7, got[6], 0.0000000001m);
    }

    [Theory]
    [InlineData(2, 2, 3)]
    [InlineData(10, 2, 30)]
    [InlineData(5, 3, 20)]
    public void Values_match_an_independent_reference_on_a_long_series(int period, int fast, int slow)
    {
        decimal[] closes = Series.Closes;
        decimal?[] want = IndependentKama(closes, period, fast, slow);
        KaufmanAdaptiveMovingAverage kama = new(period, fast, slow);

        for (int i = 0; i < closes.Length; i++)
        {
            kama.UpdateRaw(closes[i]);
            if (want[i] is decimal w)
            {
                Check.Close(w, kama.Value, 0.0000001m, because: $"index {i}");
            }
        }

        Assert.True(kama.IsInitialized);
    }

    [Fact]
    public void A_perfect_trend_moves_the_average_at_the_fast_constant_squared()
    {
        // Every step is +1, so er = 1 at every step and sc = (2 / (fast + 1))^2 = (2/3)^2 = 4/9 for fast = 2.
        KaufmanAdaptiveMovingAverage kama = new(4, 2, 30);
        for (int i = 0; i < 4; i++)
        {
            kama.UpdateRaw(100m + i); // 100, 101, 102, 103; seed = 101.5
        }

        Assert.Equal(101.5m, kama.Value);
        kama.UpdateRaw(104m);
        Assert.Equal(101.5m + (4m / 9m) * (104m - 101.5m), kama.Value);
    }

    [Fact]
    public void A_flat_market_keeps_the_seed_and_reports_zero_efficiency()
    {
        KaufmanAdaptiveMovingAverage kama = new(3, 2, 30);
        for (int i = 0; i < 10; i++)
        {
            kama.UpdateRaw(42m);
        }

        Assert.Equal(42m, kama.Value);
        Assert.Equal(0m, kama.EfficiencyRatio);
    }

    [Fact]
    public void It_is_initialized_on_input_period_plus_one()
    {
        KaufmanAdaptiveMovingAverage kama = new(5);
        Assert.False(kama.HasInputs);

        for (int i = 1; i <= 5; i++)
        {
            kama.UpdateRaw(i);
            Assert.True(kama.HasInputs);
            Assert.False(kama.IsInitialized, $"after {i} inputs");
        }

        kama.UpdateRaw(6m);
        Assert.True(kama.IsInitialized);
        Assert.Equal(6, kama.Count);
    }

    [Theory]
    [InlineData(0, 2, 30, "period")]
    [InlineData(-3, 2, 30, "period")]
    [InlineData(10, 0, 30, "fastPeriod")]
    [InlineData(10, 2, 0, "slowPeriod")]
    public void Periods_below_one_are_rejected(int period, int fast, int slow, string parameter)
    {
        ArgumentOutOfRangeException ex = Assert.Throws<ArgumentOutOfRangeException>(() => new KaufmanAdaptiveMovingAverage(period, fast, slow));
        Assert.Equal(parameter, ex.ParamName);
    }

    [Fact]
    public void Reset_returns_it_to_the_state_before_any_input()
    {
        KaufmanAdaptiveMovingAverage kama = new(3, 2, 3);
        decimal[] inputs = [10m, 12m, 11m, 15m, 14m, 18m, 17m];
        foreach (decimal p in inputs)
        {
            kama.UpdateRaw(p);
        }

        decimal first = kama.Value;
        kama.Reset();
        Assert.False(kama.HasInputs);
        Assert.False(kama.IsInitialized);
        Assert.Equal(0, kama.Count);
        Assert.Equal(0m, kama.EfficiencyRatio);

        foreach (decimal p in inputs)
        {
            kama.UpdateRaw(p);
        }

        Assert.Equal(first, kama.Value);
    }

    [Fact]
    public void The_factory_creates_it_under_KAMA_with_its_parameters()
    {
        BuiltinIndicatorFactory factory = new();
        KaufmanAdaptiveMovingAverage defaults = Assert.IsType<KaufmanAdaptiveMovingAverage>(factory.Create("KAMA", new Dictionary<string, string>()));
        Assert.Equal(10, defaults.Period);
        Assert.Equal(2, defaults.FastPeriod);
        Assert.Equal(30, defaults.SlowPeriod);
        Assert.Equal("KAMA(10)", defaults.Name);

        KaufmanAdaptiveMovingAverage custom = Assert.IsType<KaufmanAdaptiveMovingAverage>(factory.Create("kama", new Dictionary<string, string> { ["period"] = "4", ["fast"] = "3", ["slow"] = "15" }));
        Assert.Equal(4, custom.Period);
        Assert.Equal(3, custom.FastPeriod);
        Assert.Equal(15, custom.SlowPeriod);
    }

    [Fact]
    public void Bars_feed_the_close_price()
    {
        KaufmanAdaptiveMovingAverage fromBars = new(2, 2, 3);
        KaufmanAdaptiveMovingAverage fromValues = new(2, 2, 3);
        foreach (decimal p in new[] { 10m, 10m, 14m, 13m })
        {
            fromBars.Update(Make.Bar(high: p + 1m, low: p - 1m, close: p));
            fromValues.UpdateRaw(p);
        }

        Assert.Equal(fromValues.Value, fromBars.Value);
    }

    /// <summary>
    /// Plain reference: recomputes every window from the stored prices instead of keeping a ring buffer,
    /// and uses the textbook constants. Null before the seed is complete.
    /// </summary>
    private static decimal?[] IndependentKama(IReadOnlyList<decimal> prices, int n, int fast, int slow)
    {
        decimal?[] result = new decimal?[prices.Count];
        decimal fastSc = 2m / (fast + 1);
        decimal slowSc = 2m / (slow + 1);
        decimal kama = 0m;
        for (int t = 0; t < prices.Count; t++)
        {
            if (t < n - 1)
            {
                continue;
            }

            if (t == n - 1)
            {
                decimal sum = 0m;
                for (int i = 0; i < n; i++)
                {
                    sum += prices[i];
                }

                kama = sum / n;
                result[t] = kama;
                continue;
            }

            decimal direction = Math.Abs(prices[t] - prices[t - n]);
            decimal volatility = 0m;
            for (int i = t - n + 1; i <= t; i++)
            {
                volatility += Math.Abs(prices[i] - prices[i - 1]);
            }

            decimal er = volatility == 0m ? 0m : direction / volatility;
            decimal sc = er * (fastSc - slowSc) + slowSc;
            kama += sc * sc * (prices[t] - kama);
            result[t] = kama;
        }

        return result;
    }
}
