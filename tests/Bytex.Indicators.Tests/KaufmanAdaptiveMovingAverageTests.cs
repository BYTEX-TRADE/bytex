using System.Globalization;
using Bytex.Core.Indicators;
using Bytex.Core.Model;
using Bytex.Core.Model.Primitives;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Kaufman's adaptive moving average (KAMA), read from the published definition and the starter issue
// (.github/hackathon/issues/kama.md):
//
//   ER[i]   = |close[i] - close[i - N]| / sum(|close[k] - close[k - 1]|, k = i - N + 1 .. i)
//   SC[i]   = (ER[i] * (2 / (F + 1) - 2 / (S + 1)) + 2 / (S + 1))^2
//   KAMA[i] = KAMA[i - 1] + SC[i] * (close[i] - KAMA[i - 1])
//
// Three conventions fix the answers where libraries differ:
//   1. Warm-up: the first N prices seed the average with their mean (the issue: "Seed with the mean of the first
//      window"), so IsInitialized turns on with the (N + 1)-th price, the first that has a full lookback of moves.
//   2. A price path of zero length has efficiency 0 (the issue: "A zero-length price path has efficiency 0"), so
//      SC = slowSC^2 and the average does not move - the TA-Lib behaviour.
//   3. Expected values in the tables are the independent 18-digit fixed-point reference of the team (Fo, kama-v2,
//      downloads/tg-startup/msg-587-kama-v2-seed-sma.md: seed = SMA(bar 0..9), matching the issue), which was also
//      checked row for row against a 60-significant-digit recomputation. That document prints ER to 4 decimal
//      places and SC and KAMA to 6; the ER arrays below carry the same values to 6 places so every column can be
//      asserted at 1e-6. Its seed rows are checked too: Case A KAMA[9] = 101.560000, Case B = 100.000000,
//      Case C = 104.500000. (The earlier kama-v1 table seeded with the last close instead of the mean and has been
//      superseded by v2.)
public class KaufmanAdaptiveMovingAverageTests
{
    private const decimal TableTolerance = 0.000001m;

    [Fact]
    public void A_straight_line_gives_efficiency_one_and_ten_plus_sixteen_ninths()
    {
        // The issue's worked example: lookback 2, fast 2, slow 3; prices 10, 10, 14.
        // fast SC = 2/3, slow SC = 2/4 = 1/2; ER = |14 - 10| / (|10 - 10| + |14 - 10|) = 1.
        // SC = (1 * (2/3 - 1/2) + 1/2)^2 = 4/9. Seed = mean(10, 10) = 10; KAMA = 10 + 4/9 * (14 - 10) = 10 + 16/9.
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 2, slowPeriod: 3);

        kama.UpdateRaw(10m);
        kama.UpdateRaw(10m);
        Assert.True(kama.HasInputs);
        Assert.False(kama.IsInitialized); // the seed window is complete, but no lookback of moves exists yet
        Check.Close(10m, kama.Value);

