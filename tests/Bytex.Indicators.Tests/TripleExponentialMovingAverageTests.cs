using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// TEMA (Mulloy, 1994): 3 * EMA1 - 3 * EMA2 + EMA3, each stage smoothing the preceding one with the
// same period. All three EMAs follow the engine's EMA convention (first-value seed), so there is no
// undefined prefix; the engine raises IsInitialized once N inputs have been seen, as it does for DEMA.
// Every expectation below is derived by hand or by the naive Reference implementation, never by
// running the class under test.
public class TripleExponentialMovingAverageTests
{
    [Fact]
    public void The_starter_example_lands_on_fifteen()
    {
        // Period 3, alpha = 0.5. Seven prices of 8 hold every stage at 8; the jump to 16 then gives
        // EMA1 = 12, EMA2 = 10, EMA3 = 9, so TEMA = 3*12 - 3*10 + 9 = 15.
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
    public void Values_match_a_hand_computed_table()
    {
        // N = 3, alpha = 0.5
        // x     2    4      8       16
        // EMA1  2    3      5.5     10.75
        // EMA2  2    2.5    4       7.375
        // EMA3  2    2.25   3.125   5.25
        // TEMA  2    3.75   7.625   15.375
        TripleExponentialMovingAverage tema = new(3);
        decimal[] want = [2m, 3.75m, 7.625m, 15.375m];
        decimal[] inputs = [2m, 4m, 8m, 16m];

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
    public void A_period_of_one_reproduces_every_input()
    {
        // Alpha is 1, so each stage is its input and 3x - 3x + x = x, sign and zero included.
        TripleExponentialMovingAverage tema = new(1);
        decimal[] inputs = [5m, 0m, -3m, 100m, -100m];

        foreach (decimal input in inputs)
        {
            tema.UpdateRaw(input);
            Assert.Equal(input, tema.Value);
            Assert.True(tema.IsInitialized);
        }
    }

    [Fact]
    public void A_constant_series_stays_on_the_constant_even_at_the_decimal_extremes()
    {
        // The rearranged form never triples a stage, so a flat series at the edge of the decimal
        // range is exact where the textbook 3 * EMA1 would overflow.
        foreach (decimal level in new[] { 42m, -7.5m, decimal.MaxValue, decimal.MinValue })
        {
            TripleExponentialMovingAverage tema = new(7);
            for (int i = 0; i < 10; i++)
            {
                tema.UpdateRaw(level);
                Assert.Equal(level, tema.Value);
            }
        }
    }

    [Fact]
    public void It_tracks_a_steady_trend_more_closely_than_the_plain_EMA()
    {
        // The whole point of TEMA: on a linear ramp the EMA lag (N - 1) / 2 is cancelled by the
        // second difference of the stages, so the value settles on the price itself.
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
    public void Before_any_input_it_reports_nothing_and_a_single_input_is_its_own_value()
    {
        TripleExponentialMovingAverage tema = new(20);

        Assert.Equal("TEMA(20)", tema.Name);
        Assert.False(tema.HasInputs);
        Assert.False(tema.IsInitialized);
        Assert.Equal(0m, tema.Value);
        Assert.Equal(0, tema.Count);

        tema.UpdateRaw(123m);

        Assert.True(tema.HasInputs);
        Assert.False(tema.IsInitialized);
        Assert.Equal(123m, tema.Value);
        Assert.Equal(1, tema.Count);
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
        tema.UpdateRaw(100m);

        tema.Reset();

        Assert.False(tema.HasInputs);
        Assert.False(tema.IsInitialized);
        Assert.Equal(0m, tema.Value);
        Assert.Equal(0, tema.Count);

        // If any inner EMA had kept its state, the replay would not reproduce the hand table.
        tema.UpdateRaw(2m);
        Assert.Equal(2m, tema.Value);
        tema.UpdateRaw(4m);
        Assert.Equal(3.75m, tema.Value);
        tema.UpdateRaw(8m);
        Assert.Equal(7.625m, tema.Value);
    }

    [Fact]
    public void The_factory_builds_it_by_name_with_the_conventional_default()
    {
        BuiltinIndicatorFactory factory = new();

        TripleExponentialMovingAverage byDefault = Assert.IsType<TripleExponentialMovingAverage>(
            factory.Create("TEMA", new Dictionary<string, string>()));
        Assert.Equal("TEMA(20)", byDefault.Name);
        Assert.Equal(MovingAverage.DefaultPeriod, byDefault.Period);

        TripleExponentialMovingAverage byPeriod = Assert.IsType<TripleExponentialMovingAverage>(
            factory.Create("tema", new Dictionary<string, string> { ["period"] = "9" }));
        Assert.Equal("TEMA(9)", byPeriod.Name);
    }
}
