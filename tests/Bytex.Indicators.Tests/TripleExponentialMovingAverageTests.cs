using Bytex.Core.Indicators;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// TEMA (Mulloy, 1994): 3 * EMA(x) - 3 * EMA(EMA(x)) + EMA(EMA(EMA(x))).
// All three EMAs follow the engine's EMA convention (first-value seed, alpha = 2 / (N + 1)),
// so there is no undefined prefix; IsInitialized once N inputs have been seen.
public class TripleExponentialMovingAverageTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // N = 3, alpha = 0.5
        // x     2   4     8      8
        // EMA1  2   3     5.5    6.75
        // EMA2  2   2.5   4      5.375
        // EMA3  2   2.25  3.125  4.25
        // TEMA  2   3.75  7.625  8.375
        TripleExponentialMovingAverage tema = new(3);
        decimal[] want = [2m, 3.75m, 7.625m, 8.375m];
        decimal[] inputs = [2m, 4m, 8m, 8m];

        for (int i = 0; i < inputs.Length; i++)
        {
            tema.UpdateRaw(inputs[i]);
            Assert.Equal(want[i], tema.Value);
            Assert.Equal(i >= 2, tema.IsInitialized);
        }
    }

    [Theory]
    [InlineData(2)]
    [InlineData(7)]
    [InlineData(20)]
    public void Values_match_the_naive_reference_on_a_long_series(int period)
    {
        decimal[] closes = Series.Closes;
        decimal alpha = 2m / (period + 1m);
        decimal e1 = 0m, e2 = 0m, e3 = 0m;
        TripleExponentialMovingAverage tema = new(period);

        for (int i = 0; i < closes.Length; i++)
        {
            // Independent reference written straight from the formula, not via the engine's EMA class.
            if (i == 0)
            {
                e1 = e2 = e3 = closes[i];
            }
            else
            {
                e1 = alpha * closes[i] + (1m - alpha) * e1;
                e2 = alpha * e1 + (1m - alpha) * e2;
                e3 = alpha * e2 + (1m - alpha) * e3;
            }

            tema.UpdateRaw(closes[i]);
            Check.Close(3m * e1 - 3m * e2 + e3, tema.Value, because: $"index {i}");
        }
    }

    [Fact]
    public void A_flat_series_stays_flat_and_reset_clears_state()
    {
        TripleExponentialMovingAverage tema = new(5);
        for (int i = 0; i < 10; i++)
        {
            tema.UpdateRaw(42m);
            Assert.Equal(42m, tema.Value);
        }

        Assert.True(tema.IsInitialized);
        tema.Reset();
        Assert.False(tema.HasInputs);
        Assert.False(tema.IsInitialized);
        Assert.Equal(0m, tema.Value);

        tema.UpdateRaw(10m);
        Assert.Equal(10m, tema.Value);
    }

    [Fact]
    public void Period_below_one_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new TripleExponentialMovingAverage(0));
    }

    [Fact]
    public void Factory_creates_it_by_name()
    {
        BuiltinIndicatorFactory factory = new();
        IIndicator indicator = factory.Create("TEMA", new Dictionary<string, string> { ["period"] = "3" });
        TripleExponentialMovingAverage tema = Assert.IsType<TripleExponentialMovingAverage>(indicator);
        Assert.Equal(3, tema.Period);
        Assert.Contains("TEMA", factory.Names);
    }
}
