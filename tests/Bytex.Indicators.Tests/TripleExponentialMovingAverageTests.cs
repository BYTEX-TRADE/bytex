using Bytex.Core.Indicators;

namespace Bytex.Indicators.Tests;

// TEMA (Mulloy, 1994): 3 * EMA1 - 3 * EMA2 + EMA3. Each stage uses the engine EMA
// first-value seed, so there is no undefined prefix; IsInitialized rises on the Nth input.
public class TripleExponentialMovingAverageTests
{
    [Fact]
    public void Starter_example_matches_the_hand_derived_value()
    {
        // Period 3, seven prices of 8 followed by 16.
        // Final stages by hand: EMA1 = 12, EMA2 = 10, EMA3 = 9.
        // TEMA = 3*12 - 3*10 + 9 = 15.
        TripleExponentialMovingAverage tema = new(3);
        for (int i = 0; i < 7; i++)
        {
            tema.UpdateRaw(8m);
            Assert.Equal(8m, tema.Value);
        }

        tema.UpdateRaw(16m);
        Assert.Equal(15m, tema.Value);
        Assert.True(tema.IsInitialized);
        Assert.Equal(8, tema.Count);
    }

    [Fact]
    public void Period_one_reproduces_each_input()
    {
        TripleExponentialMovingAverage tema = new(1);
        foreach (decimal price in new[] { 2m, 4m, 8m, 3m })
        {
            tema.UpdateRaw(price);
            Assert.Equal(price, tema.Value);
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

        // A stale inner stage would move the first post-reset value away from the input.
        tema.UpdateRaw(8m);
        Assert.Equal(8m, tema.Value);
    }

    [Fact]
    public void Factory_exposes_it_as_TEMA()
    {
        IIndicator indicator = new BuiltinIndicatorFactory().Create("TEMA", new Dictionary<string, string> { ["period"] = "3" });
        Assert.IsType<TripleExponentialMovingAverage>(indicator);
        Assert.Equal("TEMA(3)", indicator.Name);
    }
}
