namespace Bytex.Indicators.Tests;

// TEMA (Mulloy, 1994): 3 * EMA(x) - 3 * EMA(EMA(x)) + EMA(EMA(EMA(x))). Every stage follows the
// engine's EMA convention (first-value seed), so there is no undefined prefix; the engine raises
// IsInitialized once N inputs have been seen.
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
    public void Seven_flat_prices_then_a_jump_gives_the_template_value()
    {
        // Seven 8s leave every stage at 8. The closing 16 moves the stages to 12, 10 and 9,
        // so TEMA is 3 * 12 - 3 * 10 + 9 = 15.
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
    public void Period_one_reproduces_each_input()
    {
        TripleExponentialMovingAverage tema = new(1);
        decimal[] inputs = [2m, 4m, 8m, 3m];

        foreach (decimal input in inputs)
        {
            tema.UpdateRaw(input);
            Assert.Equal(input, tema.Value);
            Assert.True(tema.IsInitialized);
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
        Assert.Equal(3.75m, tema.Value);
    }
}
