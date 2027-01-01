using Bytex.Core.Model;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// TEMA (Mulloy, 1994): 3 * EMA1 - 3 * EMA2 + EMA3. All three stages use the engine's EMA convention
// (first-value seed, alpha = 2 / (period + 1)), so there is no undefined prefix and IsInitialized
// becomes true once N inputs have been seen.
public class TripleExponentialMovingAverageTests
{
    [Fact]
    public void Step_change_after_flat_prefix_matches_exact_analytical_value()
    {
        // Period = 3 -> alpha = 0.5.
        // After seven inputs of 8, EMA1 = EMA2 = EMA3 = 8 and TEMA = 8.
        // On input 16: EMA1 = 12, EMA2 = 10, EMA3 = 9 -> TEMA = 3*12 - 3*10 + 9 = 15.
        TripleExponentialMovingAverage tema = new(3);
        for (int i = 0; i < 7; i++)
        {
            tema.UpdateRaw(8m);
            Assert.Equal(8m, tema.Value);
        }

        Assert.True(tema.IsInitialized);
        tema.UpdateRaw(16m);
        Assert.Equal(15m, tema.Value);
    }

    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // N = 3, alpha = 0.5
        // x     2       4       8        16        12
        // EMA1  2       3       5.5      10.75     11.375
        // EMA2  2       2.5     4        7.375     9.375
        // EMA3  2       2.25    3.125    5.25      7.3125
        // TEMA  2       3.75    7.625    15.375    13.3125
        TripleExponentialMovingAverage tema = new(3);
        decimal[] inputs = [2m, 4m, 8m, 16m, 12m];
        decimal[] want = [2m, 3.75m, 7.625m, 15.375m, 13.3125m];

        for (int i = 0; i < inputs.Length; i++)
        {
            tema.UpdateRaw(inputs[i]);
            Assert.Equal(want[i], tema.Value);
        }
    }

    [Fact]
    public void Period_one_reproduces_every_input_price_identically()
    {
        TripleExponentialMovingAverage tema = new(1);
        decimal[] inputs = [100.25m, 99.5m, 105.125m, 0.0001m, 42000.75m];

        foreach (decimal price in inputs)
        {
            tema.UpdateRaw(price);
            Assert.True(tema.IsInitialized);
            Assert.Equal(price, tema.Value);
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
    public void It_cancels_steady_state_lag_on_linear_and_quadratic_ramps()
    {
        // TEMA removes both first-order (linear) and second-order (quadratic) EMA lag in steady state.
        TripleExponentialMovingAverage temaLinear = new(10);
        for (int i = 1; i <= 250; i++)
        {
            temaLinear.UpdateRaw(i);
        }

        Assert.True(Math.Abs(250m - temaLinear.Value) < 0.000001m, $"TEMA linear lag {250m - temaLinear.Value}");

        TripleExponentialMovingAverage temaQuad = new(6);
        DoubleExponentialMovingAverage demaQuad = new(6);
        for (int i = 1; i <= 250; i++)
        {
            decimal x = i * (decimal)i;
            temaQuad.UpdateRaw(x);
            demaQuad.UpdateRaw(x);
        }

        decimal expected = 250m * 250m;
        decimal temaError = Math.Abs(expected - temaQuad.Value);
        decimal demaError = Math.Abs(expected - demaQuad.Value);
        Assert.True(temaError < 0.0001m, $"TEMA quadratic lag {temaError}");
        Assert.True(temaError < demaError, $"Expected TEMA error ({temaError}) < DEMA error ({demaError})");
    }

    [Fact]
    public void Constant_series_stays_exact_with_zero_drift()
    {
        TripleExponentialMovingAverage tema = new(14);
        for (int i = 0; i < 100; i++)
        {
            tema.UpdateRaw(42123.456789m);
            Assert.Equal(42123.456789m, tema.Value);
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
    [InlineData(-50)]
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

        // If any inner EMA retained state, the post-reset sequence would diverge.
        tema.UpdateRaw(2m);
        Assert.Equal(2m, tema.Value);
        tema.UpdateRaw(4m);
        Assert.Equal(3.75m, tema.Value);
        tema.UpdateRaw(8m);
        Assert.Equal(7.625m, tema.Value);
    }

    [Fact]
    public void Quote_updates_respect_selected_price_type()
    {
        TripleExponentialMovingAverage midTema = new(3, PriceType.Mid);
        midTema.Update(Make.Quote(bid: 100m, ask: 104m));
        Assert.Equal(102m, midTema.Value);

        midTema.Update(Make.Quote(bid: 104m, ask: 108m));
        // alpha = 0.5, x = [102, 106]: EMA1 = 104, EMA2 = 103, EMA3 = 102.5 -> TEMA = 312 - 309 + 102.5 = 105.5
        Assert.Equal(105.5m, midTema.Value);
    }
}
