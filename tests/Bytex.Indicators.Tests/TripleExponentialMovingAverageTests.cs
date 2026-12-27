using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// TEMA (Mulloy, 1994): 3 * EMA(x) - 3 * EMA(EMA(x)) + EMA(EMA(EMA(x))). All three EMAs follow the
// engine's EMA convention (first-value seed), so there is no undefined prefix; the engine raises
// IsInitialized once N inputs have been seen. Expected values below were computed with exact
// rational arithmetic (Python fractions), independently of this code.
public class TripleExponentialMovingAverageTests
{
    [Fact]
    public void Values_match_an_exact_rational_table()
    {
        // N = 3, alpha = 1/2. Exact fractions: 2, 15/4, 61/8, 123/8.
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
    public void Values_match_exact_rationals_for_a_non_dyadic_alpha()
    {
        // N = 4, alpha = 2/5. Exact fractions: 10, 1348/125, 7882/625, 38742/3125,
        // 45552/3125, 225824/15625, 6802344/390625.
        TripleExponentialMovingAverage tema = new(4);
        decimal[] want = [10m, 10.784m, 12.6112m, 12.39744m, 14.57664m, 14.452736m, 17.41400064m];
        decimal[] inputs = [10m, 11m, 13m, 12m, 15m, 14m, 18m];

        for (int i = 0; i < inputs.Length; i++)
        {
            tema.UpdateRaw(inputs[i]);
            Check.Close(want[i], tema.Value, 0.000000000001m, because: $"index {i}");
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
    public void A_period_of_one_is_the_input_itself()
    {
        // Alpha is 1, so every inner EMA is its input and 3x - 3x + x = x.
        TripleExponentialMovingAverage tema = new(1);
        foreach (decimal input in new[] { 5m, 9m, 4m, 4m, 12m })
        {
            tema.UpdateRaw(input);
            Assert.Equal(input, tema.Value);
            Assert.True(tema.IsInitialized);
        }
    }

    [Fact]
    public void A_constant_series_stays_constant()
    {
        TripleExponentialMovingAverage tema = new(9);
        for (int i = 0; i < 50; i++)
        {
            tema.UpdateRaw(42.5m);
            Assert.Equal(42.5m, tema.Value);
        }
    }

    [Fact]
    public void It_cancels_the_EMA_lag_on_a_steady_trend()
    {
        // The whole point of TEMA: the EMA lag on a linear ramp is cancelled.
        // (Early on it overshoots the ramp instead; that is the known TEMA trade.)
        TripleExponentialMovingAverage tema = new(10);
        ExponentialMovingAverage ema = new(10);
        for (int i = 1; i <= 200; i++)
        {
            tema.UpdateRaw(i);
            ema.UpdateRaw(i);
        }

        Assert.True(Math.Abs(200m - tema.Value) < 0.000001m, $"TEMA lag {200m - tema.Value}");
        Check.Close(4.5m, 200m - ema.Value, 0.000001m); // steady-state EMA lag on a unit ramp is (N - 1) / 2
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

        // If any inner EMA had kept its state the values after a reset would not
        // reproduce the exact-rational table from the start.
        tema.UpdateRaw(2m);
        Assert.Equal(2m, tema.Value);
        tema.UpdateRaw(4m);
        Assert.Equal(3.75m, tema.Value);
    }
}
