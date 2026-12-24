using Bytex.Core.Model;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// TEMA (Mulloy, 1994): 3 * EMA1 - 3 * EMA2 + EMA3.
// All three EMA stages follow the Engine's first-value seed convention,
// so there is no undefined prefix and IsInitialized becomes true on the Nth input.
public class TripleExponentialMovingAverageTests
{
    private static decimal[] IndependentEma(decimal[] values, int period)
    {
        decimal alpha = 2m / (period + 1m);
        decimal[] result = new decimal[values.Length];
        if (values.Length == 0)
        {
            return result;
        }

        result[0] = values[0];
        for (int i = 1; i < values.Length; i++)
        {
            result[i] = alpha * values[i] + (1m - alpha) * result[i - 1];
        }

        return result;
    }

    [Fact]
    public void Matches_independent_step_response_from_specification()
    {
        // Period 3 (alpha = 0.5): seven closes of 8 followed by 16.
        // EMA1 = 12, EMA2 = 10, EMA3 = 9 => TEMA = 3*12 - 3*10 + 9 = 15.
        TripleExponentialMovingAverage tema = new(3);
        for (int i = 0; i < 7; i++)
        {
            tema.UpdateRaw(8m);
        }

        Assert.True(tema.IsInitialized);
        Assert.Equal(8m, tema.Value);

        tema.UpdateRaw(16m);
        Assert.Equal(15m, tema.Value);
    }

    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // N = 3, alpha = 0.5
        // x     2   4     8      16
        // EMA1  2   3     5.5    10.75
        // EMA2  2   2.5   4.0     7.375
        // EMA3  2   2.25  3.125   5.25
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
    public void Period_one_reproduces_every_input_price()
    {
        TripleExponentialMovingAverage tema = new(1);
        decimal[] inputs = [100m, 105.25m, 98.5m, 0m, -12.75m, 42000.125m];

        foreach (decimal price in inputs)
        {
            tema.UpdateRaw(price);
            Assert.True(tema.IsInitialized);
            Assert.Equal(price, tema.Value);
        }
    }

    [Fact]
    public void Constant_series_remains_exact()
    {
        TripleExponentialMovingAverage tema = new(14);
        for (int i = 0; i < 50; i++)
        {
            tema.UpdateRaw(123.45m);
            Assert.Equal(123.45m, tema.Value);
        }
    }

    [Theory]
    [InlineData(2)]
    [InlineData(7)]
    [InlineData(20)]
    public void Values_match_independent_naive_reference_on_long_series(int period)
    {
        decimal[] closes = Series.Closes;
        decimal[] ema1 = IndependentEma(closes, period);
        decimal[] ema2 = IndependentEma(ema1, period);
        decimal[] ema3 = IndependentEma(ema2, period);

        TripleExponentialMovingAverage tema = new(period);
        for (int i = 0; i < closes.Length; i++)
        {
            tema.UpdateRaw(closes[i]);
            decimal expected = 3m * ema1[i] - 3m * ema2[i] + ema3[i];
            Check.Close(expected, tema.Value, because: $"index {i}");
        }
    }

    [Fact]
    public void Cancels_both_linear_and_quadratic_steady_state_lag()
    {
        // On a quadratic ramp x_t = t^2, EMA lags linearly in t, DEMA lags by a constant 2*((N-1)/2)^2,
        // while TEMA cancels both linear and quadratic steady-state lag.
        TripleExponentialMovingAverage tema = new(5);
        DoubleExponentialMovingAverage dema = new(5);
        for (int t = 1; t <= 250; t++)
        {
            decimal x = (decimal)t * t;
            tema.UpdateRaw(x);
            dema.UpdateRaw(x);
        }

        decimal target = 250m * 250m;
        Assert.True(Math.Abs(target - tema.Value) < 0.0001m, $"TEMA quadratic lag {target - tema.Value}");
        Assert.True(Math.Abs(target - dema.Value) > 5m, $"Expected DEMA to retain quadratic lag, got {target - dema.Value}");
    }

    [Fact]
    public void Becomes_initialized_on_exactly_the_Nth_input()
    {
        TripleExponentialMovingAverage tema = new(4);

        for (int i = 1; i <= 3; i++)
        {
            tema.UpdateRaw(i * 10m);
            Assert.True(tema.HasInputs);
            Assert.False(tema.IsInitialized, $"after {i} inputs");
        }

        tema.UpdateRaw(40m);
        Assert.True(tema.IsInitialized);
        Assert.Equal(4, tema.Count);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-100)]
    public void Period_below_one_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new TripleExponentialMovingAverage(period));
    }

    [Fact]
    public void Supports_bars_quotes_with_price_type_and_trades()
    {
        TripleExponentialMovingAverage barTema = new(1);
        barTema.Update(Make.Bar(open: 90m, high: 110m, low: 85m, close: 102.5m));
        Assert.Equal(102.5m, barTema.Value);

        TripleExponentialMovingAverage askTema = new(1, PriceType.Ask);
        askTema.Update(Make.Quote(bid: 99m, ask: 101m));
        Assert.Equal(101m, askTema.Value);

        TripleExponentialMovingAverage tradeTema = new(1);
        tradeTema.Update(Make.Trade(price: 250.75m));
        Assert.Equal(250.75m, tradeTema.Value);
    }

    [Fact]
    public void Reset_clears_all_three_inner_averages()
    {
        TripleExponentialMovingAverage tema = new(3);
        tema.UpdateRaw(900m);
        tema.UpdateRaw(100m);
        tema.UpdateRaw(500m);
        Assert.True(tema.IsInitialized);

        tema.Reset();

        Assert.False(tema.HasInputs);
        Assert.False(tema.IsInitialized);
        Assert.Equal(0, tema.Count);
        Assert.Equal(0m, tema.Value);

        // Fresh sequence must reproduce exact hand-computed values without stale EMA state.
        tema.UpdateRaw(2m);
        Assert.Equal(2m, tema.Value);
        tema.UpdateRaw(4m);
        Assert.Equal(3.75m, tema.Value);
        tema.UpdateRaw(8m);
        Assert.True(tema.IsInitialized);
        Assert.Equal(7.625m, tema.Value);
    }
}
