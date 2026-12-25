using System.Globalization;
using Bytex.Core.Indicators;
using Bytex.Core.Model;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// TEMA (Mulloy, 1994): 3 * EMA1 - 3 * EMA2 + EMA3.
// All three EMA stages share the same period and follow the engine's first-value EMA seed;
// IsInitialized flips on the Nth observation. Unlike EMA (linear lag) and DEMA (quadratic lag),
// TEMA annihilates both first-order and second-order polynomial trend lag in steady state.
public class TripleExponentialMovingAverageTests
{
    [Fact]
    public void Values_match_the_specification_hand_computed_case()
    {
        // Period 3 (alpha = 0.5): seven prices of 8 followed by 16.
        // After the 8th input: EMA1 = 12, EMA2 = 10, EMA3 = 9 => TEMA = 3*12 - 3*10 + 9 = 15.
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
    public void Values_match_a_hand_computed_table_with_exact_dyadic_fractions()
    {
        // N = 3, alpha = 0.5 (all steps are exact terminating binary fractions).
        // x     2    4      8       16       4
        // EMA1  2    3      5.5     10.75    7.375
        // EMA2  2    2.5    4       7.375    7.375
        // EMA3  2    2.25   3.125   5.25     6.3125
        // TEMA  2    3.75   7.625   15.375   6.3125
        TripleExponentialMovingAverage tema = new(3);
        decimal[] inputs = [2m, 4m, 8m, 16m, 4m];
        decimal[] want = [2m, 3.75m, 7.625m, 15.375m, 6.3125m];

        for (int i = 0; i < inputs.Length; i++)
        {
            tema.UpdateRaw(inputs[i]);
            Assert.Equal(want[i], tema.Value);
        }
    }

    [Theory]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(7)]
    [InlineData(10)]
    [InlineData(20)]
    [InlineData(50)]
    public void Values_match_the_naive_decimal_reference_on_long_series(int period)
    {
        foreach (decimal[] series in new[] { Series.Closes, Series.StockChartsCloses })
        {
            decimal[] want = Reference.Tema(series, period);
            TripleExponentialMovingAverage tema = new(period);

            for (int i = 0; i < series.Length; i++)
            {
                tema.UpdateRaw(series[i]);
                Check.Close(want[i], tema.Value, because: $"period {period}, index {i}");
            }
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(10)]
    [InlineData(20)]
    [InlineData(50)]
    public void Values_match_exact_rational_arithmetic_reference_without_drift(int period)
    {
        // Compares against an independent arbitrary-precision BigInteger rational evaluator
        // with zero intermediate rounding error across all 40 bars.
        decimal[] closes = Series.Closes;
        decimal[] exact = Reference.TemaExactRational(closes, period);
        TripleExponentialMovingAverage tema = new(period);

        for (int i = 0; i < closes.Length; i++)
        {
            tema.UpdateRaw(closes[i]);
            Check.Close(exact[i], tema.Value, tolerance: 0.000000000000000000001m, because: $"exact rational period {period}, index {i}");
        }
    }

    [Fact]
    public void Period_one_reproduces_each_input_price_exactly()
    {
        TripleExponentialMovingAverage tema = new(1);
        decimal[] inputs = [10m, 25.5m, 17.25m, 0m, -12.375m, 100.123456789m, 42m];

        foreach (decimal x in inputs)
        {
            tema.UpdateRaw(x);
            Assert.True(tema.HasInputs);
            Assert.True(tema.IsInitialized);
            Assert.Equal(x, tema.Value);
        }
    }

    [Theory]
    [InlineData(2, 100.25)]
    [InlineData(3, 42.125)]
    [InlineData(7, 99999.99)]
    [InlineData(20, 0.00012345)]
    [InlineData(100, 1234.5678)]
    public void Constant_series_equals_the_constant_exactly_without_rounding_drift(int period, decimal price)
    {
        TripleExponentialMovingAverage tema = new(period);
        for (int i = 0; i < period + 25; i++)
        {
            tema.UpdateRaw(price);
            Assert.Equal(price, tema.Value);
        }

        Assert.True(tema.IsInitialized);
    }

    [Fact]
    public void Linear_ramp_converges_to_zero_steady_state_lag()
    {
        // On x[t] = t, EMA lags by (N - 1) / 2 = 4.5 for N = 10, while TEMA cancels linear lag completely.
        const int period = 10;
        TripleExponentialMovingAverage tema = new(period);
        ExponentialMovingAverage ema = new(period);

        for (int t = 1; t <= 250; t++)
        {
            tema.UpdateRaw(t);
            ema.UpdateRaw(t);
        }

        Check.Close(250m, tema.Value, tolerance: 0.000001m, because: "TEMA cancels linear ramp lag");
        Check.Close(4.5m, 250m - ema.Value, tolerance: 0.000001m, because: "EMA lags unit ramp by (N-1)/2");
    }

    [Fact]
    public void Quadratic_ramp_eliminates_second_order_lag_where_ema_and_dema_lag()
    {
        // The defining property of TEMA over DEMA (Mulloy, 1994):
        // With lag operator B, 1 - TEMA = (1 - E)^3 annihilates degree-2 polynomials x[t] = t^2,
        // whereas 1 - DEMA = (1 - E)^2 leaves a constant lag of 2 * ((N - 1) / 2)^2 = (N - 1)^2 / 2.
        // For N = 10: DEMA steady-state lag = 81 / 2 = 40.5, while TEMA steady-state lag -> 0.
        const int period = 10;
        TripleExponentialMovingAverage tema = new(period);
        DoubleExponentialMovingAverage dema = new(period);
        ExponentialMovingAverage ema = new(period);

        for (int t = 1; t <= 350; t++)
        {
            decimal x = (decimal)t * t;
            tema.UpdateRaw(x);
            dema.UpdateRaw(x);
            ema.UpdateRaw(x);
        }

        decimal target = 350m * 350m;
        Check.Close(target, tema.Value, tolerance: 0.0001m, because: "TEMA cancels quadratic trend lag");
        Check.Close(40.5m, target - dema.Value, tolerance: 0.001m, because: "DEMA lags t^2 by (N-1)^2 / 2");
        Assert.True(target - ema.Value > 1000m, "plain EMA lag grows linearly on a quadratic trend");
    }

    [Fact]
    public void Step_function_matches_exact_overshoot_trajectory_before_converging()
    {
        // Exact closed-form dyadic overshoot for period 3 (alpha = 0.5), flat 8 -> flat 16:
        //   bar 1 of 16: EMA1=12,   EMA2=10,    EMA3=9      => TEMA = 15
        //   bar 2 of 16: EMA1=14,   EMA2=12,    EMA3=10.5   => TEMA = 16.5
        //   bar 3 of 16: EMA1=15,   EMA2=13.5,  EMA3=12     => TEMA = 16.5
        //   bar 4 of 16: EMA1=15.5, EMA2=14.5,  EMA3=13.25  => TEMA = 16.25
        TripleExponentialMovingAverage exactStep = new(3);
        for (int i = 0; i < 7; i++)
        {
            exactStep.UpdateRaw(8m);
        }

        decimal[] expectedOvershoot = [15m, 16.5m, 16.5m, 16.25m, 16.0625m];
        foreach (decimal want in expectedOvershoot)
        {
            exactStep.UpdateRaw(16m);
            Assert.Equal(want, exactStep.Value);
        }

        // Also check bounded overshoot and asymptotic convergence at period 5.
        TripleExponentialMovingAverage tema = new(5);
        for (int i = 0; i < 15; i++)
        {
            tema.UpdateRaw(10m);
        }

        Assert.Equal(10m, tema.Value);

        decimal peak = decimal.MinValue;
        for (int i = 0; i < 120; i++)
        {
            tema.UpdateRaw(20m);
            if (tema.Value > peak)
            {
                peak = tema.Value;
            }
        }

        Assert.True(peak > 20m, $"expected step-response overshoot above 20, got peak {peak}");
        Check.Close(20m, tema.Value, tolerance: 0.0000001m, because: "TEMA converges back to the new plateau");
    }

    [Fact]
    public void Large_opposite_sign_swing_matches_exact_dyadic_result_without_overflow()
    {
        // Period 3 (alpha = 0.5) jumping across zero at extreme scale (+7e28 -> -7e28):
        //   +7e28 -> e1=+7e28, e2=+7e28,   e3=+7e28    => TEMA = +7e28  (naive 3m * EMA1 overflows 7.92e28)
        //   -7e28 -> e1=0,     e2=+3.5e28, e3=+5.25e28 => step = -3.5e28 (3m * step = -10.5e28 overflows 7.92e28!)
        // Repeated addition e3 + step + step + step keeps every intermediate within +/-5.25e28 and lands on -5.25e28.
        TripleExponentialMovingAverage extreme = new(3);
        extreme.UpdateRaw(7e28m);
        Assert.Equal(7e28m, extreme.Value);
        extreme.UpdateRaw(-7e28m);
        Assert.Equal(-5.25e28m, extreme.Value);
        extreme.UpdateRaw(7e28m);
        Assert.Equal(4.375e28m, extreme.Value);
    }

    [Fact]
    public void Very_small_positive_prices_match_exact_rational_reference()
    {
        decimal[] tiny = [1e-18m, 2.5e-18m, 1.25e-18m, 4e-18m, 3e-18m, 0.5e-18m, 2e-18m, 5e-18m];
        decimal[] exact = Reference.TemaExactRational(tiny, 3);
        TripleExponentialMovingAverage tema = new(3);

        for (int i = 0; i < tiny.Length; i++)
        {
            tema.UpdateRaw(tiny[i]);
            Check.Close(exact[i], tema.Value, tolerance: 1e-26m, because: $"tiny index {i}");
        }
    }

    [Theory]
    [InlineData(2.5, 1000.0)]
    [InlineData(-3.0, 500.5)]
    [InlineData(0.01, -25.0)]
    public void Affine_invariance_holds_under_scaling_and_shifting(decimal scale, decimal offset)
    {
        // TEMA is a linear filter whose weights sum to 1: TEMA(a * x + b) == a * TEMA(x) + b.
        TripleExponentialMovingAverage raw = new(9);
        TripleExponentialMovingAverage transformed = new(9);

        foreach (decimal x in Series.Closes)
        {
            raw.UpdateRaw(x);
            transformed.UpdateRaw(scale * x + offset);
            Check.Close(scale * raw.Value + offset, transformed.Value, because: $"scale={scale}, offset={offset}");
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(10)]
    public void Warmup_sets_HasInputs_on_bar_one_and_IsInitialized_on_exactly_the_Nth_input(int period)
    {
        TripleExponentialMovingAverage tema = new(period);
        Assert.False(tema.HasInputs);
        Assert.False(tema.IsInitialized);
        Assert.Equal(0, tema.Count);
        Assert.Equal(0m, tema.Value);

        for (int i = 1; i < period; i++)
        {
            tema.UpdateRaw(100m + i);
            Assert.True(tema.HasInputs);
            Assert.False(tema.IsInitialized, $"period {period} after {i} inputs");
            Assert.Equal(i, tema.Count);
        }

        tema.UpdateRaw(100m + period);
        Assert.True(tema.HasInputs);
        Assert.True(tema.IsInitialized);
        Assert.Equal(period, tema.Count);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-50)]
    [InlineData(int.MinValue)]
    public void A_period_below_one_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new TripleExponentialMovingAverage(period));
    }

    [Fact]
    public void Reset_clears_all_three_inner_stages_and_replays_identically()
    {
        TripleExponentialMovingAverage tema = new(5);
        decimal[] firstPass = new decimal[Series.Closes.Length];

        for (int i = 0; i < Series.Closes.Length; i++)
        {
            tema.UpdateRaw(Series.Closes[i]);
            firstPass[i] = tema.Value;
        }

        tema.Reset();
        Assert.False(tema.HasInputs);
        Assert.False(tema.IsInitialized);
        Assert.Equal(0, tema.Count);
        Assert.Equal(0m, tema.Value);

        // If any of EMA1, EMA2, or EMA3 retained stale state, the first bar after Reset would not equal Closes[0].
        for (int i = 0; i < Series.Closes.Length; i++)
        {
            tema.UpdateRaw(Series.Closes[i]);
            Assert.Equal(firstPass[i], tema.Value);
        }
    }

    [Theory]
    [InlineData(PriceType.Bid, 99, 101, 99)]
    [InlineData(PriceType.Ask, 99, 101, 101)]
    [InlineData(PriceType.Mid, 99, 101, 100)]
    [InlineData(PriceType.Last, 99, 101, 100)]
    public void Quote_trade_and_bar_inputs_respect_configured_PriceType(PriceType priceType, int bid, int ask, int expectedQuotePrice)
    {
        TripleExponentialMovingAverage fromQuote = new(3, priceType);
        fromQuote.Update(Make.Quote(bid, ask));
        Assert.Equal(priceType, fromQuote.PriceType);
        Assert.Equal(expectedQuotePrice, fromQuote.Value);

        // Multi-bar asymmetric quote check: Ask updates must never leak Bid across any of the 3 EMA stages.
        // Period 3 (alpha = 0.5): Ask 12 -> 16 gives e1=14, e2=13, e3=12.5 => TEMA = 15.5.
        TripleExponentialMovingAverage askOnly = new(3, PriceType.Ask);
        askOnly.Update(Make.Quote(10m, 12m));
        Assert.Equal(12m, askOnly.Value);
        askOnly.Update(Make.Quote(10m, 16m));
        Assert.Equal(15.5m, askOnly.Value);

        TripleExponentialMovingAverage fromBar = new(3, priceType);
        TripleExponentialMovingAverage fromTrade = new(3, priceType);
        TripleExponentialMovingAverage fromRaw = new(3, priceType);

        foreach (Ohlcv b in Series.Bars.Take(10))
        {
            fromBar.Update(Make.Bar(b));
            fromTrade.Update(Make.Trade(b.Close));
            fromRaw.UpdateRaw(b.Close);
            Assert.Equal(fromRaw.Value, fromBar.Value);
            Assert.Equal(fromRaw.Value, fromTrade.Value);
        }
    }

    [Fact]
    public void Negative_and_zero_prices_match_exact_rational_reference()
    {
        decimal[] series = [-50m, -20m, 0m, 15.5m, -10.25m, 0m, 33.75m, -5m, 12m, -100m];
        decimal[] exact = Reference.TemaExactRational(series, 4);
        TripleExponentialMovingAverage tema = new(4);

        for (int i = 0; i < series.Length; i++)
        {
            tema.UpdateRaw(series[i]);
            Check.Close(exact[i], tema.Value, because: $"index {i}");
        }
    }

    [Fact]
    public void Large_representable_inputs_of_both_signs_do_not_overflow()
    {
        // Mirrors IndicatorArithmeticTests.Double_ema_handles_large_inputs_of_both_signs:
        // Naive 3m * _ema1.Value - 3m * _ema2.Value + _ema3.Value overflows decimal.MaxValue (~7.92e28) on 4e28m.
        // Period 3 (alpha = 0.5):
        //   4e28 -> e1=4e28,   e2=4e28,   e3=4e28    => TEMA = 4e28
        //   6e28 -> e1=5e28,   e2=4.5e28, e3=4.25e28 => TEMA = 5.75e28
        //   4e28 -> e1=4.5e28, e2=4.5e28, e3=4.375e28 => TEMA = 4.375e28
        foreach (decimal sign in new[] { -1m, 1m })
        {
            TripleExponentialMovingAverage tema = new(3);
            tema.UpdateRaw(sign * 4e28m);
            Assert.Equal(sign * 4e28m, tema.Value);
            tema.UpdateRaw(sign * 6e28m);
            Assert.Equal(sign * 5.75e28m, tema.Value);
            tema.UpdateRaw(sign * 4e28m);
            Assert.Equal(sign * 4.375e28m, tema.Value);
        }
    }

    [Fact]
    public void Overflow_during_update_leaves_all_stages_and_metadata_unchanged()
    {
        // Period 4 (alpha = 0.4): [0, ±7.8e28] lands on Value = ±6.1152e28 (Count = 2, not initialized).
        // A second ±7.8e28 keeps all three stages representable (±5.088e28, ±2.784e28, ±1.41312e28)
        // while the stepped TEMA overshoot (±8.13696e28) exceeds decimal.MaxValue.
        // Throwing must leave Value, Count, HasInputs, IsInitialized, and all three hidden EMA stages
        // identical to a clean twin that never saw the overflowing input.
        foreach (decimal sign in new[] { 1m, -1m })
        {
            TripleExponentialMovingAverage tema = new(4);
            TripleExponentialMovingAverage reference = new(4);

            tema.UpdateRaw(0m);
            reference.UpdateRaw(0m);
            tema.UpdateRaw(sign * 7.8e28m);
            reference.UpdateRaw(sign * 7.8e28m);
            Assert.Equal(sign * 6.1152e28m, tema.Value);

            Assert.Throws<OverflowException>(() => tema.UpdateRaw(sign * 7.8e28m));
            Assert.Equal(reference.Value, tema.Value);
            Assert.Equal(2, tema.Count);
            Assert.True(tema.HasInputs);
            Assert.False(tema.IsInitialized);

            // Subsequent valid inputs must match the clean twin exactly and initialize on input #4.
            tema.UpdateRaw(sign * 2e28m);
            reference.UpdateRaw(sign * 2e28m);
            Assert.Equal(sign * 3.58976e28m, tema.Value);
            Assert.Equal(reference.Value, tema.Value);
            Assert.Equal(3, tema.Count);
            Assert.False(tema.IsInitialized);

            tema.UpdateRaw(sign * 1e28m);
            reference.UpdateRaw(sign * 1e28m);
            Assert.Equal(sign * 1.706752e28m, tema.Value);
            Assert.Equal(reference.Value, tema.Value);
            Assert.Equal(4, tema.Count);
            Assert.True(tema.IsInitialized);
        }
    }

    [Fact]
    public void Largest_valid_period_does_not_overflow_and_advances()
    {
        TripleExponentialMovingAverage tema = new(int.MaxValue);
        tema.UpdateRaw(0m);
        Assert.Equal(0m, tema.Value);

        tema.UpdateRaw(1m);
        // After [0, 1]: e1 = alpha, e2 = alpha^2, e3 = alpha^3 => TEMA = 3*alpha - 3*alpha^2 + alpha^3 > 0.
        decimal alpha = 2m / (int.MaxValue + 1m);
        decimal expected = 3m * alpha - 3m * alpha * alpha + alpha * alpha * alpha;
        Check.Close(expected, tema.Value, tolerance: 0.000000000000000000000001m);
        Assert.True(tema.Value > 0m);
        Assert.False(tema.IsInitialized);
    }

    [Theory]
    [InlineData("TEMA")]
    [InlineData("tema")]
    [InlineData("Tema")]
    public void Factory_creates_tema_case_insensitively_with_defaults_and_parameters(string key)
    {
        BuiltinIndicatorFactory factory = new();

        IIndicator def = factory.Create(key, new Dictionary<string, string>());
        TripleExponentialMovingAverage defaultTema = Assert.IsType<TripleExponentialMovingAverage>(def);
        Assert.Equal("TEMA(20)", defaultTema.Name);
        Assert.Equal(20, defaultTema.Period);
        Assert.Equal(PriceType.Last, defaultTema.PriceType);

        IIndicator custom = factory.Create(key, new Dictionary<string, string>
        {
            ["period"] = "3",
            ["priceType"] = "Bid",
        });
        TripleExponentialMovingAverage customTema = Assert.IsType<TripleExponentialMovingAverage>(custom);
        Assert.Equal("TEMA(3)", customTema.Name);
        Assert.Equal(PriceType.Bid, customTema.PriceType);

        customTema.Update(Make.Quote(bid: 8m, ask: 12m));
        Assert.Equal(8m, customTema.Value);
    }

    [Fact]
    public void Factory_rejects_invalid_period_for_tema()
    {
        BuiltinIndicatorFactory factory = new();
        Assert.Throws<ArgumentOutOfRangeException>(() => factory.Create("TEMA", new Dictionary<string, string> { ["period"] = "0" }));
        Assert.Throws<ArgumentException>(() => factory.Create("TEMA", new Dictionary<string, string> { ["period"] = "abc" }));
    }

    [Fact]
    public void Name_formatting_is_culture_invariant()
    {
        CultureInfo previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo comma = (CultureInfo)CultureInfo.InvariantCulture.Clone();
            comma.NumberFormat.NumberDecimalSeparator = ",";
            CultureInfo.CurrentCulture = comma;

            TripleExponentialMovingAverage tema = new(21);
            Assert.Equal("TEMA(21)", tema.Name);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }
}
