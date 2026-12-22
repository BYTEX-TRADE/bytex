using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Larry Williams' %R: (HH - close) / (HH - LL) * -100 over period bars, in [-100, 0].
// A zero range (HH == LL) reports the -50 midpoint instead of dividing by zero.
public class WilliamsPercentRTests
{
    private static readonly (decimal High, decimal Low, decimal Close)[] IndependentSeries =
    [
        (101.50m, 99.00m, 100.25m),
        (102.80m, 100.10m, 102.40m),
        (103.50m, 101.20m, 101.80m),
        (104.00m, 101.50m, 104.00m),
        (103.20m, 98.50m, 98.50m),
        (100.00m, 97.00m, 99.10m),
        (101.25m, 98.75m, 100.50m),
        (102.00m, 99.50m, 101.00m),
        (101.50m, 100.00m, 100.75m),
        (101.00m, 101.00m, 101.00m),
        (101.00m, 101.00m, 101.00m),
        (101.00m, 101.00m, 101.00m),
        (101.00m, 101.00m, 101.00m),
        (101.00m, 101.00m, 101.00m),
        (105.75m, 100.25m, 103.00m),
        (106.50m, 102.00m, 105.125m),
        (104.80m, 99.80m, 100.30m),
        (103.10m, 99.10m, 101.90m),
        (107.25m, 101.75m, 106.00m),
        (106.90m, 103.40m, 104.15m),
    ];

    // Computed independently in Python with exact rational arithmetic (fractions.Fraction) rounded to 12 decimals.
    private static readonly decimal[] ExpectedPeriod5 =
    [
        -50m,
        -10.526315789474m,
        -37.777777777778m,
        0m,
        -100m,
        -70m,
        -50m,
        -42.857142857143m,
        -39.516129032258m,
        -20m,
        -30.769230769231m,
        -40m,
        -33.333333333333m,
        -50m,
        -50m,
        -22m,
        -92.537313432836m,
        -62.162162162162m,
        -15.337423312883m,
        -38.036809815951m,
    ];

    // Computed independently in Python with exact rational arithmetic (fractions.Fraction) rounded to 12 decimals.
    private static readonly decimal[] ExpectedPeriod14 =
    [
        -50m,
        -10.526315789474m,
        -37.777777777778m,
        0m,
        -100m,
        -70m,
        -50m,
        -42.857142857143m,
        -46.428571428571m,
        -42.857142857143m,
        -42.857142857143m,
        -42.857142857143m,
        -42.857142857143m,
        -42.857142857143m,
        -31.428571428571m,
        -14.473684210526m,
        -65.263157894737m,
        -48.421052631579m,
        -12.19512195122m,
        -36.470588235294m,
    ];

    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // period = 3
        // bar  H   L   C   HH  LL  %R
        // 1    10  8   9   10  8   (10-9)/2 * -100 = -50
        // 2    12  9   11  12  8   (12-11)/4 * -100 = -25
        // 3    11  7   8   12  7   (12-8)/5 * -100 = -80
        // 4    13  10  13  13  7   (13-13)/6 * -100 = 0
        // 5    12  10  10  13  7   (13-10)/6 * -100 = -50
        WilliamsPercentR willr = new(3);

        willr.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        Assert.False(willr.IsInitialized);
        Check.Close(-50m, willr.Value);

        willr.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        Assert.False(willr.IsInitialized);
        Check.Close(-25m, willr.Value);

        willr.Update(Make.Bar(high: 11m, low: 7m, close: 8m));
        Assert.True(willr.IsInitialized);
        Check.Close(-80m, willr.Value);

        willr.Update(Make.Bar(high: 13m, low: 10m, close: 13m));
        Assert.Equal(0m, willr.Value);

