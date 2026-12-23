using Bytex.Core.Model;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// KAMA (Perry Kaufman): ER = |net change| / path over the lookback, SC = (ER * (fastest - slowest) + slowest)^2,
// K = K_prev + SC * (x - K_prev), seeded with the mean of the first window.
// The seed exists after `period` inputs but is not a finished KAMA: the first published value is on input period + 1.
// A window with no movement has efficiency 0 (slowest smoothing); ER is clamped to 1.
public class KaufmanAdaptiveMovingAverageTests
{
    [Fact]
    public void The_brief_examples_hold()
    {
        // Lookback 2, fast 2, slow 3: fastest = 2/3, slowest = 1/2.
        // [10, 10, 14]: seed (10 + 10)/2 = 10, ER = 4/4 = 1, SC = (2/3)^2 = 4/9 -> 10 + 4/9 * 4 = 10 + 16/9.
        KaufmanAdaptiveMovingAverage rising = new(2, 2, 3);
        foreach (decimal price in new[] { 10m, 10m, 14m })
        {
            rising.UpdateRaw(price);
        }

        Assert.Equal(1m, rising.EfficiencyRatio);
        Check.Close(4m / 9m, rising.SmoothingConstant);
        Check.Close(10m + 16m / 9m, rising.Value);

        // [10, 12, 10] on a fresh instance: seed (10 + 12)/2 = 11, ER = 0/2 = 0, SC = (1/2)^2 = 1/4
        // -> 11 + 1/4 * (10 - 11) = 10.75. A previous-close seed (TA-Lib's) would give 11.5 instead, so this
        // example is what pins the brief's SMA seed.
        KaufmanAdaptiveMovingAverage reversing = new(2, 2, 3);
        foreach (decimal price in new[] { 10m, 12m, 10m })
        {
            reversing.UpdateRaw(price);
        }

        Assert.Equal(0m, reversing.EfficiencyRatio);
        Check.Close(1m / 4m, reversing.SmoothingConstant);
        Check.Close(10.75m, reversing.Value);
    }

    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // n = 2, fast = 2, slow = 3: fastest = 2/3, slowest = 1/2, seed at index 1 = (10 + 10)/2 = 10.
        // index 2: ER = |14 - 10| / (|10 - 10| + |14 - 10|) = 1;   SC = (2/3)^2 = 4/9;
        //          K = 10 + 4/9 * 4 = 106/9
        // index 3: ER = |8 - 10| / (4 + 6) = 1/5;                SC = (1/5 * 1/6 + 1/2)^2 = (8/15)^2 = 64/225;
        //          K = 106/9 + 64/225 * (8 - 106/9) = 21674/2025
        // index 4: ER = |8 - 14| / (6 + 0) = 1;                  SC = 4/9;
        //          K = 21674/2025 + 4/9 * (8 - 21674/2025) = 173170/18225
        KaufmanAdaptiveMovingAverage kama = new(2, 2, 3);
        decimal[] inputs = [10m, 10m, 14m, 8m, 8m];
        decimal[] expected = [106m / 9m, 21674m / 2025m, 173170m / 18225m];

