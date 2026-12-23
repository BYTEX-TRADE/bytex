using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// TEMA (Mulloy): 3 * EMA(x) - 3 * EMA(EMA(x)) + EMA(EMA(EMA(x))). Every stage uses the engine's EMA convention
// (first-value seed) and the same period, so there is no undefined prefix; IsInitialized follows the third stage.
public class TripleExponentialMovingAverageTests
{
    [Fact]
    public void Values_match_the_hand_computed_stages_in_the_issue()
    {
        // N = 3, alpha = 0.5. After seven 8s every stage is 8. The 16 then gives:
        // EMA1 = 0.5 * 16 + 0.5 * 8 = 12, EMA2 = 0.5 * 12 + 0.5 * 8 = 10, EMA3 = 0.5 * 10 + 0.5 * 8 = 9,
        // TEMA = 3 * 12 - 3 * 10 + 9 = 15.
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
        // x     2   4    8
        // EMA1  2   3    5.5
        // EMA2  2   2.5  4
        // EMA3  2   2.25 3.125
        // TEMA  2   3.75 7.625   (3*5.5 - 3*4 + 3.125)
        TripleExponentialMovingAverage tema = new(3);
        decimal[] want = [2m, 3.75m, 7.625m];
        decimal[] inputs = [2m, 4m, 8m];

        for (int i = 0; i < inputs.Length; i++)
        {
            tema.UpdateRaw(inputs[i]);
            Assert.Equal(want[i], tema.Value);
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
    public void Period_one_reproduces_each_input_price()
    {
        TripleExponentialMovingAverage tema = new(1);

        foreach (decimal price in new[] { 5m, 9m, 0m, 123.45m, 2m })
        {
            tema.UpdateRaw(price);
            Assert.Equal(price, tema.Value);
        }
    }

    [Fact]
    public void It_tracks_a_steady_trend_more_closely_than_the_plain_EMA()
    {
        // All three smoothing stages have the same linear-ramp lag, and the 3, -3, 1 weights cancel it.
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

        // If any inner EMA had kept its state the first values after a reset would not be 2, 3.75.
        tema.UpdateRaw(2m);
        Assert.Equal(2m, tema.Value);
        tema.UpdateRaw(4m);
        Assert.Equal(3.75m, tema.Value);
    }
}
