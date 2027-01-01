using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// TEMA (Mulloy, 1994): 3 * EMA(x) - 3 * EMA(EMA(x)) + EMA(EMA(EMA(x))). All EMAs follow the engine's EMA
// convention (first-value seed), so there is no undefined prefix; the engine raises IsInitialized once N
// inputs have been seen.
public class TripleExponentialMovingAverageTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // N = 3, alpha = 0.5. Seven prices of 8 followed by 16.
        // EMA1: 8, 8, 8, 8, 8, 8, 8, 12
        // EMA2: 8, 8, 8, 8, 8, 8, 8, 10
        // EMA3: 8, 8, 8, 8, 8, 8, 8, 9
        // TEMA: 8, 8, 8, 8, 8, 8, 8, 3*12 - 3*10 + 9 = 15
        TripleExponentialMovingAverage tema = new(3);
        decimal[] want = [8m, 8m, 8m, 8m, 8m, 8m, 8m, 15m];
        decimal[] inputs = [8m, 8m, 8m, 8m, 8m, 8m, 8m, 16m];

        for (int i = 0; i < inputs.Length; i++)
        {
            tema.UpdateRaw(inputs[i]);
            Assert.Equal(want[i], tema.Value);
        }
    }

    [Fact]
    public void Period_one_reproduces_each_input_price()
    {
        TripleExponentialMovingAverage tema = new(1);
        decimal[] inputs = [5m, 9m, 3m, 12m];

        foreach (decimal input in inputs)
        {
            tema.UpdateRaw(input);
            Assert.Equal(input, tema.Value);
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
        Assert.Equal(3.75m, tema.Value); // EMA stages 3, 2.5, 2.25 -> 3*3 - 3*2.5 + 2.25
    }
}