        kama.UpdateRaw(14m);
        Assert.True(kama.IsInitialized);
        Check.Close(1m, kama.EfficiencyRatio);
        Check.Close(4m / 9m, kama.SmoothingConstant);
        Check.Close(10m + 16m / 9m, kama.Value);
    }

    [Fact]
    public void A_zero_efficiency_path_leaves_three_quarters_of_the_gap()
    {
        // The issue's second example: a fresh instance receiving 10, 12, 10 has efficiency 0 and produces 10.75.
        // Seed = mean(10, 12) = 11; ER = |10 - 10| / (|12 - 10| + |10 - 12|) = 0; SC = (2/4)^2 = 1/4.
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 2, slowPeriod: 3);
        kama.UpdateRaw(10m);
        kama.UpdateRaw(12m);
        Assert.False(kama.IsInitialized);
        Check.Close(11m, kama.Value);

        kama.UpdateRaw(10m);
        Assert.True(kama.IsInitialized);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Assert.Equal(0.25m, kama.SmoothingConstant);
        Assert.Equal(10.75m, kama.Value);
    }

    [Fact]
    public void Case_A_trending_noisy_prices_match_the_reference_table()
    {
        decimal[] prices = Series.Parse(
            "100.00 100.50 100.20 101.10 101.60 101.20 102.30 102.80 102.40 103.50 104.10 103.70 104.90 105.60 105.10 " +
            "106.30 107.00 106.50 107.80 108.60 108.20 109.40 110.10 109.70 111.00");
        decimal[] er = Series.Parse(
            "0.650794 0.516129 0.661972 0.652174 0.507246 0.662338 0.643836 0.506849 0.658537 0.645570 " +
            "0.532468 0.670588 0.650000 0.532468 0.694118");
        decimal[] sc = Series.Parse(
            "0.208294 0.140853 0.214483 0.209053 0.136867 0.214687 0.204487 0.136690 0.212571 0.205432 " +
            "0.148334 0.219315 0.207858 0.148334 0.232786");
        decimal[] kama = Series.Parse(
            "102.089066 102.315970 102.870200 103.440872 103.667952 104.233018 104.798829 105.031361 105.619894 106.232103 " +
            "106.524010 107.154759 107.766949 108.053687 108.739548");

        AssertTable(prices, er, sc, kama, firstBar: 10, seed: 101.56m);
    }

    [Fact]
    public void Case_B_flat_prices_hold_the_seed_at_zero_efficiency()
    {
        decimal[] prices = [.. Enumerable.Repeat(100.00m, 25)];
        decimal[] er = [.. Enumerable.Repeat(0m, 15)];
        decimal[] sc = [.. Enumerable.Repeat(0.004162m, 15)];
        decimal[] kama = [.. Enumerable.Repeat(100.00m, 15)];

        AssertTable(prices, er, sc, kama, firstBar: 10, seed: 100m);
    }

    [Fact]
    public void Case_C_strong_trend_and_reversal_match_the_reference_table()
    {
        decimal[] prices = Series.Parse(
            "100.00 101.00 102.00 103.00 104.00 105.00 106.00 107.00 108.00 109.00 110.00 111.00 112.00 113.00 " +
            "114.00 115.00 116.00 117.00 118.00 118.00 112.00 108.00 105.00 103.00 102.00 101.00 100.50");
        decimal[] er = Series.Parse(
            "1.000000 1.000000 1.000000 1.000000 1.000000 1.000000 1.000000 1.000000 1.000000 1.000000 " +
            "0.142857 0.176471 0.368421 0.500000 0.600000 0.700000 0.794872");
        decimal[] sc = Series.Parse(
            "0.444444 0.444444 0.444444 0.444444 0.444444 0.444444 0.444444 0.444444 0.444444 0.444444 " +
            "0.022662 0.029165 0.082003 0.133657 0.181311 0.236217 0.295010");
        decimal[] kama = Series.Parse(
            "106.944444 108.746914 110.192730 111.440405 112.578003 113.654446 114.696915 115.720508 116.733616 117.296453 " +
            "117.176427 116.908796 115.932243 114.203757 111.991080 109.394801 106.770742");

        AssertTable(prices, er, sc, kama, firstBar: 10, seed: 104.5m);
    }

    [Fact]
    public void The_first_window_seeds_the_mean_and_initialization_waits_for_one_more_price()
    {
        KaufmanAdaptiveMovingAverage kama = new(5, 2, 30);
        decimal[] prices = [10m, 20m, 30m, 40m, 56m]; // mean 31.2

        for (int i = 0; i < prices.Length; i++)
        {
            kama.UpdateRaw(prices[i]);
            Assert.True(kama.HasInputs);
            Assert.False(kama.IsInitialized, $"after {i + 1} prices");
        }

        Assert.Equal(5, kama.Count);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Assert.Equal(0m, kama.SmoothingConstant);
        Check.Close(31.2m, kama.Value);

        kama.UpdateRaw(56m);

        Assert.True(kama.IsInitialized);
        Assert.Equal(6, kama.Count);
    }

    [Fact]
    public void A_period_of_one_seeds_on_the_first_price_and_smooths_the_first_move()
    {
        KaufmanAdaptiveMovingAverage kama = new(1, 2, 3);

        kama.UpdateRaw(10m);
        Assert.True(kama.HasInputs);
        Assert.False(kama.IsInitialized);
        Assert.Equal(10m, kama.Value);

        kama.UpdateRaw(13m);
        Assert.True(kama.IsInitialized);
        Check.Close(1m, kama.EfficiencyRatio);           // |13 - 10| / |13 - 10|
        Check.Close(4m / 9m, kama.SmoothingConstant);    // (2 / (2 + 1))^2
        Check.Close(10m + 4m / 3m, kama.Value);          // 10 + 4/9 * (13 - 10) = 10 + 4/3

        kama.UpdateRaw(13m);
        Assert.Equal(0m, kama.EfficiencyRatio);          // the single step did not move
        Assert.Equal(0.25m, kama.SmoothingConstant);     // (2 / (3 + 1))^2
        Check.Close(10m + 4m / 3m + 0.25m * (13m - (10m + 4m / 3m)), kama.Value); // settles towards the repeated price
    }

    [Theory]
    [InlineData(2, 2, 3)]
    [InlineData(5, 2, 30)]
    [InlineData(10, 2, 30)]
    [InlineData(10, 5, 5)]
    public void From_the_first_smoothed_value_on_it_matches_the_naive_reference(int period, int fast, int slow)
    {
        decimal[] closes = Series.Closes;
        decimal?[] want = Reference.Kama(closes, period, fast, slow);
        KaufmanAdaptiveMovingAverage kama = new(period, fast, slow);
        int compared = 0;

        for (int i = 0; i < closes.Length; i++)
        {
            kama.UpdateRaw(closes[i]);
            if (want[i] is { } expected)
            {
                Assert.True(kama.IsInitialized, $"index {i}");
                Check.Close(expected, kama.Value, because: $"index {i}");
                compared++;
            }
            else
            {
                Assert.False(kama.IsInitialized, $"index {i}");
            }
        }

        Assert.Equal(closes.Length - period, compared);
    }

    [Fact]
    public void Reset_clears_every_piece_of_state_and_the_replay_is_bit_identical()
    {
        KaufmanAdaptiveMovingAverage kama = new(3, 2, 5);

        (decimal Value, decimal Er, decimal Sc, bool Initialized)[] first = Run(kama, Series.Closes);
        kama.Reset();

        Assert.False(kama.HasInputs);
        Assert.False(kama.IsInitialized);
        Assert.Equal(0m, kama.Value);
        Assert.Equal(0, kama.Count);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Assert.Equal(0m, kama.SmoothingConstant);
        Assert.All(Check.Outputs(kama), value => Assert.Equal(0m, value));

        (decimal Value, decimal Er, decimal Sc, bool Initialized)[] second = Run(kama, Series.Closes);

        Assert.Equal(first, second);
        Assert.True(second[^1].Initialized);
    }

    [Fact]
    public void Bars_quotes_trades_and_raw_values_feed_the_same_average()
    {
        decimal[] prices = Series.Closes;
        KaufmanAdaptiveMovingAverage raw = new(6, 2, 10);
        KaufmanAdaptiveMovingAverage bars = new(6, 2, 10);
        KaufmanAdaptiveMovingAverage quotes = new(6, 2, 10);
        KaufmanAdaptiveMovingAverage trades = new(6, 2, 10);

        for (int i = 0; i < prices.Length; i++)
        {
            raw.UpdateRaw(prices[i]);
            bars.Update(Make.Bar(prices[i], prices[i], prices[i], ts: Make.Epoch2024.AddNanos(i * UnixNanos.NanosPerHour)));
            quotes.Update(Make.Quote(prices[i], prices[i]));
            trades.Update(Make.Trade(prices[i]));

            Assert.Equal(raw.Value, bars.Value);
            Assert.Equal(raw.Value, quotes.Value);
            Assert.Equal(raw.Value, trades.Value);
            Assert.Equal(raw.EfficiencyRatio, bars.EfficiencyRatio);
            Assert.Equal(raw.SmoothingConstant, quotes.SmoothingConstant);
            Assert.Equal(raw.IsInitialized, trades.IsInitialized);
        }

        Assert.True(raw.IsInitialized);
    }

    [Fact]
    public void Quotes_contribute_the_configured_side()
    {
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 2, slowPeriod: 3, priceType: PriceType.Ask);

        kama.Update(Make.Quote(bid: 10m, ask: 12m));
        kama.Update(Make.Quote(bid: 10m, ask: 12m));
        kama.Update(Make.Quote(bid: 10m, ask: 14m));

        // Seed = mean(12, 12) = 12; change 2 over path 2 -> ER 1 -> SC 4/9 -> 12 + 4/9 * 2 = 12 + 8/9.
        Assert.True(kama.IsInitialized);
        Check.Close(12m + 8m / 9m, kama.Value);
    }

    [Fact]
    public void The_factory_builds_the_same_indicator_from_string_parameters()
    {
        IIndicator created = new BuiltinIndicatorFactory().Create("kama",
            new Dictionary<string, string> { ["period"] = "2", ["fast"] = "2", ["slow"] = "3", ["priceType"] = "bid" });

        KaufmanAdaptiveMovingAverage kama = Assert.IsType<KaufmanAdaptiveMovingAverage>(created);
        Assert.Equal("KAMA(2,2,3)", kama.Name);
        Assert.Equal(2, kama.Period);
        Assert.Equal(2, kama.FastPeriod);
        Assert.Equal(3, kama.SlowPeriod);
        Assert.Equal(PriceType.Bid, kama.PriceType);
    }

    [Fact]
    public void Fast_and_slow_constants_are_the_ema_constants_of_their_periods()
    {
        KaufmanAdaptiveMovingAverage kama = new();

        Assert.Equal("KAMA(10,2,30)", kama.Name);
        Assert.Equal(10, kama.Period);
        Assert.Equal(2, kama.FastPeriod);
        Assert.Equal(30, kama.SlowPeriod);
        Assert.Equal(new ExponentialMovingAverage(2).Alpha, kama.FastSc);
        Assert.Equal(new ExponentialMovingAverage(30).Alpha, kama.SlowSc);
    }

    [Theory]
    [InlineData(0, 2, 30, "period")]
    [InlineData(-1, 2, 30, "period")]
    [InlineData(10, 0, 30, "fastPeriod")]
    [InlineData(10, -2, 30, "fastPeriod")]
    [InlineData(10, 2, 0, "slowPeriod")]
    [InlineData(10, 2, -1, "slowPeriod")]
    public void A_period_below_one_is_rejected_under_its_own_name(int period, int fastPeriod, int slowPeriod, string parameter)
    {
        ArgumentOutOfRangeException error = Assert.Throws<ArgumentOutOfRangeException>(() => new KaufmanAdaptiveMovingAverage(period, fastPeriod, slowPeriod));

        Assert.Equal(parameter, error.ParamName);
    }

    [Fact]
    public void A_constant_series_stays_on_the_constant()
    {
        KaufmanAdaptiveMovingAverage kama = new(3, 2, 5);
        for (int i = 0; i < 12; i++)
        {
            kama.UpdateRaw(42.42m);
            Assert.True(kama.HasInputs);
        }

        Assert.True(kama.IsInitialized);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Check.Close(2m / 6m * (2m / 6m), kama.SmoothingConstant); // (2 / (5 + 1))^2
        Assert.Equal(42.42m, kama.Value);
    }

    [Fact]
    public void Alternating_prices_net_to_zero_efficiency_and_the_slow_constant()
    {
        // Period 2, fast 2, slow 3. 10, 20, 10, 20, ...: each lookback nets to zero over a path of 20, so ER = 0
        // and SC = (2/4)^2 = 1/4.
        KaufmanAdaptiveMovingAverage kama = new(2, 2, 3);
        kama.UpdateRaw(10m);
        kama.UpdateRaw(20m); // seed = 15
        Check.Close(15m, kama.Value);

        kama.UpdateRaw(10m); // 15 + 0.25 * (10 - 15) = 13.75
        Assert.Equal(0m, kama.EfficiencyRatio);
        Assert.Equal(0.25m, kama.SmoothingConstant);
        Assert.Equal(13.75m, kama.Value);

        kama.UpdateRaw(20m); // 13.75 + 0.25 * (20 - 13.75) = 15.3125
        Assert.Equal(0m, kama.EfficiencyRatio);
        Assert.Equal(15.3125m, kama.Value);
    }

    [Fact]
    public void An_unchanged_price_leaves_the_average_bit_for_bit()
    {
        KaufmanAdaptiveMovingAverage kama = new(2, 2, 3);
        kama.UpdateRaw(10m);
        kama.UpdateRaw(12m);
        kama.UpdateRaw(10m); // seed 11, ER 0 -> 10.75
        decimal before = kama.Value;

        kama.UpdateRaw(before); // the new price equals the average: the gap is zero, so nothing may drift

        Assert.Equal(before, kama.Value);
        Assert.True(kama.EfficiencyRatio > 0m);
    }

    [Fact]
    public void On_a_steady_rise_the_average_rises_every_bar_and_trails_by_one_over_sc_minus_one()
    {
        // A unit ramp keeps ER = 1 once initialized, so SC = (2/3)^2 = 4/9 and an exponential average settles
        // (1 - SC) / SC = 5/4 below the price.
        KaufmanAdaptiveMovingAverage kama = new(5, 2, 30);
        decimal previous = 0m;

        for (int i = 1; i <= 40; i++)
        {
            kama.UpdateRaw(i);
            if (kama.IsInitialized)
            {
                Assert.Equal(1m, kama.EfficiencyRatio);
                Check.Close(4m / 9m, kama.SmoothingConstant);
                Assert.True(kama.Value > previous, $"bar {i}");
                previous = kama.Value;
            }
        }

        Assert.True(kama.Value < 40m);
        Check.Close(40m - 5m / 4m, kama.Value, TableTolerance);
    }

    [Fact]
    public void Efficiency_stays_within_zero_and_one_and_the_constant_between_slow_and_fast()
    {
        KaufmanAdaptiveMovingAverage kama = new(6, 2, 10);

        foreach (decimal price in Series.Closes)
        {
            kama.UpdateRaw(price);
            if (kama.IsInitialized)
            {
                Assert.InRange(kama.EfficiencyRatio, 0m, 1m);
                Assert.InRange(kama.SmoothingConstant, kama.SlowSc * kama.SlowSc, kama.FastSc * kama.FastSc);
            }
        }

        Assert.True(kama.IsInitialized);
    }

    [Theory]
    [InlineData("1e-12")]
    [InlineData("1e-9")]
    [InlineData("1e9")]
    [InlineData("1e12")]
    public void Extreme_scales_match_the_naive_reference(string unitText)
    {
        decimal unit = decimal.Parse(unitText, NumberStyles.Float, CultureInfo.InvariantCulture);
        decimal[] prices = [.. Series.Closes.Take(24).Select(close => close * unit)];
        decimal?[] want = Reference.Kama(prices, 4, 2, 8);
        KaufmanAdaptiveMovingAverage kama = new(4, 2, 8);

        for (int i = 0; i < prices.Length; i++)
        {
            kama.UpdateRaw(prices[i]);
            if (want[i] is { } expected)
            {
                Check.Close(expected, kama.Value, tolerance: (Math.Abs(expected) * 1e-15m) + 1e-28m, because: $"index {i} at {unitText}");
            }
        }

        Assert.True(kama.IsInitialized);
    }

    [Fact]
    public void Shifting_every_price_shifts_the_average_by_the_same_amount()
    {
        decimal[] prices = Series.Closes;
        KaufmanAdaptiveMovingAverage plain = new(6, 2, 10);
        KaufmanAdaptiveMovingAverage shifted = new(6, 2, 10);
        const decimal shift = 1000m;

        for (int i = 0; i < prices.Length; i++)
        {
            plain.UpdateRaw(prices[i]);
            shifted.UpdateRaw(prices[i] + shift);

            Assert.Equal(plain.EfficiencyRatio, shifted.EfficiencyRatio);
            Assert.Equal(plain.SmoothingConstant, shifted.SmoothingConstant);
            if (plain.Count >= plain.Period)
            {
                // The seed window is complete (possibly not yet smoothed): every value carries the shift.
                Check.Close(plain.Value + shift, shifted.Value, because: $"index {i}");
            }
        }

        Assert.True(shifted.IsInitialized);
    }

    private static void AssertTable(decimal[] prices, decimal[] er, decimal[] sc, decimal[] kama, int firstBar, decimal seed)
    {
        KaufmanAdaptiveMovingAverage indicator = new(period: 10, fastPeriod: 2, slowPeriod: 30);
        Assert.Equal(prices.Length - firstBar, er.Length);
        Assert.Equal(er.Length, sc.Length);
        Assert.Equal(er.Length, kama.Length);

        for (int i = 0; i < prices.Length; i++)
        {
            indicator.UpdateRaw(prices[i]);
            if (i < firstBar)
            {
                Assert.False(indicator.IsInitialized, $"bar {i} is inside the seed window");
                if (i == firstBar - 1)
                {
                    Check.Close(seed, indicator.Value, TableTolerance, "seed: mean of the first window");
                }

                continue;
            }

            int row = i - firstBar;
            Assert.True(indicator.IsInitialized, $"bar {i}");
            Check.Close(er[row], indicator.EfficiencyRatio, TableTolerance, $"ER at bar {i}");
            Check.Close(sc[row], indicator.SmoothingConstant, TableTolerance, $"SC at bar {i}");
            Check.Close(kama[row], indicator.Value, TableTolerance, $"KAMA at bar {i}");
        }
    }

    private static (decimal Value, decimal Er, decimal Sc, bool Initialized)[] Run(KaufmanAdaptiveMovingAverage kama, IReadOnlyList<decimal> prices)
    {
        (decimal Value, decimal Er, decimal Sc, bool Initialized)[] states = new (decimal Value, decimal Er, decimal Sc, bool Initialized)[prices.Count];
        for (int i = 0; i < prices.Count; i++)
        {
            kama.UpdateRaw(prices[i]);
            states[i] = (kama.Value, kama.EfficiencyRatio, kama.SmoothingConstant, kama.IsInitialized);
        }

        return states;
    }
}
