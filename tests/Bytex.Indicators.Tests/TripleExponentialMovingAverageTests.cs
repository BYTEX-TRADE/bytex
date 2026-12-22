using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// TEMA (Mulloy, 1994): 3 * EMA1 - 3 * EMA2 + EMA3. All three EMAs follow the engine's EMA convention
// (first-value seed, alpha = 2 / (period + 1)), so IsInitialized becomes true on the Nth input.
public class TripleExponentialMovingAverageTests
{
    [Fact]
    public void Step_response_matches_hand_computed_reference()
    {
        // N = 3, alpha = 0.5: seven inputs of 8 keep EMA1 = EMA2 = EMA3 = 8.
        // On input 16: EMA1 = 12, EMA2 = 10, EMA3 = 9 => TEMA = 3*12 - 3*10 + 9 = 15.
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
    public void Values_match_a_hand_computed_table()
    {
        // N = 3, alpha = 0.5
        // x     2   4     8      16
        // EMA1  2   3     5.5    10.75
        // EMA2  2   2.5   4      7.375
        // EMA3  2   2.25  3.125  5.25
        // TEMA  2   3.75  7.625  15.375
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
    public void Period_one_reproduces_each_input_price()
    {
        TripleExponentialMovingAverage tema = new(1);
        decimal[] inputs = [100m, 102.5m, 99.125m, 105.75m, 98m];

        foreach (decimal x in inputs)
        {
            tema.UpdateRaw(x);
            Assert.True(tema.IsInitialized);
            Assert.Equal(x, tema.Value);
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
    public void It_cancels_lag_on_both_linear_and_quadratic_trends()
    {
        // TEMA removes both linear and quadratic steady-state EMA lag, tracking i^2 much closer than DEMA and EMA.
        TripleExponentialMovingAverage tema = new(10);
        DoubleExponentialMovingAverage dema = new(10);
        ExponentialMovingAverage ema = new(10);

        for (int i = 1; i <= 250; i++)
        {
            decimal x = i * i;
            tema.UpdateRaw(x);
            dema.UpdateRaw(x);
            ema.UpdateRaw(x);
        }

        decimal target = 250m * 250m;
        decimal temaErr = Math.Abs(target - tema.Value);
        decimal demaErr = Math.Abs(target - dema.Value);
        decimal emaErr = Math.Abs(target - ema.Value);

        Assert.True(temaErr < 0.001m, $"TEMA quadratic lag {temaErr}");
        Assert.True(temaErr < demaErr, $"TEMA ({temaErr}) should beat DEMA ({demaErr})");
        Assert.True(demaErr < emaErr, $"DEMA ({demaErr}) should beat EMA ({emaErr})");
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
    [InlineData(-10)]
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
        tema.UpdateRaw(500m);

        tema.Reset();

        Assert.False(tema.HasInputs);
        Assert.False(tema.IsInitialized);
        Assert.Equal(0, tema.Count);
        Assert.Equal(0m, tema.Value);

        tema.UpdateRaw(2m);
        Assert.Equal(2m, tema.Value);
        tema.UpdateRaw(4m);
        Assert.Equal(3.75m, tema.Value);
    }
}
