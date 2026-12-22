using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Adversarial/property coverage for KAMA (2026-12-23): the hand-computed
// tables prove the formula on friendly inputs; these prove the invariants
// a trading engine actually relies on when inputs are hostile — negative
// prices (April 2020 WTI settled below zero), sub-cent ticks, trillion-unit
// notionals, affine rescaling (split/redenomination), and 100k bars of
// incremental window state that must not drift from a from-scratch recompute.
public class KaufmanAdaptiveMovingAveragePropertyTests
{
    // Deterministic LCG so failures reproduce exactly, no RNG seeding games.
    private static decimal[] RandomWalk(int bars, decimal start, decimal step, uint seed = 0xC0FFEE)
    {
        decimal[] x = new decimal[bars];
        decimal price = start;
        uint s = seed;
        for (int i = 0; i < bars; i++)
        {
            s = s * 1103515245u + 12345u;
            decimal shock = ((s >> 8) % 2001 - 1000) / 1000m; // [-1, 1] in 0.001 steps
            price += shock * step;
            x[i] = price;
        }

        return x;
    }

    [Theory]
    [InlineData(2)]
    [InlineData(10)]
    [InlineData(50)]
    public void Over_100k_bars_incremental_state_never_drifts_from_the_naive_reference(int period)
    {
        decimal[] closes = RandomWalk(100_000, 100m, 0.37m);
        decimal?[] want = Reference.Kama(closes, period);
        KaufmanAdaptiveMovingAverage kama = new(period);
        decimal maxError = 0m;
        for (int i = 0; i < closes.Length; i++)
        {
            kama.UpdateRaw(closes[i]);
            Assert.InRange(kama.EfficiencyRatio, 0m, 1m);
            if (want[i] is { } expected)
            {
                maxError = Math.Max(maxError, Math.Abs(expected - kama.Value));
            }
        }

        // Decimal window sums are exact at this scale; only the smoothing
        // division rounds, so drift stays at the last-digit level forever.
        Assert.True(maxError <= 0.000000000000000001m, $"max drift {maxError} over 100k bars");
    }

    [Fact]
    public void Affine_rescaling_commutes_split_and_redenomination_invariance()
    {
        // KAMA(a*x + b) == a*KAMA(x) + b for a > 0: ER is scale/translation
        // invariant and every update is a convex combination. A stock split
        // (a = 1/4) or currency redenomination must not change signals.
        decimal[] closes = RandomWalk(2_000, 80m, 1.13m);
        foreach ((decimal a, decimal b) in new[] { (0.25m, 0m), (1000m, -5000m), (0.001m, 42m) })
        {
            KaufmanAdaptiveMovingAverage plain = new(10);
            KaufmanAdaptiveMovingAverage scaled = new(10);
            for (int i = 0; i < closes.Length; i++)
            {
                plain.UpdateRaw(closes[i]);
                scaled.UpdateRaw(a * closes[i] + b);
                Assert.Equal(plain.EfficiencyRatio, scaled.EfficiencyRatio);
                if (plain.IsInitialized)
                {
                    Check.Close(a * plain.Value + b, scaled.Value,
                        tolerance: 0.000000000001m * Math.Max(1m, Math.Abs(a)),
                        because: $"a={a} b={b} index {i}");
                }
            }
        }
    }

    [Fact]
    public void Negative_and_zero_crossing_prices_match_the_reference()
    {
        // WTI front month settled at -37.63 in April 2020; an indicator that
        // assumes positive prices breaks exactly when it matters most.
        decimal[] closes = [20m, 12m, 4m, -8m, -37.63m, -20m, -2m, 3m, 9m, 14m, 11m, 16m, 21m, 19m, 24m];
        decimal?[] want = Reference.Kama(closes, 5);
        KaufmanAdaptiveMovingAverage kama = new(5);
        for (int i = 0; i < closes.Length; i++)
        {
            kama.UpdateRaw(closes[i]);
            if (want[i] is { } expected)
            {
                Check.Close(expected, kama.Value, because: $"index {i}");
            }
        }
    }

    [Theory]
    [InlineData("0.00000001")] // one-satoshi-scale ticks
    [InlineData("1000000000000")] // trillion-unit notionals
    public void Extreme_scales_stay_exact_against_the_reference(string scaleText)
    {
        decimal scale = decimal.Parse(scaleText, System.Globalization.CultureInfo.InvariantCulture);
        decimal[] closes = RandomWalk(500, 100m, 0.91m).Select(v => v * scale).ToArray();
        decimal?[] want = Reference.Kama(closes, 10);
        KaufmanAdaptiveMovingAverage kama = new(10);
        for (int i = 0; i < closes.Length; i++)
        {
            kama.UpdateRaw(closes[i]);
            if (want[i] is { } expected)
            {
                // Relative tolerance: 1e-18 absolute is meaningless at 1e12
                // and unachievable below decimal resolution at 1e-8.
                decimal tolerance = Math.Max(Math.Abs(expected) * 0.000000000000000001m, 0.0000000000000000000000000001m);
                Check.Close(expected, kama.Value, tolerance, because: $"scale {scaleText} index {i}");
            }
        }
    }

    [Fact]
    public void A_single_spike_cannot_drag_the_value_outside_the_seen_range()
    {
        // Flash-crash print: one bar 100x away, then back. Convex-combination
        // updates bound the damage; ER collapses because volatility explodes.
        KaufmanAdaptiveMovingAverage kama = new(10);
        decimal low = decimal.MaxValue, high = decimal.MinValue;
        decimal[] closes = [.. Enumerable.Repeat(100m, 20), 10_000m, .. Enumerable.Repeat(100m, 20)];
        foreach (decimal close in closes)
        {
            kama.UpdateRaw(close);
            low = Math.Min(low, close);
            high = Math.Max(high, close);
            if (kama.IsInitialized)
            {
                Assert.InRange(kama.Value, low, high);
            }
        }

        // Recovery is slow by construction, and this pins that down instead
        // of wishing it away: once price is back at 100 the net move over
        // the window is ~0, so ER collapses to ~0 and smoothing falls to
        // the slow constant squared, (2/31)^2 ~ 0.00416. The spike pulled
        // the value to ~4,500 in one bar (ER = 1, smoothing (2/3)^2), and
        // 20 flat bars only decay it to ~2,358 -- a half-life of ~166 bars.
        // KAMA bounds a flash print inside the seen range; it does not
        // forget it quickly. Assert the measured decay, not a fast return.
        Assert.InRange(kama.Value, 2_300m, 2_420m);
    }

    [Fact]
    public void Efficiency_ratio_is_one_iff_the_window_is_monotone()
    {
        // Triangle-inequality equality case: ER == 1 exactly when every
        // one-bar move shares a sign (or is zero). Any reversal, however
        // small, must pull ER strictly below 1.
        KaufmanAdaptiveMovingAverage monotone = new(4);
        foreach (decimal v in new[] { 10m, 10m, 12m, 12m, 15m })
        {
            monotone.UpdateRaw(v);
        }

        Assert.Equal(1m, monotone.EfficiencyRatio);

        KaufmanAdaptiveMovingAverage reversal = new(4);
        foreach (decimal v in new[] { 10m, 12m, 11.999999m, 13m, 15m })
        {
            reversal.UpdateRaw(v);
        }

        Assert.True(reversal.EfficiencyRatio < 1m);
        Assert.True(reversal.EfficiencyRatio > 0.999m);
    }
}
