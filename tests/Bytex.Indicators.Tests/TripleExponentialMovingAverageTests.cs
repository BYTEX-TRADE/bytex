using Bytex.Core.Model;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// TEMA (Mulloy, 1994): 3 * EMA(x) - 3 * EMA(EMA(x)) + EMA(EMA(EMA(x))). Every EMA follows the engine's EMA
// convention (first-value seed), so there is no undefined prefix; the engine raises IsInitialized once N inputs
// have been seen, the same rule as DEMA.
public class TripleExponentialMovingAverageTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // N = 3, alpha = 0.5
        // x     2   4     8
        // EMA1  2   3     5.5
        // EMA2  2   2.5   4
        // EMA3  2   2.25  3.125
        // TEMA  2   3.75  7.625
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
    public void A_constant_series_stays_on_the_constant()
    {
        TripleExponentialMovingAverage tema = new(10);
        for (int i = 0; i < 50; i++)
        {
            tema.UpdateRaw(42.5m);
            Assert.Equal(42.5m, tema.Value);
        }
    }

    [Fact]
    public void It_tracks_a_steady_trend_more_closely_than_the_plain_EMA()
    {
        // The whole point of TEMA: the EMA lag on a linear ramp is cancelled, one order further than DEMA.
        TripleExponentialMovingAverage tema = new(10);
        ExponentialMovingAverage ema = new(10);
        for (int i = 1; i <= 200; i++)
        {
            tema.UpdateRaw(i);
            ema.UpdateRaw(i);
        }

        Assert.True(Math.Abs(200m - tema.Value) < 0.000001m, $"TEMA lag {200m - tema.Value}");
        Check.Close(4.5m, 200m - ema.Value, 0.000001m); // steady-state EMA lag on a unit ramp is (1 - alpha) / alpha = (N - 1) / 2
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
    public void A_step_from_a_flat_series_lands_on_the_starter_issue_value()
    {
        // Period 3, seven prices of 8 then 16. The final stages are EMA1 12, EMA2 10, EMA3 9,
        // so TEMA is 3 * 12 - 3 * 10 + 9 = 15.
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
        decimal[] inputs = [10m, 12.5m, 9.25m, 100m];
        foreach (decimal input in inputs)
        {
            tema.UpdateRaw(input);
            Assert.Equal(input, tema.Value);
            Assert.True(tema.IsInitialized);
        }
    }

    [Fact]
    public void Quotes_contribute_the_configured_side()
    {
        // Ask side, period 3: the asks 12 then 16 give EMA1 14, EMA2 13, EMA3 12.5,
        // so TEMA is 3 * 14 - 3 * 13 + 12.5 = 15.5. The bids must not leak in.
        TripleExponentialMovingAverage tema = new(3, PriceType.Ask);

        tema.Update(Make.Quote(bid: 10m, ask: 12m));
        tema.Update(Make.Quote(bid: 10m, ask: 16m));

        Assert.Equal(PriceType.Ask, tema.PriceType);
        Assert.Equal(15.5m, tema.Value);
    }

    [Fact]
    public void It_cancels_the_lag_on_a_quadratic_ramp_where_EMA_and_DEMA_do_not()
    {
        // x = t^2 / 100, period 10. In steady state the EMA lags by about 35.55 and the DEMA, which
        // cancels the linear term only, still lags by 0.405. The third stage cancels the quadratic
        // term as well, so the TEMA sits on the curve itself.
        TripleExponentialMovingAverage tema = new(10);
        DoubleExponentialMovingAverage dema = new(10);
        ExponentialMovingAverage ema = new(10);
        decimal last = 0m;
        for (int t = 1; t <= 400; t++)
        {
            last = t * t / 100m;
            tema.UpdateRaw(last);
            dema.UpdateRaw(last);
            ema.UpdateRaw(last);
        }

        Assert.True(Math.Abs(last - tema.Value) < 0.000001m, $"TEMA lag {last - tema.Value}");
        Check.Close(0.405m, last - dema.Value, 0.000001m);
        Assert.True(last - ema.Value > 30m, $"EMA lag {last - ema.Value}");
    }

    [Fact]
    public void A_step_overshoots_before_it_settles()
    {
        // Period 3, flat at 8, then flat at 16. Hand-worked stages give TEMA 15 on the step bar,
        // then 16.5 twice and 16.25: the lag cancellation overshoots the new level before settling
        // on it. Pinning this keeps the behaviour a documented property, not a surprise.
        TripleExponentialMovingAverage tema = new(3);
        for (int i = 0; i < 7; i++)
        {
            tema.UpdateRaw(8m);
        }

        decimal[] want = [15m, 16.5m, 16.5m, 16.25m, 16.0625m];
        foreach (decimal expected in want)
        {
            tema.UpdateRaw(16m);
            Assert.Equal(expected, tema.Value);
        }
    }

    [Fact]
    public void Scaling_and_shifting_the_input_scales_and_shifts_the_value()
    {
        // Every stage is a weighted average with weights summing to one, so the combination is
        // affine-equivariant: TEMA(a * x + b) = a * TEMA(x) + b at every bar, warm-up included.
        TripleExponentialMovingAverage plain = new(7);
        TripleExponentialMovingAverage moved = new(7);
        foreach (decimal close in Series.Closes)
        {
            plain.UpdateRaw(close);
            moved.UpdateRaw(3m * close + 11m);
            Check.Close(3m * plain.Value + 11m, moved.Value, 0.000000001m);
        }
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

        // If any inner EMA had kept its state the first value after a reset would not be the input itself.
        tema.UpdateRaw(2m);
        Assert.Equal(2m, tema.Value);
        tema.UpdateRaw(4m);
        Assert.Equal(3.75m, tema.Value);
    }
}
