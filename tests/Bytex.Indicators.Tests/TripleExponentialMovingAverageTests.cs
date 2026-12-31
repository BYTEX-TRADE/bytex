using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// TEMA (Mulloy): 3 * EMA(x) - 3 * EMA(EMA(x)) + EMA(EMA(EMA(x))). Every stage is the Engine EMA with the
// first-value seed and the same period, so the value is defined from the first input; the engine raises
// IsInitialized once the last stage has seen a full period.
public class TripleExponentialMovingAverageTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // N = 3, alpha = 0.5
        // x     2     4     8
        // EMA1  2     3     5.5
        // EMA2  2     2.5   4
        // EMA3  2     2.25  3.125
        // TEMA  2     3.75  7.625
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
    public void The_starter_example_ends_at_fifteen()
    {
        // N = 3, alpha = 0.5, seven 8s followed by 16: the three stages settle at 12, 10 and 9, so
        // TEMA = 3 * 12 - 3 * 10 + 9 = 15.
        TripleExponentialMovingAverage tema = new(3);
        for (int i = 0; i < 7; i++)
        {
            tema.UpdateRaw(8m);
        }

        Assert.Equal(8m, tema.Value);
        Assert.True(tema.IsInitialized);

        tema.UpdateRaw(16m);

        Assert.Equal(15m, tema.Value);
    }

    [Fact]
    public void Period_one_reproduces_each_input_price()
    {
        TripleExponentialMovingAverage tema = new(1);
        decimal[] inputs = [10m, 12m, 9m, 15m, 15m, 3m];

        foreach (decimal input in inputs)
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

        // The hand-computed table again: if any inner stage had kept its state, not one of these would match.
        tema.UpdateRaw(2m);
        Assert.Equal(2m, tema.Value);
        tema.UpdateRaw(4m);
        Assert.Equal(3.75m, tema.Value);
        tema.UpdateRaw(8m);
        Assert.Equal(7.625m, tema.Value);
    }
}
