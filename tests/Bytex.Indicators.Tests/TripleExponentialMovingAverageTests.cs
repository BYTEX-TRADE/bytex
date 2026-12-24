using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// TEMA: 3 * EMA(x) - 3 * EMA(EMA(x)) + EMA(EMA(EMA(x))), with each stage seeded by its
// first input like the engine's EMA. IsInitialized becomes true once N inputs have been seen.
public class TripleExponentialMovingAverageTests
{
    [Fact]
    public void Period_three_matches_the_hand_derived_example()
    {
        // Issue example: N = 3, alpha = 0.5, seven 8s then 16.
        // Final EMA stages are 12, 10 and 9, so TEMA = 3*12 - 3*10 + 9 = 15.
        TripleExponentialMovingAverage tema = new(3);
        foreach (decimal _ in Enumerable.Repeat(8m, 7))
        {
            tema.UpdateRaw(8m);
        }

        tema.UpdateRaw(16m);

        Assert.Equal(15m, tema.Value);
    }

    [Fact]
    public void Preserves_a_large_representable_plateau_without_scaling_overflow()
    {
        foreach (decimal plateau in new[] { 5e28m, -5e28m })
        {
            TripleExponentialMovingAverage tema = new(3);
            for (int i = 0; i < 3; i++)
            {
                tema.UpdateRaw(plateau);
                Assert.Equal(plateau, tema.Value);
            }

            Assert.True(tema.IsInitialized);
        }
    }

    [Fact]
    public void Values_match_an_independent_reference_on_the_long_series()
    {
        decimal[] closes = Bytex.Indicators.Tests.Support.Series.Closes;
        decimal[] want = NaiveTema(closes, 7);
        TripleExponentialMovingAverage tema = new(7);

        for (int i = 0; i < closes.Length; i++)
        {
            tema.UpdateRaw(closes[i]);
            Bytex.Indicators.Tests.Support.Check.Close(want[i], tema.Value, because: $"index {i}");
        }
    }

    [Fact]
    public void It_tracks_a_steady_trend_more_closely_than_the_plain_EMA()
    {
        // TEMA's 3, -3, 1 combination cancels the steady-state lag of all three EMA stages
        // on a unit ramp; the plain EMA keeps the (N - 1) / 2 lag.
        TripleExponentialMovingAverage tema = new(10);
        ExponentialMovingAverage ema = new(10);
        for (int i = 1; i <= 200; i++)
        {
            tema.UpdateRaw(i);
            ema.UpdateRaw(i);
        }

        Assert.True(Math.Abs(200m - tema.Value) < 0.000001m, $"TEMA lag {200m - tema.Value}");
        Check.Close(4.5m, 200m - ema.Value, 0.000001m);
    }

    [Fact]
    public void Period_one_reproduces_each_input_price()
    {
        TripleExponentialMovingAverage tema = new(1);
        foreach (decimal value in new[] { 3m, 17.5m, 9.25m, 0m })
        {
            tema.UpdateRaw(value);
            Assert.True(tema.IsInitialized);
            Assert.Equal(value, tema.Value);
        }
    }

    [Fact]
    public void Becomes_initialized_on_exactly_the_nth_input_and_resets_cleanly()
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

        tema.Reset();
        Assert.False(tema.HasInputs);
        Assert.False(tema.IsInitialized);
        Assert.Equal(0m, tema.Value);
        Assert.Equal(0, tema.Count);

        tema.UpdateRaw(2m);
        Assert.Equal(2m, tema.Value);
        Assert.False(tema.IsInitialized);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_period_below_one_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new TripleExponentialMovingAverage(period));
    }

    [Fact]
    public void Factory_creates_tema_and_honours_the_period()
    {
        BuiltinIndicatorFactory factory = new();
        Assert.Contains("TEMA", factory.Names);

        TripleExponentialMovingAverage tema = Assert.IsType<TripleExponentialMovingAverage>(
            factory.Create("TEMA", new Dictionary<string, string> { ["period"] = "3" }));

        Assert.Equal(3, tema.Period);
    }

    private static decimal[] NaiveTema(decimal[] xs, int period)
    {
        decimal alpha = 2m / (period + 1m);
        decimal[] result = new decimal[xs.Length];
        decimal e1 = 0m, e2 = 0m, e3 = 0m;
        for (int i = 0; i < xs.Length; i++)
        {
            e1 = i == 0 ? xs[i] : e1 + alpha * (xs[i] - e1);
            e2 = i == 0 ? e1 : e2 + alpha * (e1 - e2);
            e3 = i == 0 ? e2 : e3 + alpha * (e2 - e3);
            result[i] = 3m * e1 - 3m * e2 + e3;
        }

        return result;
    }
}
