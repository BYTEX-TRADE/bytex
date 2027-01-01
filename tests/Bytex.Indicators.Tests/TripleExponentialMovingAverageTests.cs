using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// TEMA (Mulloy, 1994): 3 * EMA1 - 3 * EMA2 + EMA3, each stage smoothing the preceding stage at the
// same period. All three EMAs follow the engine's EMA convention (first-value seed), so there is no
// undefined prefix; like DEMA, IsInitialized rises once N inputs have been seen.
public class TripleExponentialMovingAverageTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // N = 3, alpha = 0.5
        // x     2   4     8
        // EMA1  2   3     5.5
        // EMA2  2   2.5   4
        // EMA3  2   2.25  3.125
        // TEMA  2   3.75  7.625
        TripleExponentialMovingAverage tema = new(3);
        decimal[] want = [2m, 3.75m, 7.625m];
        decimal[] inputs = [2m, 4m, 8m];

        for (int i = 0; i < inputs.Length; i++)
        {
            tema.UpdateRaw(inputs[i]);
            Assert.Equal(want[i], tema.Value);
        }
    }

    [Fact]
    public void A_step_after_a_flat_series_lands_where_the_stages_say()
    {
        // Seven 8s leave every stage at 8. One 16 at alpha 0.5 moves the stages to 12, 10 and 9,
        // so TEMA is 3*12 - 3*10 + 9 = 15: most of the step in a single bar, where a plain EMA
        // of the same period only reaches 12.
        TripleExponentialMovingAverage tema = new(3);
        ExponentialMovingAverage ema = new(3);
        for (int i = 0; i < 7; i++)
        {
            tema.UpdateRaw(8m);
            ema.UpdateRaw(8m);
            Assert.Equal(8m, tema.Value);
        }

        tema.UpdateRaw(16m);
        ema.UpdateRaw(16m);

        Assert.Equal(15m, tema.Value);
        Assert.Equal(12m, ema.Value);
    }

    [Fact]
    public void Period_one_reproduces_each_input()
    {
        // Alpha is 1, so every stage equals the input and 3x - 3x + x is x.
        TripleExponentialMovingAverage tema = new(1);
        foreach (decimal input in new[] { 5m, 9m, 4m, 4m, 12.5m })
        {
            tema.UpdateRaw(input);
            Assert.Equal(input, tema.Value);
            Assert.True(tema.IsInitialized);
        }
    }

    [Theory]
    [InlineData(2)]
    [InlineData(7)]
    [InlineData(20)]
    public void Values_match_the_naive_reference_on_a_long_series(int period)
    {
        decimal[] closes = Series.Closes;
        decimal[] want = Reference.Tema(closes, period);
        TripleExponentialMovingAverage tema = new(period);

        for (int i = 0; i < closes.Length; i++)
        {
            tema.UpdateRaw(closes[i]);
            Check.Close(want[i], tema.Value, because: $"index {i}");
        }
    }

    [Fact]
    public void It_tracks_a_steady_trend_more_closely_than_DEMA_and_the_plain_EMA()
    {
        // The point of the extra stage: on a linear ramp the EMA lag is (N - 1) / 2, DEMA cancels
        // it in steady state, and TEMA settles on the ramp too but gets there sooner after a kink.
        TripleExponentialMovingAverage tema = new(10);
        DoubleExponentialMovingAverage dema = new(10);
        ExponentialMovingAverage ema = new(10);
        for (int i = 1; i <= 200; i++)
        {
            tema.UpdateRaw(i);
            dema.UpdateRaw(i);
            ema.UpdateRaw(i);
        }

        Assert.True(Math.Abs(200m - tema.Value) < 0.000001m, $"TEMA lag {200m - tema.Value}");
        Assert.True(Math.Abs(200m - dema.Value) < 0.000001m, $"DEMA lag {200m - dema.Value}");
        Check.Close(4.5m, 200m - ema.Value, 0.000001m);
    }

    [Fact]
    public void A_flat_series_near_decimal_max_does_not_overflow()
    {
        // The naive 3*EMA1 - 3*EMA2 + EMA3 overflows here even though TEMA equals the input.
        decimal flat = decimal.MaxValue / 2m;
        TripleExponentialMovingAverage tema = new(3);
        for (int i = 0; i < 5; i++)
        {
            tema.UpdateRaw(flat);
            Assert.Equal(flat, tema.Value);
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
        Assert.Equal(4, tema.Period);
        Assert.Equal("TEMA(4)", tema.Name);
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

        // If any inner EMA had kept its state the first value after a reset would not be the input itself.
        tema.UpdateRaw(2m);
        Assert.Equal(2m, tema.Value);
        tema.UpdateRaw(4m);
        Assert.Equal(3.75m, tema.Value);
    }
}
