using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Williams %R = -100 * (HH - close) / (HH - LL) over the window, i.e. stochastic %K - 100.
// A zero range reads as the -50 midpoint. Expected values below are of three independent kinds:
// a hand-computed table, exact rational literals (fractions worked out outside this codebase;
// e.g. the first period-5 value over Series.Bars is exactly -1720/63), and a from-scratch
// reference recomputed per index -- none of them is the engine's own arithmetic.
public class WilliamsPercentRTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // period = 3
        // bar   H   L   C    HH  LL   %R = -100*(HH-C)/(HH-LL)
        // 3     13  10  13   13  7    -100*0/6   = 0    (close on the high)
        // 4     12  9   7    13  7    -100*6/6   = -100 (close on the low)
        // 5     12  10  10   13  9    -100*3/4   = -75
        WilliamsPercentR willr = new(3);
        willr.Update(Make.Bar(high: 12m, low: 10m, close: 11m));
        willr.Update(Make.Bar(high: 11m, low: 7m, close: 8m));

        willr.Update(Make.Bar(high: 13m, low: 10m, close: 13m));
        Check.Close(0m, willr.Value);

        willr.Update(Make.Bar(high: 12m, low: 9m, close: 7m));
        Check.Close(-100m, willr.Value);

        willr.Update(Make.Bar(high: 12m, low: 10m, close: 10m));
        Check.Close(-75m, willr.Value);
    }

    [Fact]
    public void Values_match_exact_rational_literals_computed_independently()
    {
        // Exact fractions over Series.Bars at period 5, from index 4:
        // -1720/63, -225/86, -2000/169, -1775/88, -500/179, -164/17, -125/13, -1375/84,
        // -8000/287, -9000/119, -5300/63, -36100/441 (each shown to 20 decimal places).
        decimal[] expected =
        [
            -27.30158730158730158730m, -2.61627906976744186047m, -11.83431952662721893491m,
            -20.17045454545454545455m, -2.79329608938547486034m, -9.64705882352941176471m,
            -9.61538461538461538462m, -16.36904761904761904762m, -27.87456445993031358885m,
            -75.63025210084033613445m, -84.12698412698412698413m, -81.85941043083900226757m,
        ];

        WilliamsPercentR willr = new(5);
        int at = 0;
        for (int i = 0; i < Series.Bars.Length; i++)
        {
            willr.Update(Make.Bar(Series.Bars[i]));
            if (i >= 4 && at < expected.Length)
            {
                Check.Close(expected[at], willr.Value, because: $"index {i}");
                at++;
            }
        }

        Assert.Equal(expected.Length, at);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(14)]
    public void From_the_first_textbook_value_on_it_matches_the_naive_reference(int period)
    {
        decimal?[] expected = Reference.WilliamsPercentR(Series.Bars, period);
        WilliamsPercentR willr = new(period);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            willr.Update(Make.Bar(Series.Bars[i]));
            if (expected[i] is { } value)
            {
                Check.Close(value, willr.Value, because: $"index {i}");
            }
        }
    }

    [Fact]
    public void It_equals_stochastic_percent_K_minus_100_on_every_bar()
    {
        // The identity the two oscillators share, checked against the engine's own (separately
        // written) Stochastics rather than against a re-statement of this formula.
        WilliamsPercentR willr = new(14);
        Stochastics stoch = new(14, 1);

        foreach (Ohlcv bar in Series.Bars)
        {
            willr.Update(Make.Bar(bar));
            stoch.Update(Make.Bar(bar));
            Check.Close(stoch.ValueK - 100m, willr.Value);
        }
    }

    [Fact]
    public void Every_value_reported_as_initialized_is_the_textbook_value_and_inside_the_range()
    {
        decimal?[] expected = Reference.WilliamsPercentR(Series.Bars, 5);
        WilliamsPercentR willr = new(5);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            willr.Update(Make.Bar(Series.Bars[i]));
            if (willr.IsInitialized)
            {
                Assert.True(expected[i].HasValue, $"initialized at index {i}, before the textbook value exists");
                Check.Close(expected[i]!.Value, willr.Value, because: $"index {i}");
                Assert.InRange(willr.Value, -100m, 0m);
            }
        }
    }

    [Fact]
    public void It_is_not_initialized_before_the_period_and_is_initialized_on_the_period_th_bar()
    {
        WilliamsPercentR willr = new(4);
        for (int i = 1; i <= 3; i++)
        {
            willr.Update(Make.Bar(high: 10m + i, low: 9m, close: 10m));
            Assert.True(willr.HasInputs);
            Assert.False(willr.IsInitialized, $"after {i} bars");
        }

        willr.Update(Make.Bar(high: 14m, low: 9m, close: 10m));
        Assert.True(willr.IsInitialized);
    }

    [Fact]
    public void A_close_on_the_high_gives_0_and_a_close_on_the_low_gives_minus_100()
    {
        WilliamsPercentR willr = new(2);
        willr.Update(Make.Bar(high: 10m, low: 5m, close: 7m));

        willr.Update(Make.Bar(high: 12m, low: 6m, close: 12m));
        Assert.Equal(0m, willr.Value);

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

        Assert.Equal(-50m, willr.Value);
        Assert.True(willr.IsInitialized);
    }

    [Fact]
    public void An_extreme_leaves_the_window_and_stops_moving_the_value()
    {
        WilliamsPercentR willr = new(2);
        willr.Update(Make.Bar(high: 100m, low: 90m, close: 95m));
        willr.Update(Make.Bar(high: 11m, low: 10m, close: 11m));
        Check.Close(-100m * 89m / 90m, willr.Value); // HH 100, LL 10, close 11

        willr.Update(Make.Bar(high: 12m, low: 11m, close: 12m));
        Assert.Equal(0m, willr.Value); // HH 12, LL 10, close 12: the 100 high is gone
    }

    [Fact]
    public void Period_one_reads_each_bar_against_its_own_range()
    {
        WilliamsPercentR willr = new(1);
        willr.Update(Make.Bar(high: 12m, low: 10m, close: 11m));

        Assert.True(willr.IsInitialized);
        Assert.Equal(-50m, willr.Value); // -100 * (12 - 11) / (12 - 10)
    }

    [Fact]
    public void Raw_values_are_treated_as_bars_with_high_low_and_close_equal()
    {
        WilliamsPercentR willr = new(3);
        foreach (decimal v in new[] { 10m, 20m, 15m })
        {
            willr.UpdateRaw(v);
        }

        Assert.Equal(-50m, willr.Value); // -100 * (20 - 15) / (20 - 10)
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_period_below_one_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new WilliamsPercentR(period));
    }

    [Fact]
    public void Reset_forgets_old_extremes()
    {
        WilliamsPercentR willr = new(3);
        willr.Update(Make.Bar(high: 1000m, low: 1m, close: 500m));
        willr.Update(Make.Bar(high: 1000m, low: 1m, close: 500m));

        willr.Reset();

        Assert.False(willr.HasInputs);
        Assert.False(willr.IsInitialized);
        Assert.Equal(0m, willr.Value);

        willr.Update(Make.Bar(high: 20m, low: 10m, close: 20m));
        Assert.Equal(0m, willr.Value); // would be about -98 if the old 1..1000 range had survived
        Assert.False(willr.IsInitialized);

        willr.Update(Make.Bar(high: 20m, low: 10m, close: 20m));
        willr.Update(Make.Bar(high: 20m, low: 10m, close: 20m));
        Assert.Equal(0m, willr.Value);
        Assert.True(willr.IsInitialized);
    }
}
