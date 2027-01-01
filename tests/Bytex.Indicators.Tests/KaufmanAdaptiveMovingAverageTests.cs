using Bytex.Core.Indicators;
using Bytex.Core.Model;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// KAMA (Perry Kaufman):
//   ER = |price[t] - price[t - N]| / sum_{i=1..N} |price[t - i + 1] - price[t - i]|, or 0 when the path length is 0.
//   fastSC = 2 / (fast + 1), slowSC = 2 / (slow + 1)
//   SC = (ER * (fastSC - slowSC) + slowSC)^2
//   Seeded with the mean of the first N prices; the first adaptive step and IsInitialized occur on bar N + 1.
public class KaufmanAdaptiveMovingAverageTests
{
    [Theory]
    [InlineData(1, 1, 5)]
    [InlineData(3, 2, 7)]
    [InlineData(10, 2, 30)]
    [InlineData(64, 5, 21)]
    public void Streaming_results_match_a_fresh_path_sum_at_every_step(int period, int fast, int slow)
    {
        // Recompute the path from the input array, including repeated prices and reversals.
        decimal[] prices = Enumerable.Range(0, 1024)
            .Select(i => 100m + (i % 113 < 72 ? 0m : (i * 17 % 23 - 11) / 100m))
            .ToArray();
        KaufmanAdaptiveMovingAverage kama = new(period, fast, slow);
        decimal expected = prices.Take(period).Average();
        for (int i = 0; i < prices.Length; i++)
        {
            kama.UpdateRaw(prices[i]);
            Assert.Equal(i >= period, kama.IsInitialized);
            if (i < period)
            {
                Assert.Equal(0m, kama.Value);
                continue;
            }

            decimal path = 0m;
            for (int j = i - period; j < i; j++)
            {
                path += Math.Abs(prices[j + 1] - prices[j]);
            }

            decimal ratio = path == 0m ? 0m : Math.Abs(prices[i] - prices[i - period]) / path;
            decimal alpha = ratio * 2m / (fast + 1m) + (1m - ratio) * 2m / (slow + 1m);
            expected = alpha * alpha * prices[i] + (1m - alpha * alpha) * expected;
            Assert.Equal(ratio, kama.EfficiencyRatio);
            Check.Close(expected, kama.Value);
        }
    }

    [Fact]
    public void Large_prices_can_have_a_representable_mean_and_efficiency()
    {
        KaufmanAdaptiveMovingAverage kama = new(2, 1, 3);
        kama.UpdateRaw(decimal.MaxValue);
        kama.UpdateRaw(decimal.MaxValue);
        kama.UpdateRaw(decimal.MaxValue);
        Assert.Equal(decimal.MaxValue, kama.Value);
        Assert.Equal(0m, kama.EfficiencyRatio);

        kama.UpdateRaw(decimal.MinValue);
        Assert.Equal(1m, kama.EfficiencyRatio);
        Assert.Equal(decimal.MinValue, kama.Value);
        kama.UpdateRaw(decimal.MaxValue);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Check.Close(-decimal.MaxValue / 2m, kama.Value, 1m);
    }

    [Fact]
    public void A_unit_weight_copies_the_new_price_even_across_scales()
    {
        KaufmanAdaptiveMovingAverage kama = new(1, 1, 3);
        kama.UpdateRaw(1e25m);
        kama.UpdateRaw(1e-12m);
        Assert.Equal(1m, kama.EfficiencyRatio);
        Assert.Equal(1e-12m, kama.Value);
    }

    [Fact]
    public void Tiny_moves_are_retained_when_a_large_move_leaves_the_path()
    {
        KaufmanAdaptiveMovingAverage kama = new(2, 2, 3);
        kama.UpdateRaw(1e25m);
        kama.UpdateRaw(0m);
        kama.UpdateRaw(1e-12m);
        kama.UpdateRaw(0m);
        kama.UpdateRaw(2e-12m);
        Assert.Equal(1m / 3m, kama.EfficiencyRatio);
    }

    [Fact]
    public void Large_smoothing_periods_do_not_wrap_when_adding_one()
    {
        // A half-efficient path exercises both smoothing bounds before squaring.
        KaufmanAdaptiveMovingAverage kama = new(2, 1, int.MaxValue);
        kama.UpdateRaw(0m);
        kama.UpdateRaw(3m);
        kama.UpdateRaw(2m);
        decimal alpha = 0.5m + 1m / 2147483648m;
        Check.Close(1.5m + 0.5m * alpha * alpha, kama.Value);
    }