        for (int i = 0; i < inputs.Length; i++)
        {
            kama.UpdateRaw(inputs[i]);
            if (i >= 2)
            {
                Check.Close(expected[i - 2], kama.Value, because: $"index {i}");
            }
        }
    }

    [Theory]
    [InlineData(5)]
    [InlineData(10)]
    [InlineData(16)]
    public void From_the_first_textbook_value_on_it_matches_the_naive_reference(int period)
    {
        decimal[] closes = Series.Closes;
        decimal?[] want = Reference.Kama(closes, period, 2, 30);
        KaufmanAdaptiveMovingAverage kama = new(period);
        int compared = 0;

        for (int i = 0; i < closes.Length; i++)
        {
            kama.UpdateRaw(closes[i]);
            if (want[i] is { } expected)
            {
                Check.Close(expected, kama.Value, because: $"index {i}");
                compared++;
            }
        }

        Assert.Equal(closes.Length - period, compared);
    }

    [Fact]
    public void The_shared_series_matches_independently_computed_literals()
    {
        // 60-digit Python decimal values, derived from the brief's formula outside the engine, for the
        // period-10 run over Series.Closes. This anchors the naive-reference comparison above, which
        // shares the formula with the implementation, to values it cannot produce by agreement.
        decimal[] closes = Series.Closes;
        Dictionary<int, decimal> want = new()
        {
            [10] = 102.972478603064289188115577m,
            [25] = 93.008675783733608930194912m,
            [39] = 93.917086161051283551459322m,
        };
        KaufmanAdaptiveMovingAverage kama = new(10);
        int matched = 0;

        for (int i = 0; i < closes.Length; i++)
        {
            kama.UpdateRaw(closes[i]);
            if (want.TryGetValue(i, out decimal expected))
            {
                Check.Close(expected, kama.Value, because: $"index {i}");
                matched++;
            }
        }

        Assert.Equal(want.Count, matched);
        Assert.True(kama.IsInitialized);
    }

    [Fact]
    public void Efficiency_is_one_exactly_when_the_window_moved_monotonically()
    {
        decimal[][] series =
        [
            Series.Closes,
            [1m, 2m, 3m, 2m, 1m, 2m, 3m, 2m, 1m, 0m, -1m, 0m, 1m],
        ];

        foreach (decimal[] prices in series)
        {
            KaufmanAdaptiveMovingAverage kama = new(10);
            for (int i = 0; i < prices.Length; i++)
            {
                kama.UpdateRaw(prices[i]);
                if (!kama.IsInitialized)
                {
                    continue;
                }

                bool rising = true;
                bool falling = true;
                decimal path = 0m;
                for (int j = i - 9; j <= i; j++)
                {
                    decimal change = prices[j] - prices[j - 1];
                    rising &= change >= 0m;
                    falling &= change <= 0m;
                    path += Math.Abs(change);
                }

                // net == path exactly when every change has the same sign; a zero path is 0 by convention.
                bool full = path != 0m && (rising || falling);
                Assert.True(full == (kama.EfficiencyRatio == 1m),
                    $"index {i}: monotone {full}, ER {kama.EfficiencyRatio}");
            }
        }
    }

    [Theory]
    [InlineData(2)]
    [InlineData(10)]
    [InlineData(50)]
    public void A_long_run_matches_the_naive_reference_without_drift(int period)
    {
        const int length = 100_000;
        decimal[] prices = new decimal[length];
        decimal price = 100m;
        for (int i = 0; i < length; i++)
        {
            // Deterministic pseudo-random walk (no RNG state): a hash-like step in [-1.5, 1.5].
            price += ((i * 2654435761L >> 16) % 13 - 6) * 0.25m;
            prices[i] = price;
        }

        decimal?[] want = Reference.Kama(prices, period, 2, 30);
        KaufmanAdaptiveMovingAverage kama = new(period);
        decimal low = decimal.MaxValue;
        decimal high = decimal.MinValue;
        decimal lowConstant = Math.Min(2m / 3m, 2m / 31m);
        decimal highConstant = Math.Max(2m / 3m, 2m / 31m);

        for (int i = 0; i < length; i++)
        {
            kama.UpdateRaw(prices[i]);
            low = Math.Min(low, prices[i]);
            high = Math.Max(high, prices[i]);
            if (want[i] is not { } expected)
            {
                Assert.False(kama.IsInitialized, $"initialized at index {i}");
                continue;
            }

            Assert.True(kama.IsInitialized);
            // Relative tolerance: over 100k bars an absolute 1e-18 means something different at 1 and at 1000.
            Check.Close(expected, kama.Value, tolerance: Math.Max(Math.Abs(expected), 1m) * 0.000000000000000001m, because: $"index {i}");
            Assert.InRange(kama.EfficiencyRatio, 0m, 1m);
            Assert.InRange(kama.SmoothingConstant, lowConstant * lowConstant, highConstant * highConstant);
            // decimal cannot hold NaN or infinity and overflows throw, so reaching this line every bar is
            // the no-NaN/no-overflow half; the value staying in the seen range is the steady-state half.
            Assert.InRange(kama.Value, low, high);
        }

        Assert.True(kama.IsInitialized);
        Assert.Equal(length, kama.Count);
    }

    [Fact]
    public void Every_value_reported_as_initialized_equals_the_textbook_value()
    {
        decimal[] closes = Series.Closes;
        decimal?[] want = Reference.Kama(closes, 16, 2, 30);
        KaufmanAdaptiveMovingAverage kama = new(16);

        for (int i = 0; i < closes.Length; i++)
        {
            kama.UpdateRaw(closes[i]);
            if (kama.IsInitialized)
            {
                Assert.True(want[i].HasValue, $"initialized at index {i}, before the textbook value exists (index 16)");
                Check.Close(want[i]!.Value, kama.Value, because: $"index {i}");
            }
        }

        // Without this the loop above is vacuous if the flag never flips.
        Assert.True(kama.IsInitialized);
    }

    [Fact]
    public void It_is_not_initialized_before_the_lookback_plus_one()
    {
        KaufmanAdaptiveMovingAverage kama = new(9);
        for (int i = 1; i <= 9; i++)
        {
            kama.UpdateRaw(i);
            Assert.True(kama.HasInputs);
            Assert.False(kama.IsInitialized, $"after {i} inputs");
        }

        // The mean of the first window is held as the seed, but it is not yet a KAMA.
        Assert.Equal(45m / 9m, kama.Value);
        Assert.Equal(0m, kama.EfficiencyRatio);
    }

    [Fact]
    public void It_is_initialized_on_exactly_the_lookback_plus_one_th_input()
    {
        KaufmanAdaptiveMovingAverage kama = new(9);
        for (int i = 1; i <= 10; i++)
        {
            kama.UpdateRaw(i);
        }

        Assert.True(kama.IsInitialized);
        Assert.Equal(10, kama.Count);
        // Seed 5, ER 1, SC 4/9 -> 5 + 4/9 * (10 - 5) = 65/9.
        Check.Close(65m / 9m, kama.Value);
    }

    [Fact]
    public void A_zero_length_price_path_has_efficiency_zero()
    {
        KaufmanAdaptiveMovingAverage kama = new(10);
        for (int i = 0; i < 50; i++)
        {
            kama.UpdateRaw(42.42m);
        }

        Assert.True(kama.IsInitialized);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Check.Close((2m / 31m) * (2m / 31m), kama.SmoothingConstant);
        Assert.Equal(42.42m, kama.Value);
    }

    [Fact]
    public void A_single_jump_inside_the_window_is_full_efficiency()
    {
        KaufmanAdaptiveMovingAverage kama = new(10);
        for (int i = 0; i < 20; i++)
        {
            kama.UpdateRaw(5m);
        }

        kama.UpdateRaw(100m); // index 20: the window is 5 ... 5, 100
        Assert.Equal(1m, kama.EfficiencyRatio);
        Check.Close(425m / 9m, kama.Value);

        for (int i = 21; i <= 30; i++)
        {
            kama.UpdateRaw(100m); // index 30: the jump has left the window, every change inside it is zero
        }

        Assert.Equal(0m, kama.EfficiencyRatio);
        Check.Close(99.735035857888414979106346m, kama.Value);
    }

    [Fact]
    public void On_a_monotonic_series_the_efficiency_and_constant_are_maximal()
    {
        KaufmanAdaptiveMovingAverage kama = new(10);
        for (int i = 1; i <= 40; i++)
        {
            kama.UpdateRaw(i);
            if (i == 11)
            {
                Check.Close(143m / 18m, kama.Value); // seed 5.5 + 4/9 * 5.5
            }

            if (kama.IsInitialized)
            {
                Assert.Equal(1m, kama.EfficiencyRatio);
                Check.Close(4m / 9m, kama.SmoothingConstant);
            }
        }

        Check.Close(38.749999928598356575929916m, kama.Value);
    }

    [Fact]
    public void A_period_of_one_uses_the_single_change()
    {
        KaufmanAdaptiveMovingAverage rising = new(1);
        rising.UpdateRaw(10m);
        Assert.False(rising.IsInitialized);
        rising.UpdateRaw(20m);
        Assert.True(rising.IsInitialized);
        Assert.Equal(1m, rising.EfficiencyRatio);
        Check.Close(130m / 9m, rising.Value); // seed 10 + 4/9 * 10

        KaufmanAdaptiveMovingAverage flat = new(1);
        flat.UpdateRaw(10m);
        flat.UpdateRaw(10m);
        Assert.Equal(0m, flat.EfficiencyRatio);
        Check.Close((2m / 31m) * (2m / 31m), flat.SmoothingConstant);
        Assert.Equal(10m, flat.Value);
    }

    [Fact]
    public void Fast_equal_to_slow_is_an_ema_with_that_constant()
    {
        // Both endpoints are the same constant, so SC is constant and KAMA is exactly an EMA seeded with the
        // mean of the first window; the hand EMA below is written straight from that definition.
        decimal[] closes = Series.Closes;
        const int period = 5;
        const int fast = 5;
        decimal alpha = (2m / (fast + 1m)) * (2m / (fast + 1m));
        decimal ema = closes.Take(period).Sum() / period;
        KaufmanAdaptiveMovingAverage kama = new(period, fast, fast);

        for (int i = 0; i < closes.Length; i++)
        {
            kama.UpdateRaw(closes[i]);
            if (i >= period)
            {
                ema += alpha * (closes[i] - ema);
                Check.Close(ema, kama.Value, because: $"index {i}");
            }
        }
    }

    [Theory]
    [InlineData(2, 30)]
    [InlineData(30, 2)] // the endpoints may be given in either order; the bounds follow min/max
    public void The_smoothing_constant_stays_between_the_two_constants(int fast, int slow)
    {
        decimal fastest = 2m / (fast + 1m);
        decimal slowest = 2m / (slow + 1m);
        decimal low = Math.Min(fastest, slowest);
        decimal high = Math.Max(fastest, slowest);
        KaufmanAdaptiveMovingAverage kama = new(10, fast, slow);
        int published = 0;

        foreach (decimal close in Series.Closes)
        {
            kama.UpdateRaw(close);
            if (!kama.IsInitialized)
            {
                continue;
            }

            published++;
            Assert.InRange(kama.EfficiencyRatio, 0m, 1m);
            Assert.True(kama.SmoothingConstant >= low * low - Check.Tolerance, $"SC {kama.SmoothingConstant} below {low * low}");
            Assert.True(kama.SmoothingConstant <= high * high + Check.Tolerance, $"SC {kama.SmoothingConstant} above {high * high}");
        }

        Assert.Equal(Series.Closes.Length - 10, published);
    }

    [Fact]
    public void It_is_translation_and_scale_equivariant()
    {
        decimal[] closes = Series.Closes;
        KaufmanAdaptiveMovingAverage plain = new(10);
        KaufmanAdaptiveMovingAverage scaled = new(10);
        KaufmanAdaptiveMovingAverage shifted = new(10);

        for (int i = 0; i < closes.Length; i++)
        {
            plain.UpdateRaw(closes[i]);
            scaled.UpdateRaw(3m * closes[i]);
            shifted.UpdateRaw(closes[i] + 100m);
            if (plain.IsInitialized)
            {
                Check.Close(3m * plain.Value, scaled.Value, because: $"scale, index {i}");
                Check.Close(plain.Value + 100m, shifted.Value, because: $"shift, index {i}");
            }
        }
    }

    [Fact]
    public void Quotes_contribute_the_configured_side()
    {
        KaufmanAdaptiveMovingAverage fromQuotes = new(3, priceType: PriceType.Ask);
        KaufmanAdaptiveMovingAverage fromRaw = new(3);
        decimal[] asks = [101m, 103m, 102m, 106m, 105m];

        for (int i = 0; i < asks.Length; i++)
        {
            fromQuotes.Update(Make.Quote(bid: asks[i] - 2m, ask: asks[i]));
            fromRaw.UpdateRaw(asks[i]);
            Check.Close(fromRaw.Value, fromQuotes.Value, because: $"index {i}");
            Assert.Equal(fromRaw.IsInitialized, fromQuotes.IsInitialized);
        }
    }

    [Fact]
    public void Reset_clears_the_windows_and_the_adaptive_state()
    {
        KaufmanAdaptiveMovingAverage kama = new(5);
        List<decimal> first = [];
        foreach (decimal close in Series.Closes.Take(20))
        {
            kama.UpdateRaw(close);
            first.Add(kama.Value);
        }

        kama.Reset();

        Assert.False(kama.HasInputs);
        Assert.False(kama.IsInitialized);
        Assert.Equal(0m, kama.Value);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Assert.Equal(0m, kama.SmoothingConstant);
        Assert.Equal(0, kama.Count);

        List<decimal> second = [];
        foreach (decimal close in Series.Closes.Take(20))
        {
            kama.UpdateRaw(close);
            second.Add(kama.Value);
        }

        Assert.Equal(first, second);
    }

    [Fact]
    public void Each_period_below_one_is_rejected()
    {
        Assert.Equal("period", Assert.Throws<ArgumentOutOfRangeException>(() => new KaufmanAdaptiveMovingAverage(0)).ParamName);
        Assert.Equal("fastPeriod", Assert.Throws<ArgumentOutOfRangeException>(() => new KaufmanAdaptiveMovingAverage(10, 0)).ParamName);
        Assert.Equal("slowPeriod", Assert.Throws<ArgumentOutOfRangeException>(() => new KaufmanAdaptiveMovingAverage(10, 2, 0)).ParamName);
        Assert.Equal("slowPeriod", Assert.Throws<ArgumentOutOfRangeException>(() => new KaufmanAdaptiveMovingAverage(10, 2, -3)).ParamName);
    }

    [Fact]
    public void An_absurd_period_is_rejected_as_out_of_range()
    {
        // period + 1 overflows an int; the constructor reports the argument, not an OverflowException.
        ArgumentOutOfRangeException error = Assert.Throws<ArgumentOutOfRangeException>(() => new KaufmanAdaptiveMovingAverage(int.MaxValue));
        Assert.Equal("period", error.ParamName);
    }

    [Fact]
    public void Negative_and_zero_crossing_prices_match_the_reference()
    {
        decimal[] prices = [-5m, 5m, -5m, 5m, 0m, -10m, 2.5m, 0m, 2.5m, -2.5m, 7m, -7m, 0m];
        decimal?[] want = Reference.Kama(prices, 3, 2, 5);
        KaufmanAdaptiveMovingAverage kama = new(3, 2, 5);

        for (int i = 0; i < prices.Length; i++)
        {
            kama.UpdateRaw(prices[i]);
            if (want[i] is { } expected)
            {
                Check.Close(expected, kama.Value, because: $"index {i}");
            }
        }

        // Last value computed outside C# at 60 digits: -0.4380334444946319700805968177...
        Check.Close(-0.438033444494631970080596818m, kama.Value);
    }

    [Theory]
    [InlineData("0.00000001")]
    [InlineData("1000000000000")]
    public void Extreme_magnitudes_keep_the_same_relative_result(string scaleText)
    {
        decimal scale = Series.Parse(scaleText)[0];
        decimal[] prices = [3m, -2m, 5m, 0m, -4m, 8m, -1m, 2m, -6m, 7m, 0m, 4m];
        KaufmanAdaptiveMovingAverage plain = new(4, 2, 6);
        KaufmanAdaptiveMovingAverage extreme = new(4, 2, 6);

        for (int i = 0; i < prices.Length; i++)
        {
            plain.UpdateRaw(prices[i]);
            extreme.UpdateRaw(prices[i] * scale);
            if (plain.IsInitialized)
            {
                decimal expected = plain.Value * scale;
                // Relative only: an absolute 1e-18 term would dominate at 1e-8 and prove nothing there.
                if (expected == 0m)
                {
                    Assert.Equal(0m, extreme.Value);
                }
                else
                {
                    Check.Close(expected, extreme.Value, tolerance: Math.Abs(expected) * 0.00000000000000000001m, because: $"index {i}");
                }
            }
        }
    }

    [Fact]
    public void The_value_stays_within_the_prices_it_has_seen()
    {
        decimal[][] series =
        [
            Series.Closes,
            [-5m, 5m, -5m, 5m, 0m, -10m, 2.5m, 0m, 2.5m, -2.5m, 7m, -7m, 0m],
        ];

        foreach (decimal[] prices in series)
        {
            KaufmanAdaptiveMovingAverage kama = new(4, 2, 6);
            decimal low = decimal.MaxValue;
            decimal high = decimal.MinValue;
            foreach (decimal price in prices)
            {
                low = Math.Min(low, price);
                high = Math.Max(high, price);
                kama.UpdateRaw(price);
                if (kama.IsInitialized)
                {
                    // Each step is a convex combination of the previous value and the new price.
                    Assert.True(kama.Value >= low - Check.Tolerance && kama.Value <= high + Check.Tolerance,
                        $"{kama.Value} outside [{low}, {high}]");
                }
            }
        }
    }
}
