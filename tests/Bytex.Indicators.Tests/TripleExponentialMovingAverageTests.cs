using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// TEMA (Mulloy, 1994): 3 * EMA(x) - 3 * EMA(EMA(x)) + EMA(EMA(EMA(x))).
// Each EMA follows the engine's convention (first-value seed), so there is no
// undefined prefix; IsInitialized rises once N inputs have been seen.
public class TripleExponentialMovingAverageTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // N = 3, alpha = 0.5. Computed independently (Python decimal) from the formula above.
        // x     2   4     8      16
        // EMA1  2   3     5.5    10.75
        // EMA2  2   2.5   4      7.375
        // EMA3  2   2.25  3.125  5.25
        // TEMA  2   3.75  7.625  15.375
        TripleExponentialMovingAverage tema = new(3);
        decimal[] want = [2m, 3.75m, 7.625m, 15.375m];
        decimal[] inputs = [2m, 4m, 8m, 16m];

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
        decimal[] want = Reference.Tema(closes, period);
        TripleExponentialMovingAverage tema = new(period);

        for (int i = 0; i < closes.Length; i++)
        {
            tema.UpdateRaw(closes[i]);
            Check.Close(want[i], tema.Value, because: $"index {i}");
        }
    }

    [Fact]
    public void A_flat_series_stays_exactly_flat()
    {
        TripleExponentialMovingAverage tema = new(5);
        for (int i = 0; i < 20; i++)
        {
            tema.UpdateRaw(42.5m);
            Assert.Equal(42.5m, tema.Value);
        }
    }

    [Fact]
    public void Period_one_is_the_input_itself()
    {
        // alpha = 1, so every inner EMA is the input and 3x - 3x + x = x.
        TripleExponentialMovingAverage tema = new(1);
        foreach (decimal input in new[] { 3m, 9m, -4m, 0m })
        {
            tema.UpdateRaw(input);
            Assert.Equal(input, tema.Value);
            Assert.True(tema.IsInitialized);
        }
    }

    [Fact]
    public void It_tracks_a_steady_trend_more_closely_than_the_plain_EMA()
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
        Assert.Equal(0, tema.Count);

        tema.UpdateRaw(2m);
        Assert.Equal(2m, tema.Value);
        tema.UpdateRaw(4m);
        Assert.Equal(3.75m, tema.Value);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void Very_large_inputs_do_not_overflow(int sign)
    {
        // The textbook 3a - 3b + c overflows decimal here; the difference form must not.
        TripleExponentialMovingAverage tema = new(3);
        tema.UpdateRaw(sign * 4e28m);
        Assert.Equal(sign * 4e28m, tema.Value);
        tema.UpdateRaw(sign * 6e28m);
        Assert.Equal(sign * 5.75e28m, tema.Value);
    }
}
