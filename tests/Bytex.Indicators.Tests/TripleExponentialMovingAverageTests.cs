using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// TEMA (Mulloy, 1994): 3 * EMA(x) - 3 * EMA(EMA(x)) + EMA(EMA(EMA(x))), every stage with the same
// period and the engine EMA convention (seeded with its first input, alpha = 2 / (N + 1)), so there
// is no undefined prefix and IsInitialized rises on the Nth input, as with DEMA.
// Expected values below are derived independently of the implementation: hand-computed tables, the
// worked example from the hackathon starter issue, and a from-scratch list reference written directly
// from the definition (it does not use ExponentialMovingAverage).
public class TripleExponentialMovingAverageTests
{
    [Fact]
    public void Starter_example_seven_eights_then_sixteen_gives_fifteen()
    {
        // Period 3, alpha = 0.5. After seven 8s every stage sits at 8; the 16 then moves the
        // stages to 12, 10 and 9, so TEMA = 3*12 - 3*10 + 9 = 15.
        TripleExponentialMovingAverage tema = new(3);
        for (int i = 0; i < 7; i++)
        {
            tema.UpdateRaw(8m);
            Assert.Equal(8m, tema.Value);
        }

        tema.UpdateRaw(16m);
        Assert.Equal(15m, tema.Value);
    }

    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // N = 3, alpha = 0.5
        // x     2   4     8
        // EMA1  2   3     5.5
        // EMA2  2   2.5   4
        // EMA3  2   2.25  3.125
        // TEMA  2   3.75  7.625      (3*EMA1 - 3*EMA2 + EMA3)
        TripleExponentialMovingAverage tema = new(3);
        decimal[] want = [2m, 3.75m, 7.625m];
        decimal[] inputs = [2m, 4m, 8m];

        for (int i = 0; i < inputs.Length; i++)
        {
            tema.UpdateRaw(inputs[i]);
            Assert.Equal(want[i], tema.Value);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(7)]
    [InlineData(20)]
    public void Values_match_the_naive_reference_on_a_long_series(int period)
    {
        decimal[] closes = Series.Closes;
        decimal[] want = ReferenceTema(closes, period);
        TripleExponentialMovingAverage tema = new(period);

        for (int i = 0; i < closes.Length; i++)
        {
            tema.UpdateRaw(closes[i]);
            Check.Close(want[i], tema.Value, because: $"index {i}");
        }
    }

    [Fact]
    public void Period_one_reproduces_each_input_price()
    {
        // Alpha is 1, so every stage equals the latest input and 3x - 3x + x = x.
        TripleExponentialMovingAverage tema = new(1);
        foreach (decimal price in new[] { 10m, 12.5m, 9.75m, 100m, 0.001m })
        {
            tema.UpdateRaw(price);
            Assert.Equal(price, tema.Value);
            Assert.True(tema.IsInitialized);
        }
    }

    [Fact]
    public void A_constant_series_reads_the_constant_from_the_first_input()
    {
        TripleExponentialMovingAverage tema = new(14);
        for (int i = 0; i < 30; i++)
        {
            tema.UpdateRaw(42.5m);
            Assert.Equal(42.5m, tema.Value);
        }
    }

    [Fact]
    public void It_cancels_the_EMA_lag_on_a_steady_trend()
    {
        // On a unit ramp a single EMA lags by (N - 1) / 2; the three stages lag by that, twice
        // and three times that, and 3L - 3*(2L) + 3L = 0, so TEMA sits on the ramp itself.
        TripleExponentialMovingAverage tema = new(10);
        ExponentialMovingAverage ema = new(10);
        for (int i = 1; i <= 200; i++)
        {
            tema.UpdateRaw(i);
            ema.UpdateRaw(i);
        }

        Assert.True(Math.Abs(200m - tema.Value) < 0.000001m, $"TEMA lag {200m - tema.Value}");
        Check.Close(4.5m, 200m - ema.Value, 0.000001m);
    }

    [Fact]
    public void It_overshoots_after_an_abrupt_step_unlike_a_plain_EMA()
    {
        // The lag cancellation is bought with overshoot: after a long flat stretch at 10 and a
        // step to 20, TEMA(5) rises above 20 before settling back, where an EMA never exceeds
        // the highest input. This is the documented trade-off of the indicator, pinned here so
        // a future "fix" cannot silently change its character.
        TripleExponentialMovingAverage tema = new(5);
        decimal peak = 0m;
        for (int i = 0; i < 30; i++)
        {
            tema.UpdateRaw(10m);
        }

        for (int i = 0; i < 30; i++)
        {
            tema.UpdateRaw(20m);
            peak = Math.Max(peak, tema.Value);
        }

        Assert.True(peak > 20m, $"expected overshoot above 20, peak was {peak}");
        Check.Close(20m, tema.Value, 0.001m);
    }

    [Fact]
    public void Scaling_every_input_scales_the_value_by_the_same_factor()
    {
        TripleExponentialMovingAverage plain = new(6);
        TripleExponentialMovingAverage scaled = new(6);
        foreach (decimal close in Series.Closes)
        {
            plain.UpdateRaw(close);
            scaled.UpdateRaw(close * 1000m);
            Check.Close(plain.Value * 1000m, scaled.Value, 0.000000001m);
        }
    }

    [Fact]
    public void It_becomes_initialized_on_exactly_the_Nth_input()
    {
        TripleExponentialMovingAverage tema = new(4);

        for (int i = 1; i <= 3; i++)
        {
            tema.UpdateRaw(i);
            Assert.True(tema.HasInputs);
            Assert.False(tema.IsInitialized, $"after {i} inputs");
        }

        tema.UpdateRaw(4m);
        Assert.True(tema.IsInitialized);
        Assert.Equal(4, tema.Count);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_period_below_one_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new TripleExponentialMovingAverage(period));
    }

    [Fact]
    public void Reset_clears_all_three_inner_averages()
    {
        TripleExponentialMovingAverage tema = new(3);
        tema.UpdateRaw(900m);
        tema.UpdateRaw(100m);

        tema.Reset();

        Assert.False(tema.HasInputs);
        Assert.False(tema.IsInitialized);
        Assert.Equal(0m, tema.Value);
        Assert.Equal(0, tema.Count);

        // Replay must match a fresh instance exactly; any surviving stage state would show here.
        TripleExponentialMovingAverage fresh = new(3);
        foreach (decimal price in new[] { 2m, 4m, 8m, 16m, 8m })
        {
            tema.UpdateRaw(price);
            fresh.UpdateRaw(price);
            Assert.Equal(fresh.Value, tema.Value);
        }
    }

    // From-scratch reference: three plain EMA passes over lists, seeded with each pass's first
    // value, combined as 3a - 3b + c. Shares no code with the indicator under test.
    private static decimal[] ReferenceTema(IReadOnlyList<decimal> x, int period)
    {
        decimal[] first = EmaPass(x, period);
        decimal[] second = EmaPass(first, period);
        decimal[] third = EmaPass(second, period);
        decimal[] result = new decimal[x.Count];
        for (int i = 0; i < x.Count; i++)
        {
            result[i] = 3m * first[i] - 3m * second[i] + third[i];
        }

        return result;
    }

    private static decimal[] EmaPass(IReadOnlyList<decimal> x, int period)
    {
        decimal alpha = 2m / (period + 1m);
        decimal[] result = new decimal[x.Count];
        for (int i = 0; i < x.Count; i++)
        {
            result[i] = i == 0 ? x[0] : alpha * x[i] + (1m - alpha) * result[i - 1];
        }

        return result;
    }
}