    [Fact]
    public void Straight_move_has_efficiency_one_and_uses_fast_constant()
    {
        // N = 2, fast = 2 (fastSC = 2/3), slow = 3 (slowSC = 1/2).
        // Seed on first 2 inputs [10, 10] = 10.
        // 3rd input 14: |14 - 10| = 4, volatility = |10 - 10| + |14 - 10| = 4 -> ER = 1.
        // SC = (2/3)^2 = 4/9 -> KAMA = 10 + (4/9) * (14 - 10) = 10 + 16/9.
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
    public void Round_trip_has_efficiency_zero_and_uses_slow_constant()
    {
        // N = 2, fast = 2 (fastSC = 2/3), slow = 3 (slowSC = 1/2).
        // Seed on first 2 inputs [10, 12] = 11.
        // 3rd input 10: |10 - 10| = 0, volatility = |12 - 10| + |10 - 12| = 4 -> ER = 0.
        // SC = (1/2)^2 = 1/4 -> KAMA = 11 + (1/4) * (10 - 11) = 10.75.
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 2, slowPeriod: 3);

        kama.UpdateRaw(10m);
        kama.UpdateRaw(12m);
        Assert.False(kama.IsInitialized);

        kama.UpdateRaw(10m);
        Assert.True(kama.IsInitialized);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Assert.Equal(10.75m, kama.Value);
    }

    [Fact]
    public void Multi_step_sequence_matches_hand_computed_values()
    {
        // N = 2, fast = 2 (2/3), slow = 3 (1/2). Inputs: 10, 10, 14, 12, 16.
        // Bar 3 (14): window [10,10,14], ER = 4/4 = 1,   SC = 4/9,   KAMA = 10 + 16/9 = 106/9
        // Bar 4 (12): window [10,14,12], ER = 2/6 = 1/3, SC = (5/9)^2 = 25/81,
        //             KAMA = 106/9 + (25/81) * (12 - 106/9) = 106/9 + 50/729 = 8636/729
        // Bar 5 (16): window [14,12,16], ER = 2/6 = 1/3, SC = 25/81,
        //             KAMA = 8636/729 + (25/81) * (3028/729) = 775216/59049
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 2, slowPeriod: 3);

        kama.UpdateRaw(10m);
        kama.UpdateRaw(10m);

        kama.UpdateRaw(14m);
        Check.Close(1m, kama.EfficiencyRatio);
        Check.Close(106m / 9m, kama.Value);

        kama.UpdateRaw(12m);
        Check.Close(1m / 3m, kama.EfficiencyRatio);
        Check.Close(8636m / 729m, kama.Value);

