using Bytex.Core.Model;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// TEMA (Mulloy, 1994): 3 * EMA(x) - 3 * EMA(EMA(x)) + EMA(EMA(EMA(x))). All three EMAs follow
// the engine's first-value-seed convention; IsInitialized flips once N inputs have been seen.
public class TripleExponentialMovingAverageTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // N = 3, alpha = 0.5
        // x     2     4      8      16
        // EMA1  2     3      5.5    10.75
        // EMA2  2     2.5    4      7.375
        // EMA3  2     2.25   3.125  5.25
        // TEMA  2     3.75   7.625  15.375
        TripleExponentialMovingAverage tema = new(3);
        decimal[] inputs = [2m, 4m, 8m, 16m];
        decimal[] want = [2m, 3.75m, 7.625m, 15.375m];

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
    public void It_cancels_lag_on_both_linear_and_quadratic_trends()
    {
        // TEMA cancels steady-state lag on a linear ramp (like DEMA) and also on a quadratic curve,
        // where DEMA still trails behind.
        TripleExponentialMovingAverage temaLinear = new(10);
        for (int i = 1; i <= 200; i++)
        {
            temaLinear.UpdateRaw(i);
        }

        Assert.True(Math.Abs(200m - temaLinear.Value) < 0.000001m, $"TEMA linear lag {200m - temaLinear.Value}");

        TripleExponentialMovingAverage temaQuad = new(10);
        DoubleExponentialMovingAverage demaQuad = new(10);
        for (int i = 1; i <= 250; i++)
        {
            decimal y = (decimal)i * i;
            temaQuad.UpdateRaw(y);
            demaQuad.UpdateRaw(y);
        }

        decimal target = 250m * 250m;
        decimal temaErr = Math.Abs(target - temaQuad.Value);
        decimal demaErr = Math.Abs(target - demaQuad.Value);
        Assert.True(temaErr < 0.001m, $"TEMA quadratic lag {temaErr}");
        Assert.True(temaErr < demaErr / 1000m, $"expected TEMA ({temaErr}) to track quadratic far tighter than DEMA ({demaErr})");
    }

    [Fact]
    public void A_constant_series_stays_exact()
    {
        TripleExponentialMovingAverage tema = new(12);
        for (int i = 0; i < 40; i++)
        {
            tema.UpdateRaw(123.45m);
            Assert.Equal(123.45m, tema.Value);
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
    public void A_period_below_one_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new TripleExponentialMovingAverage(period));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(3)]
    public void Reset_clears_all_three_inner_averages(int inputs)
    {
        TripleExponentialMovingAverage tema = new(3);
        decimal[] previous = [900m, 100m, 50m];
        for (int i = 0; i < inputs; i++)
        {
            tema.UpdateRaw(previous[i]);
        }

        tema.Reset();

        Assert.False(tema.HasInputs);
        Assert.False(tema.IsInitialized);
        Assert.Equal(0m, tema.Value);
        Assert.Equal(0, tema.Count);

        tema.UpdateRaw(2m);
        Assert.Equal(2m, tema.Value);
        Assert.True(tema.HasInputs);
        Assert.False(tema.IsInitialized);
        tema.UpdateRaw(4m);
        Assert.Equal(3.75m, tema.Value);
        tema.UpdateRaw(8m);
        Assert.Equal(7.625m, tema.Value);
        Assert.True(tema.IsInitialized);
        Assert.Equal(3, tema.Count);
    }

    [Fact]
    public void Period_one_returns_each_input_unchanged()
    {
        TripleExponentialMovingAverage tema = new(1);
        decimal[] inputs = [decimal.MaxValue, decimal.MinValue, 1e-28m, -1e-28m, 0m];

        foreach (decimal x in inputs)
        {
            tema.UpdateRaw(x);
            Assert.True(tema.IsInitialized);
            Assert.Equal(x, tema.Value);
        }
    }

    [Fact]
    public void Constant_large_decimal_stays_exact_without_overflow()
    {
        TripleExponentialMovingAverage tema = new(5);
        decimal large = decimal.MaxValue;

        for (int i = 0; i < 10; i++)
        {
            tema.UpdateRaw(large);
            Assert.Equal(large, tema.Value);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void Intermediate_overflow_does_not_discard_a_representable_result(int sign)
    {
        TripleExponentialMovingAverage tema = new(3);
        tema.UpdateRaw(-sign * 6e28m);
        tema.UpdateRaw(sign * 6e28m);

        // EMA1 = 0, EMA2 = -sign * 3e28, EMA3 = -sign * 4.5e28.
        // The correction is sign * 9e28, but the final result fits.
        Assert.Equal(sign * 4.5e28m, tema.Value);
    }

    [Fact]
    public void A_result_outside_decimal_range_throws_and_reset_allows_reuse()
    {
        TripleExponentialMovingAverage tema = new(3);
        tema.UpdateRaw(0m);
        tema.UpdateRaw(decimal.MaxValue);
        Assert.Throws<OverflowException>(() => tema.UpdateRaw(decimal.MaxValue));

        tema.Reset();
        tema.UpdateRaw(2m);
        Assert.Equal(2m, tema.Value);
        Assert.Equal(1, tema.Count);
        Assert.False(tema.IsInitialized);
    }

    [Fact]
    public void Subquantum_updates_follow_the_inner_ema_rounding()
    {
        TripleExponentialMovingAverage tema = new(3);
        tema.UpdateRaw(0m);
        tema.UpdateRaw(1e-28m);
        // Half of the smallest decimal rounds to zero in each EMA.
        Assert.Equal(0m, tema.Value);

        tema.UpdateRaw(2e-28m);
        // EMA1 = 1e-28, EMA2 = EMA3 = 0.
        Assert.Equal(3e-28m, tema.Value);
        Assert.True(tema.IsInitialized);
    }

    [Fact]
    public void The_largest_period_does_not_overflow_alpha_calculation()
    {
        TripleExponentialMovingAverage tema = new(int.MaxValue);
        tema.UpdateRaw(1e-28m);
        tema.UpdateRaw(1e-28m);
        Assert.Equal(1e-28m, tema.Value);
        Assert.False(tema.IsInitialized);
    }

    [Fact]
    public void Quote_updates_respect_configured_price_type()
    {
        TripleExponentialMovingAverage bid = new(3, PriceType.Bid);
        TripleExponentialMovingAverage ask = new(3, PriceType.Ask);
        TripleExponentialMovingAverage mid = new(3, PriceType.Mid);

        bid.Update(Make.Quote(100m, 102m));
        ask.Update(Make.Quote(100m, 102m));
        mid.Update(Make.Quote(100m, 102m));

        Assert.Equal(100m, bid.Value);
        Assert.Equal(102m, ask.Value);
        Assert.Equal(101m, mid.Value);

        bid.Update(Make.Quote(104m, 108m));
        ask.Update(Make.Quote(104m, 108m));
        mid.Update(Make.Quote(104m, 108m));

        Assert.Equal(103.5m, bid.Value);
        Assert.Equal(107.25m, ask.Value);
        Assert.Equal(105.375m, mid.Value);
    }
}
