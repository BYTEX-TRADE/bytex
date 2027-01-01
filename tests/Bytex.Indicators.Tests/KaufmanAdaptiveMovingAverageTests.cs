using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// KAMA (Kaufman, 1995): ER = |net change| / sum |changes| over the lookback,
// SC = [ER * (alphaFast - alphaSlow) + alphaSlow]^2, KAMA += SC * (price - KAMA),
// alpha = 2 / (period + 1). Seed is the mean of the first `period` prices, so the
// first adaptive value lands on input period + 1. Every expected value below is
// derived by hand from that definition or from the naive reference at the bottom
// of this file, which shares no code with the indicator.
public class KaufmanAdaptiveMovingAverageTests
{
    [Fact]
    public void Starter_trend_vector_matches()
    {
        // Lookback 2, fast 2 (alpha 2/3), slow 3 (alpha 1/2).
        // Seed = mean(10, 10) = 10. Price 14: ER = |14 - 10| / (0 + 4) = 1,
        // SC = (2/3)^2 = 4/9, KAMA = 10 + 4/9 * 4 = 10 + 16/9.
        KaufmanAdaptiveMovingAverage kama = new(2, 2, 3);
        kama.UpdateRaw(10m);
        kama.UpdateRaw(10m);
        Assert.False(kama.IsInitialized);
        Assert.Equal(10m, kama.Value);

        kama.UpdateRaw(14m);
        Assert.True(kama.IsInitialized);
        Assert.Equal(1m, kama.EfficiencyRatio);
        Check.Close(4m / 9m, kama.SmoothingConstant);
        Check.Close(10m + 16m / 9m, kama.Value);
    }

    [Fact]
    public void Starter_chop_vector_matches()
    {
        // Seed = mean(10, 12) = 11. Price 10: ER = |10 - 10| / (2 + 2) = 0,
        // SC = (1/2)^2 = 1/4, KAMA = 11 + 1/4 * (10 - 11) = 10.75 exactly.
        KaufmanAdaptiveMovingAverage kama = new(2, 2, 3);
        kama.UpdateRaw(10m);
        kama.UpdateRaw(12m);
        kama.UpdateRaw(10m);

        Assert.Equal(0m, kama.EfficiencyRatio);
        Assert.Equal(0.25m, kama.SmoothingConstant);
        Assert.Equal(10.75m, kama.Value);
    }

    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // Lookback 3, fast 2, slow 3. Seed = mean(10, 11, 12) = 11.
        // x=15: ER = |15-10| / (1+1+3) = 1, SC = 4/9, KAMA = 11 + 16/9 = 12.777...
        // x=15: ER = |15-11| / (1+3+0) = 1, SC = 4/9,
        //       KAMA = 12.777... + 4/9 * 2.222... = 13.765432...
        KaufmanAdaptiveMovingAverage kama = new(3, 2, 3);
        decimal[] inputs = [10m, 11m, 12m, 15m, 15m];
        decimal[] want = [10m, 10.5m, 11m, 11m + 16m / 9m, 11m + 16m / 9m + 4m / 9m * (15m - (11m + 16m / 9m))];

