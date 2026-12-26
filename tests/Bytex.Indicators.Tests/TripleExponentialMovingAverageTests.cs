using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// TEMA (Mulloy, 1994): 3 * EMA1 - 3 * EMA2 + EMA3, each stage smoothing the preceding stage with the same
// period. Every stage follows the engine's EMA convention (first-value seed), so there is no undefined
// prefix; the engine raises IsInitialized once N inputs have been seen.
public class TripleExponentialMovingAverageTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // N = 3, alpha = 0.5
        // x     2   4     8      16
        // EMA1  2   3     5.5    10.75
        // EMA2  2   2.5   4      7.375
        // EMA3  2   2.25  3.125  5.25
        // TEMA  2   3.75  7.625  15.375   (3*EMA1 - 3*EMA2 + EMA3)
        TripleExponentialMovingAverage tema = new(3);
        decimal[] want = [2m, 3.75m, 7.625m, 15.375m];
        decimal[] inputs = [2m, 4m, 8m, 16m];

        for (int i = 0; i < inputs.Length; i++)
        {
            tema.UpdateRaw(inputs[i]);
            Assert.Equal(want[i], tema.Value);
        }
    }

    [Fact]
    public void The_starter_vector_gives_fifteen()
    {
        // Seven prices of 8 seed every stage at 8; the jump to 16 (alpha = 0.5) ends the stages at
        // 12, 10 and 9, so TEMA is 3*12 - 3*10 + 9 = 15.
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
    public void Period_one_reproduces_each_input_price()
    {
        // Alpha is 1, so every stage is the input itself and 3x - 3x + x is x.
        TripleExponentialMovingAverage tema = new(1);
        foreach (decimal price in new[] { 2m, 4m, 8m, 3m, 100m })
        {
            tema.UpdateRaw(price);
            Assert.Equal(price, tema.Value);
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
    public void It_tracks_a_steady_trend_more_closely_than_the_plain_EMA()
    {
        // The whole point of TEMA: the EMA lag on a linear ramp is cancelled.
        TripleExponentialMovingAverage tema = new(10);
        ExponentialMovingAverage ema = new(10);
        for (int i = 1; i <= 200; i++)
        {
            tema.UpdateRaw(i);
            ema.UpdateRaw(i);
        }

        Assert.True(Math.Abs(200m - tema.Value) < 0.000001m, $"TEMA lag {200m - tema.Value}");
        Check.Close(4.5m, 200m - ema.Value, 0.000001m); // steady-state EMA lag on a unit ramp is (1 - alpha) / alpha = (N - 1) / 2
    }

    [Fact]
    public void A_constant_series_at_the_edge_of_decimal_range_does_not_overflow()
    {
        // Written naively, 3 * EMA1 overflows here even though the answer is the constant itself.
        TripleExponentialMovingAverage tema = new(3);
        tema.UpdateRaw(decimal.MaxValue);
        Assert.Equal(decimal.MaxValue, tema.Value);
        tema.UpdateRaw(decimal.MaxValue);
        Assert.Equal(decimal.MaxValue, tema.Value);

        tema.Reset();
        tema.UpdateRaw(decimal.MinValue);
        Assert.Equal(decimal.MinValue, tema.Value);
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

        // If any inner EMA had kept its state the first value after a reset would not be the input itself.
        tema.UpdateRaw(2m);
        Assert.Equal(2m, tema.Value);
        tema.UpdateRaw(4m);
        Assert.Equal(3.75m, tema.Value);
    }
}
