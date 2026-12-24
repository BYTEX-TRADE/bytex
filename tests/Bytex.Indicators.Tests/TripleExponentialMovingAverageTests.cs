using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// TEMA (Mulloy, 1994): 3 * EMA(x) - 3 * EMA(EMA(x)) + EMA(EMA(EMA(x))).
// All three EMAs follow the engine's EMA convention (first-value seed).
// IsInitialized is raised once N inputs have been seen (when the 3rd EMA is initialized).
public class TripleExponentialMovingAverageTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // N = 3, alpha = 2 / (3 + 1) = 0.5
        // x       2     4       8       16
        // EMA1    2     3       5.5     10.75
        // EMA2    2     2.5     4       7.375
        // EMA3    2     2.25    3.125   5.25
        // TEMA    2     3.75    7.625   15.375
        TripleExponentialMovingAverage tema = new(3);
        decimal[] inputs = [2m, 4m, 8m, 16m];
        decimal[] want = [2m, 3.75m, 7.625m, 15.375m];

        for (int i = 0; i < inputs.Length; i++)
        {
            tema.UpdateRaw(inputs[i]);
            Assert.Equal(want[i], tema.Value);
        }
    }

    [Fact]
    public void Steady_state_followed_by_step_matches_exact_rational_vector()
    {
        // N = 3, alpha = 0.5. After 7 constant inputs of 8, all EMAs = 8.
        // At the 8th input of 16:
        // EMA1 = 8 + 0.5 * (16 - 8) = 12
        // EMA2 = 8 + 0.5 * (12 - 8) = 10
        // EMA3 = 8 + 0.5 * (10 - 8) = 9
        // TEMA = 3 * 12 - 3 * 10 + 9 = 15m
        TripleExponentialMovingAverage tema = new(3);
        decimal[] inputs = [8m, 8m, 8m, 8m, 8m, 8m, 8m, 16m];

        for (int i = 0; i < inputs.Length; i++)
        {
            tema.UpdateRaw(inputs[i]);
        }

        Assert.Equal(15m, tema.Value);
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
    public void Period_of_one_is_an_identity_pass_through()
    {
        TripleExponentialMovingAverage tema = new(1);
        decimal[] inputs = [10.5m, 22.3m, 7.8m, 99.1m];

        foreach (decimal x in inputs)
        {
            tema.UpdateRaw(x);
            Assert.Equal(x, tema.Value);
            Assert.True(tema.IsInitialized);
        }
    }

    [Fact]
    public void It_tracks_a_steady_trend_with_zero_ramp_lag()
    {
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
    public void Reset_clears_all_inner_averages()
    {
        TripleExponentialMovingAverage tema = new(3);
        tema.UpdateRaw(900m);
        tema.UpdateRaw(100m);

        tema.Reset();

        Assert.False(tema.HasInputs);
        Assert.False(tema.IsInitialized);
        Assert.Equal(0m, tema.Value);

        // If inner EMAs kept state, first value after reset would not be the input itself.
        tema.UpdateRaw(2m);
        Assert.Equal(2m, tema.Value);
        tema.UpdateRaw(4m);
        Assert.Equal(3.75m, tema.Value);
    }
}