        for (int i = 0; i < inputs.Length; i++)
        {
            kama.UpdateRaw(inputs[i]);
            Check.Close(want[i], kama.Value, because: $"index {i}");
            Assert.Equal(i >= 3, kama.IsInitialized);
        }
    }

    [Theory]
    [InlineData(2, 2, 3)]
    [InlineData(10, 2, 30)]
    [InlineData(14, 2, 30)]
    [InlineData(5, 3, 20)]
    public void Values_match_the_naive_reference_on_a_long_series(int period, int fast, int slow)
    {
        decimal[] closes = Series.Closes;
        decimal[] want = Reference(closes, period, fast, slow);
        KaufmanAdaptiveMovingAverage kama = new(period, fast, slow);

        for (int i = 0; i < closes.Length; i++)
        {
            kama.UpdateRaw(closes[i]);
            Check.Close(want[i], kama.Value, because: $"index {i}");
            Assert.InRange(kama.EfficiencyRatio, 0m, 1m);
        }
    }

    [Fact]
    public void A_flat_series_never_moves_and_has_zero_efficiency()
    {
        // Zero-length path: ER is defined as 0, SC falls back to alphaSlow^2,
        // and with price equal to the seed there is nothing to move toward.
        KaufmanAdaptiveMovingAverage kama = new(10, 2, 30);
        for (int i = 0; i < 30; i++)
        {
            kama.UpdateRaw(50m);
        }

        Assert.True(kama.IsInitialized);
        Assert.Equal(50m, kama.Value);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Check.Close(4m / 961m, kama.SmoothingConstant); // (2/31)^2
    }

    [Fact]
    public void On_a_perfect_ramp_efficiency_is_one_and_lag_is_the_fast_constant_lag()
    {
        // Unit ramp: every window travels in a straight line, so ER = 1 and
        // SC = (2/3)^2 = 4/9 throughout. Steady-state lag of an exponential
        // average on a unit ramp is (1 - SC) / SC = 5/4 = 1.25 - far tighter
        // than the slow constant would give, which is the point of adapting.
        KaufmanAdaptiveMovingAverage kama = new(10, 2, 30);
        for (int i = 1; i <= 400; i++)
        {
            kama.UpdateRaw(i);
        }

        Assert.Equal(1m, kama.EfficiencyRatio);
        Check.Close(1.25m, 400m - kama.Value, 0.000000001m);
    }

    [Fact]
    public void In_sideways_chop_it_stays_near_the_seed()
    {
        // Alternating 100/102: net change over any even lookback is 0, so the
        // average should sit on the mean instead of chasing each swing.
        KaufmanAdaptiveMovingAverage kama = new(10, 2, 30);
        for (int i = 0; i < 100; i++)
        {
            kama.UpdateRaw(i % 2 == 0 ? 100m : 102m);
        }

        Assert.True(Math.Abs(kama.Value - 101m) < 0.01m, $"KAMA {kama.Value}");
    }

    [Fact]
    public void Period_one_is_defined()
    {
        // Seed is the first price; lookback 1 makes ER 1 on any move.
        // SC = 4/9, KAMA = 10 + 4/9 * 10 = 10 + 40/9.
        KaufmanAdaptiveMovingAverage kama = new(1, 2, 3);
        kama.UpdateRaw(10m);
        Assert.False(kama.IsInitialized);

        kama.UpdateRaw(20m);
        Assert.True(kama.IsInitialized);
        Assert.Equal(1m, kama.EfficiencyRatio);
        Check.Close(10m + 40m / 9m, kama.Value);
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
    public void Reset_clears_the_window_and_the_adaptive_state()
    {
        KaufmanAdaptiveMovingAverage kama = new(2, 2, 3);
        kama.UpdateRaw(10m);
        kama.UpdateRaw(12m);
        kama.UpdateRaw(10m);
        Assert.Equal(10.75m, kama.Value);

        kama.Reset();
        Assert.False(kama.HasInputs);
        Assert.False(kama.IsInitialized);
        Assert.Equal(0m, kama.Value);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Assert.Equal(0m, kama.SmoothingConstant);

        // Replaying the starter vector must reproduce it exactly; any state
        // left in the window would change the seed or the path length.
        kama.UpdateRaw(10m);
        kama.UpdateRaw(12m);
        kama.UpdateRaw(10m);
        Assert.Equal(10.75m, kama.Value);
    }

    // Naive textbook KAMA, recomputed from the price list at every index.
    // Shares no code with the indicator under test.
    private static decimal[] Reference(IReadOnlyList<decimal> x, int period, int fast, int slow)
    {
        decimal alphaFast = 2m / (fast + 1m);
        decimal alphaSlow = 2m / (slow + 1m);
        decimal[] result = new decimal[x.Count];
        decimal value = 0m;

        for (int i = 0; i < x.Count; i++)
        {
            if (i < period)
            {
                decimal sum = 0m;
                for (int j = 0; j <= i; j++)
                {
                    sum += x[j];
                }

                value = sum / (i + 1);
            }
            else
            {
                decimal path = 0m;
                for (int j = i - period + 1; j <= i; j++)
                {
                    path += Math.Abs(x[j] - x[j - 1]);
                }

                decimal er = path == 0m ? 0m : Math.Abs(x[i] - x[i - period]) / path;
                decimal sc = er * (alphaFast - alphaSlow) + alphaSlow;
                value += sc * sc * (x[i] - value);
            }

            result[i] = value;
        }

        return result;
    }
}
