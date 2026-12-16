using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// TEMA (Mulloy, 1994): 3 * EMA(x) - 3 * EMA(EMA(x)) + EMA(EMA(EMA(x))).
// All three EMAs follow the engine's first-value-seed convention; IsInitialized flips once N inputs have been seen.
public class TripleExponentialMovingAverageTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // N = 3, alpha = 2 / (3 + 1) = 0.5
        // x     2     4      8       16
        // EMA1  2     3      5.5     10.75
        // EMA2  2     2.5    4       7.375
        // EMA3  2     2.25   3.125   5.25
        // TEMA  2     3.75   7.625   15.375
        TripleExponentialMovingAverage tema = new(3);
        decimal[] inputs = [2m, 4m, 8m, 16m];
        decimal[] want = [2m, 3.75m, 7.625m, 15.375m];

        for (int i = 0; i < inputs.Length; i++)
        {
            tema.UpdateRaw(inputs[i]);
            Assert.Equal(want[i], tema.Value);
        }
    }

    private static decimal[] ComputeIndependentEma(decimal[] values, int period)
    {
        decimal alpha = 2m / (period + 1);
        decimal[] result = new decimal[values.Length];
        for (int i = 0; i < values.Length; i++)
        {
            result[i] = i == 0 ? values[i] : alpha * values[i] + (1m - alpha) * result[i - 1];
        }

        return result;
    }

    [Theory]
    [InlineData(2)]
    [InlineData(7)]
    [InlineData(20)]
    public void Values_match_an_independent_reference_on_a_long_series(int period)
    {
        decimal[] closes = Series.Closes;
        decimal[] ema1 = ComputeIndependentEma(closes, period);
        decimal[] ema2 = ComputeIndependentEma(ema1, period);
        decimal[] ema3 = ComputeIndependentEma(ema2, period);

        TripleExponentialMovingAverage tema = new(period);

        for (int i = 0; i < closes.Length; i++)
        {
            tema.UpdateRaw(closes[i]);
            decimal expected = 3m * ema1[i] - 3m * ema2[i] + ema3[i];
            Check.Close(expected, tema.Value, because: $"index {i}");
        }
    }

    [Fact]
    public void It_cancels_lag_on_a_linear_ramp_and_tracks_a_quadratic_ramp_more_closely_than_DEMA()
    {
        // TEMA eliminates steady-state lag on both linear and quadratic ramps.
        TripleExponentialMovingAverage temaLinear = new(10);
        for (int i = 1; i <= 200; i++)
        {
            temaLinear.UpdateRaw(i);
        }

        Assert.True(Math.Abs(200m - temaLinear.Value) < 0.000001m, $"TEMA linear lag {200m - temaLinear.Value}");

        TripleExponentialMovingAverage temaQuad = new(10);
        DoubleExponentialMovingAverage demaQuad = new(10);
        for (int i = 1; i <= 200; i++)
        {
            decimal y = i * (decimal)i;
            temaQuad.UpdateRaw(y);
            demaQuad.UpdateRaw(y);
        }

        decimal expectedEnd = 200m * 200m;
        decimal temaErr = Math.Abs(expectedEnd - temaQuad.Value);
        decimal demaErr = Math.Abs(expectedEnd - demaQuad.Value);
        Assert.True(temaErr < 0.001m, $"TEMA quadratic lag {temaErr}");
        Assert.True(temaErr < demaErr, $"Expected TEMA error ({temaErr}) < DEMA error ({demaErr})");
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
        tema.UpdateRaw(500m);

        tema.Reset();

        Assert.False(tema.HasInputs);
        Assert.False(tema.IsInitialized);
        Assert.Equal(0m, tema.Value);
        Assert.Equal(0, tema.Count);

        tema.UpdateRaw(2m);
        Assert.Equal(2m, tema.Value);
        tema.UpdateRaw(4m);
        Assert.Equal(3.75m, tema.Value);
    }
}
