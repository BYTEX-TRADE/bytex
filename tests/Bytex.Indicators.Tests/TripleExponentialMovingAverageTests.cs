using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// TEMA (Mulloy, 1994): 3 * EMA1 - 3 * EMA2 + EMA3.
// All three EMA stages share the same period and the engine's first-value EMA seed.
public class TripleExponentialMovingAverageTests
{
    [Fact]
    public void Values_match_the_specification_hand_computed_case()
    {
        // Period 3 (alpha = 0.5): seven prices of 8 followed by 16.
        // After the 8th input: EMA1 = 12, EMA2 = 10, EMA3 = 9 => TEMA = 3*12 - 3*10 + 9 = 15.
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
        TripleExponentialMovingAverage tema = new(1);
        decimal[] inputs = [10m, 25.5m, 17.25m, 100m, 42m];
        foreach (decimal x in inputs)
        {
            tema.UpdateRaw(x);
            Assert.True(tema.IsInitialized);
            Assert.Equal(x, tema.Value);
        }
    }

    [Theory]
    [InlineData(2)]
    [InlineData(7)]
    [InlineData(20)]
    public void Values_match_independent_three_stage_ema_on_long_series(int period)
    {
        decimal[] closes = Series.Closes;
        decimal alpha = 2m / (period + 1m);
        decimal ema1 = 0m, ema2 = 0m, ema3 = 0m;
        TripleExponentialMovingAverage tema = new(period);

        for (int i = 0; i < closes.Length; i++)
        {
            decimal x = closes[i];
            if (i == 0)
            {
                ema1 = x;
                ema2 = x;
                ema3 = x;
            }
            else
            {
                ema1 = alpha * x + (1m - alpha) * ema1;
                ema2 = alpha * ema1 + (1m - alpha) * ema2;
                ema3 = alpha * ema2 + (1m - alpha) * ema3;
            }

            decimal expected = 3m * ema1 - 3m * ema2 + ema3;
            tema.UpdateRaw(x);
            Check.Close(expected, tema.Value, because: $"index {i}");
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
    [InlineData(-5)]
    public void A_period_below_one_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new TripleExponentialMovingAverage(period));
    }

    [Fact]
    public void Reset_clears_all_three_inner_averages()
    {
        TripleExponentialMovingAverage tema = new(3);
        for (int i = 0; i < 7; i++)
        {
            tema.UpdateRaw(8m);
        }
        tema.UpdateRaw(16m);
        Assert.Equal(15m, tema.Value);

        tema.Reset();
        Assert.False(tema.HasInputs);
        Assert.False(tema.IsInitialized);
        Assert.Equal(0, tema.Count);
        Assert.Equal(0m, tema.Value);

        for (int i = 0; i < 7; i++)
        {
            tema.UpdateRaw(8m);
        }
        tema.UpdateRaw(16m);
        Assert.Equal(15m, tema.Value);
    }

    [Fact]
    public void Factory_creates_tema_with_custom_period()
    {
        BuiltinIndicatorFactory factory = new();
        var ind = factory.Create("TEMA", new Dictionary<string, string> { ["period"] = "3" });
        TripleExponentialMovingAverage tema = Assert.IsType<TripleExponentialMovingAverage>(ind);
        for (int i = 0; i < 7; i++)
        {
            tema.UpdateRaw(8m);
        }
        tema.UpdateRaw(16m);
        Assert.Equal(15m, tema.Value);
    }
}