        willr.Update(Make.Bar(high: 12m, low: 10m, close: 10m));
        Check.Close(-50m, willr.Value);
    }

    [Fact]
    public void Period_5_matches_independent_exact_rational_reference()
    {
        WilliamsPercentR willr = new(5);

        for (int i = 0; i < IndependentSeries.Length; i++)
        {
            (decimal h, decimal l, decimal c) = IndependentSeries[i];
            willr.Update(Make.Bar(high: h, low: l, close: c));
            Assert.Equal(i + 1 >= 5, willr.IsInitialized);
            Check.Close(ExpectedPeriod5[i], willr.Value, tolerance: 1e-11m, because: $"period 5, bar {i}");
        }
    }

    [Fact]
    public void Period_14_matches_independent_exact_rational_reference()
    {
        WilliamsPercentR willr = new(14);

        for (int i = 0; i < IndependentSeries.Length; i++)
        {
            (decimal h, decimal l, decimal c) = IndependentSeries[i];
            willr.Update(Make.Bar(high: h, low: l, close: c));
            Assert.Equal(i + 1 >= 14, willr.IsInitialized);
            Check.Close(ExpectedPeriod14[i], willr.Value, tolerance: 1e-11m, because: $"period 14, bar {i}");
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(14)]
    [InlineData(21)]
    public void Across_the_standard_bar_series_it_satisfies_the_exact_identity_with_fast_stochastics(int period)
    {
        // Algebraic identity: %R(n) == %K(n, 1) - 100 on every bar, including flat windows (-50 == 50 - 100).
        WilliamsPercentR willr = new(period);
        Stochastics stoch = new(period, 1);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            var bar = Make.Bar(Series.Bars[i]);
            willr.Update(bar);
            stoch.Update(bar);

            Assert.Equal(stoch.IsInitialized, willr.IsInitialized);
            Check.Close(stoch.ValueK - 100m, willr.Value, tolerance: 1e-24m, because: $"period {period}, index {i}");
            Assert.InRange(willr.Value, -100m, 0m);
        }
    }

    [Fact]
    public void A_close_on_the_high_gives_0_and_a_close_on_the_low_gives_minus_100()
    {
        WilliamsPercentR willr = new(2);
        willr.Update(Make.Bar(high: 10m, low: 5m, close: 7m));

        willr.Update(Make.Bar(high: 12m, low: 6m, close: 12m));
        Assert.Equal(0m, willr.Value);
        Assert.Equal("0", willr.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));

        willr.Update(Make.Bar(high: 11m, low: 4m, close: 4m));
        Assert.Equal(-100m, willr.Value);
    }

    [Fact]
    public void A_zero_range_gives_the_midpoint_instead_of_dividing_by_zero()
    {
        WilliamsPercentR willr = new(3);
        for (int i = 0; i < 5; i++)
        {
            willr.Update(Make.Bar(high: 100m, low: 100m, close: 100m));
        }

        Assert.True(willr.IsInitialized);
        Assert.Equal(-50m, willr.Value);
    }

    [Fact]
    public void Period_of_one_initializes_on_the_first_bar()
    {
        WilliamsPercentR willr = new(1);
        willr.Update(Make.Bar(high: 110m, low: 90m, close: 105m));

        Assert.True(willr.HasInputs);
        Assert.True(willr.IsInitialized);
        Check.Close(-25m, willr.Value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-14)]
    public void Non_positive_periods_are_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new WilliamsPercentR(period));
    }

    [Fact]
    public void Reset_restores_initial_state_and_replays_identically()
    {
        WilliamsPercentR willr = new(5);
        foreach ((decimal h, decimal l, decimal c) in IndependentSeries)
        {
            willr.Update(Make.Bar(high: h, low: l, close: c));
        }

        decimal finalBeforeReset = willr.Value;
        willr.Reset();

        Assert.False(willr.HasInputs);
        Assert.False(willr.IsInitialized);
        Assert.Equal(0m, willr.Value);

        foreach ((decimal h, decimal l, decimal c) in IndependentSeries)
        {
            willr.Update(Make.Bar(high: h, low: l, close: c));
        }

        Assert.True(willr.IsInitialized);
        Assert.Equal(finalBeforeReset, willr.Value);
    }

    [Fact]
    public void UpdateRaw_treats_a_scalar_series_as_single_price_bars()
    {
        WilliamsPercentR willr = new(3);
        willr.UpdateRaw(10m);
        Assert.Equal(-50m, willr.Value);

        willr.UpdateRaw(14m);
        Assert.Equal(0m, willr.Value);

        willr.UpdateRaw(11m);
        Assert.True(willr.IsInitialized);
        Check.Close(-75m, willr.Value);
    }
}