        kama.UpdateRaw(16m);
        Check.Close(1m / 3m, kama.EfficiencyRatio);
        Check.Close(775216m / 59049m, kama.Value);
    }

    [Fact]
    public void Zero_length_price_path_uses_efficiency_zero_without_dividing_by_zero()
    {
        // N = 2, fast = 2 (2/3), slow = 3 (1/2). Inputs: 10, 10, 14, 14, 14.
        // Bar 3 (14): window [10,10,14], ER = 1, SC = 4/9, KAMA = 106/9.
        // Bar 4 (14): window [10,14,14], ER = 4/4 = 1, SC = 4/9, KAMA = 106/9 + (4/9)*(20/9) = 1034/81.
        // Bar 5 (14): window [14,14,14], net = 0, volatility = 0 -> ER = 0, SC = 1/4,
        //             KAMA = 1034/81 + (1/4) * (14 - 1034/81) = 1034/81 + 25/81 = 1059/81 = 353/27.
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 2, slowPeriod: 3);

        kama.UpdateRaw(10m);
        kama.UpdateRaw(10m);
        kama.UpdateRaw(14m);
        kama.UpdateRaw(14m);
        Check.Close(1034m / 81m, kama.Value);

        kama.UpdateRaw(14m);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Check.Close(353m / 27m, kama.Value);
    }

    [Fact]
    public void Constant_series_stays_on_the_constant_with_zero_efficiency()
    {
        KaufmanAdaptiveMovingAverage kama = new(period: 4, fastPeriod: 2, slowPeriod: 30);

        for (int i = 0; i < 20; i++)
        {
            kama.UpdateRaw(42.42m);
        }

        Assert.True(kama.IsInitialized);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Check.Close(42.42m, kama.Value);
    }

    [Fact]
    public void It_becomes_initialized_on_bar_period_plus_one()
    {
        KaufmanAdaptiveMovingAverage kama = new(period: 4, fastPeriod: 2, slowPeriod: 10);

        for (int i = 1; i <= 4; i++)
        {
            kama.UpdateRaw(100m + i);
            Assert.True(kama.HasInputs);
            Assert.False(kama.IsInitialized, $"after {i} inputs");
        }

        kama.UpdateRaw(105m);
        Assert.True(kama.IsInitialized);
    }

    [Fact]
    public void Period_of_one_initializes_on_second_input()
    {
        // N = 1, fast = 2 (2/3), slow = 3 (1/2).
        // Seed on 1st input [10] = 10.
        // 2nd input 14: |14 - 10| / |14 - 10| = 1 -> SC = 4/9 -> KAMA = 10 + 16/9.
        KaufmanAdaptiveMovingAverage kama = new(period: 1, fastPeriod: 2, slowPeriod: 3);

        kama.UpdateRaw(10m);
        Assert.False(kama.IsInitialized);

        kama.UpdateRaw(14m);
        Assert.True(kama.IsInitialized);
        Assert.Equal(1m, kama.EfficiencyRatio);
        Check.Close(10m + 16m / 9m, kama.Value);
    }

    [Fact]
    public void Bar_quote_and_trade_updates_feed_the_configured_price()
    {
        KaufmanAdaptiveMovingAverage fromBars = new(period: 2, fastPeriod: 2, slowPeriod: 3);
        fromBars.Update(Make.Bar(high: 11m, low: 9m, close: 10m));
        fromBars.Update(Make.Bar(high: 13m, low: 11m, close: 12m));
        fromBars.Update(Make.Bar(high: 12m, low: 9m, close: 10m));

        Assert.True(fromBars.IsInitialized);
        Assert.Equal(10.75m, fromBars.Value);

        KaufmanAdaptiveMovingAverage fromQuotes = new(period: 2, fastPeriod: 2, slowPeriod: 3, priceType: PriceType.Ask);
        fromQuotes.Update(Make.Quote(bid: 8m, ask: 10m));
        fromQuotes.Update(Make.Quote(bid: 8m, ask: 12m));
        fromQuotes.Update(Make.Quote(bid: 8m, ask: 10m));

        Assert.True(fromQuotes.IsInitialized);
        Assert.Equal(10.75m, fromQuotes.Value);

        KaufmanAdaptiveMovingAverage fromTrades = new(2, 2, 3);
        fromTrades.Update(Make.Trade(10m));
        fromTrades.Update(Make.Trade(12m));
        fromTrades.Update(Make.Trade(10m));
        Assert.Equal(10.75m, fromTrades.Value);
    }

    [Fact]
    public void Reset_clears_window_seed_and_outputs()
    {
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 2, slowPeriod: 3);
        kama.UpdateRaw(1000m);
        kama.UpdateRaw(2000m);
        kama.UpdateRaw(3000m);
        Assert.True(kama.IsInitialized);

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

    [Theory]
    [InlineData(0, 2, 30, "period")]
    [InlineData(-1, 2, 30, "period")]
    [InlineData(10, 0, 30, "fastPeriod")]
    [InlineData(10, -2, 30, "fastPeriod")]
    [InlineData(10, 2, 0, "slowPeriod")]
    [InlineData(10, 2, -5, "slowPeriod")]
    public void Periods_below_one_are_rejected_with_parameter_name(int period, int fastPeriod, int slowPeriod, string expectedParam)
    {
        ArgumentOutOfRangeException ex = Assert.Throws<ArgumentOutOfRangeException>(
            () => new KaufmanAdaptiveMovingAverage(period, fastPeriod, slowPeriod));

        Assert.Equal(expectedParam, ex.ParamName);
    }

    [Fact]
    public void Builtin_factory_creates_kama_with_defaults_and_custom_parameters()
    {
        BuiltinIndicatorFactory factory = new();

        IIndicator defaultIndicator = factory.Create("KAMA", new Dictionary<string, string>());
        KaufmanAdaptiveMovingAverage defaultKama = Assert.IsType<KaufmanAdaptiveMovingAverage>(defaultIndicator);
        Assert.Equal("KAMA(10,2,30)", defaultKama.Name);
        Assert.Equal(KaufmanAdaptiveMovingAverage.DefaultPeriod, defaultKama.Period);
        Assert.Equal(KaufmanAdaptiveMovingAverage.DefaultFastPeriod, defaultKama.FastPeriod);
        Assert.Equal(KaufmanAdaptiveMovingAverage.DefaultSlowPeriod, defaultKama.SlowPeriod);

        IIndicator customIndicator = factory.Create("kama", new Dictionary<string, string>
        {
            ["period"] = "2",
            ["fast"] = "2",
            ["slow"] = "3",
            ["priceType"] = "Bid",
        });
        KaufmanAdaptiveMovingAverage customKama = Assert.IsType<KaufmanAdaptiveMovingAverage>(customIndicator);
        Assert.Equal("KAMA(2,2,3)", customKama.Name);
        Assert.Equal(PriceType.Bid, customKama.PriceType);

        customKama.UpdateRaw(10m);
        customKama.UpdateRaw(12m);
        customKama.UpdateRaw(10m);
        Assert.Equal(10.75m, customKama.Value);
    }
}
