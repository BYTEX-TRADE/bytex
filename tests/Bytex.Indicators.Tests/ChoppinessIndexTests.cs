using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Dreiss's choppiness index: 100 * log10(sum(TR) / (HH - LL)) / log10(N) over the last N bars, where TR is the true
// range and the first bar's is H - L. The ratio is the path price took over the ground it covered.
// The base cancels out, so with N = 2 the value is 100 * log2(ratio), and with N = 4 each doubling of the ratio adds 50.
public class ChoppinessIndexTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // N = 4
        // bar   H   L   C    TR                               sum   HH - LL       ratio   value
        // 1-3   a climb, each low on the close before it       1 each
        // 4     14  13  14   1                                 4     14 - 10 = 4   1       0      a straight run
        // 5     14  11  12   3                                 6     14 - 11 = 3   2       50     a pullback
        // 6     13  12  13   max(1, |13-12|, |12-12|) = 1       6     14 - 11 = 3   2       50
        // 7     13  12  12   max(1, |13-13|, |12-13|) = 1       6     14 - 11 = 3   2       50
        // 8     13  12  13   1                                 6     14 - 11 = 3   2       50
        // 9     13  12  12   1                                 4     13 - 12 = 1   4       100    sideways
        ChoppinessIndex chop = new(4);
        (decimal High, decimal Low, decimal Close, decimal Expected)[] rows =
        [
            (11m, 10m, 11m, 0m),
            (12m, 11m, 12m, 0m),
            (13m, 12m, 13m, 0m),
            (14m, 13m, 14m, 0m),
            (14m, 11m, 12m, 50m),
            (13m, 12m, 13m, 50m),
            (13m, 12m, 12m, 50m),
            (13m, 12m, 13m, 50m),
            (13m, 12m, 12m, 100m),
        ];

        foreach ((decimal high, decimal low, decimal close, decimal expected) in rows)
        {
            chop.Update(Make.Bar(high, low, close));
            Check.Close(expected, chop.Value);
        }
    }

    [Fact]
    public void A_gap_is_part_of_the_path_and_can_take_the_value_above_100()
    {
        // N = 2. A jump is still in the sum one bar later, when the bar it jumped from has left the range.
        // bar   H   L   C    TR                               sum   HH - LL       ratio   value
        // 1     12  11  11   1
        // 2     12  11  12   1                                 2     12 - 11 = 1   2       100
        // 3     15  14  14   max(1, |15-12|, |14-12|) = 3       4     15 - 11 = 4   1       0      gap up
        // 4     15  14  15   1                                 4     15 - 14 = 1   4       200
        // 5     15  14  14   1                                 2     15 - 14 = 1   2       100
        // 6     12  11  12   max(1, |12-14|, |11-14|) = 3       4     15 - 11 = 4   1       0      gap down
        // 7     12  11  11   1                                 4     12 - 11 = 1   4       200
        ChoppinessIndex chop = new(2);
        (decimal High, decimal Low, decimal Close, decimal Expected)[] rows =
        [
            (12m, 11m, 11m, 0m),
            (12m, 11m, 12m, 100m),
            (15m, 14m, 14m, 0m),
            (15m, 14m, 15m, 200m),
            (15m, 14m, 14m, 100m),
            (12m, 11m, 12m, 0m),
            (12m, 11m, 11m, 200m),
        ];

        foreach ((decimal high, decimal low, decimal close, decimal expected) in rows)
        {
            chop.Update(Make.Bar(high, low, close));
            Check.Close(expected, chop.Value);
        }
    }

    [Theory]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(14)]
    public void Values_match_the_naive_reference_on_the_bar_series(int period)
    {
        decimal?[] want = Reference.Choppiness(Series.Bars, period);
        ChoppinessIndex chop = new(period);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            chop.Update(Make.Bar(Series.Bars[i]));
            Assert.Equal(want[i].HasValue, chop.IsInitialized);
            Check.Close(want[i] ?? 0m, chop.Value, because: $"index {i}");
        }
    }

    [Fact]
    public void The_logarithm_is_correct_well_beyond_double_precision()
    {
        // The ratio is 3 with N = 2: 100 * log2(3), log2(3) = 1.5849625007211561814537389439... (OEIS A020857)
        ChoppinessIndex two = new(2);
        two.Update(Make.Bar(high: 10m, low: 10m, close: 10m));
        two.Update(Make.Bar(high: 12m, low: 12m, close: 12m)); // TR 2
        two.Update(Make.Bar(high: 11m, low: 11m, close: 11m)); // TR 1, range 12 - 11
        Check.Close(158.49625007211561814537389439m, two.Value, 0.000000000000000000000001m);

        // The ratio is 2 with N = 3: 100 * log3(2), log3(2) = 0.6309297535714574370995271143... (OEIS A102525)
        ChoppinessIndex three = new(3);
        three.Update(Make.Bar(high: 12m, low: 10m, close: 10m)); // TR 2
        three.Update(Make.Bar(high: 11m, low: 10m, close: 11m)); // TR 1
        three.Update(Make.Bar(high: 12m, low: 11m, close: 12m)); // TR 1, range 12 - 10
        Check.Close(63.09297535714574370995271143m, three.Value, 0.000000000000000000000001m);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(14)]
    [InlineData(100)]
    public void The_two_ends_of_the_scale_are_exact_for_any_period(int period)
    {
        ChoppinessIndex chop = new(period);

        for (int i = 0; i < period; i++)
        {
            chop.Update(Make.Bar(high: 0.3m * (i + 1), low: 0.3m * i, close: 0.3m * (i + 1)));
        }

        Assert.Equal(0m, chop.Value); // a straight run covers exactly the ground it travels

        for (int i = 0; i <= period; i++)
        {
            chop.Update(Make.Bar(high: 50.7m, low: 50m, close: 50.3m));
        }

        Assert.Equal(100m, chop.Value); // the same ground N times over
    }

    [Fact]
    public void It_becomes_initialized_on_exactly_the_Nth_bar_and_reads_zero_until_then()
    {
        ChoppinessIndex chop = new(4);
        Assert.False(chop.HasInputs);

        for (int i = 1; i <= 3; i++)
        {
            chop.Update(Make.Bar(high: 11m, low: 9m, close: 10m));
            Assert.True(chop.HasInputs);
            Assert.False(chop.IsInitialized, $"after {i} bars");
            Assert.Equal(0m, chop.Value);
        }

        chop.Update(Make.Bar(high: 11m, low: 9m, close: 10m));
        Assert.True(chop.IsInitialized);
        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void A_market_that_has_never_moved_reads_100()
    {
        ChoppinessIndex chop = new(3);
        for (int i = 0; i < 6; i++)
        {
            chop.Update(Make.Bar(high: 50m, low: 50m, close: 50m));
        }

        Assert.True(chop.IsInitialized);
        Assert.Equal(100m, chop.Value);

        chop.Update(Make.Bar(high: 52m, low: 50m, close: 52m)); // TR 0 + 0 + 2 over a range of 2
        Assert.Equal(0m, chop.Value);
    }

    [Fact]
    public void A_market_that_has_stopped_moving_reads_100()
    {
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 13m, low: 13m, close: 13m));
        chop.Update(Make.Bar(high: 10m, low: 10m, close: 10m)); // TR 3 over a range of 3
        Assert.Equal(0m, chop.Value);

        chop.Update(Make.Bar(high: 10m, low: 10m, close: 10m)); // the fall is still in the sum, over a range of zero
        Assert.True(chop.IsInitialized);
        Assert.Equal(100m, chop.Value);

        chop.Update(Make.Bar(high: 10m, low: 10m, close: 10m)); // zero over zero
        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void A_close_outside_its_own_bar_does_not_leave_it_without_a_value()
    {
        // No market prints such a bar, but nothing stops a file or a caller from supplying one. It makes the path shorter
        // than the range, which the formula answers with a negative value: here 1 over 4, two halvings.
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 10m, low: 10m, close: 14m)); // TR 0
        chop.Update(Make.Bar(high: 14m, low: 13m, close: 13m)); // TR 1, range 14 - 10
        Assert.Equal(-200m, chop.Value);

        // Two true ranges of zero over a range of 1 leave a ratio of zero, which has no logarithm.
        chop.Reset();
        chop.Update(Make.Bar(high: 10m, low: 10m, close: 11m));
        chop.Update(Make.Bar(high: 11m, low: 11m, close: 11m));
        Assert.True(chop.IsInitialized);
        Assert.Equal(100m, chop.Value);
    }

    [Theory]
    [InlineData("0.000000000001")]
    [InlineData("1")]
    [InlineData("1000000000000")]
    public void The_same_shape_reads_the_same_at_any_price(string factor)
    {
        decimal scale = Series.Parse(factor)[0];
        ChoppinessIndex plain = new(5);
        ChoppinessIndex scaled = new(5);

        foreach (Ohlcv bar in Series.Bars)
        {
            plain.Update(bar.High, bar.Low, bar.Close);
            scaled.Update(bar.High * scale, bar.Low * scale, bar.Close * scale);
            Assert.Equal(plain.Value, scaled.Value);
        }

        Assert.True(scaled.IsInitialized);
        Assert.NotEqual(0m, scaled.Value);
    }

    [Fact]
    public void Raw_values_are_treated_as_bars_with_high_low_and_close_equal()
    {
        ChoppinessIndex chop = new(2);
        chop.UpdateRaw(100m); // TR 0
        chop.UpdateRaw(101m); // TR 1 over a range of 1
        Assert.Equal(0m, chop.Value);

        chop.UpdateRaw(104m); // TR 1 + 3 over a range of 3
        chop.UpdateRaw(103m); // TR 3 + 1 over a range of 1
        Assert.Equal(200m, chop.Value);
    }

    [Fact]
    public void A_spike_leaves_nothing_behind_once_it_is_out_of_the_window()
    {
        ChoppinessIndex chop = new(3);
        chop.UpdateRaw(10_000_000_000_000_000_000_000_000_000m);
        for (int i = 0; i < 4; i++)
        {
            chop.Update(high: 0.3m, low: 0.1m, close: 0.2m);
        }

        Assert.Equal(100m, chop.Value); // three times 0.2 over 0.2, as if the spike had never been there
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    [InlineData(-14)]
    public void A_period_below_two_is_rejected(int period)
    {
        // log10(1) is zero, so over a single bar there is nothing to divide by.
        ArgumentOutOfRangeException error = Assert.Throws<ArgumentOutOfRangeException>(() => new ChoppinessIndex(period));

        Assert.Equal("period", error.ParamName);
    }

    [Fact]
    public void Reset_forgets_the_previous_close_and_the_old_extremes()
    {
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 1001m, low: 999m, close: 1000m));
        chop.Update(Make.Bar(high: 1001m, low: 999m, close: 1000m));

        chop.Reset();

        Assert.False(chop.HasInputs);
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        // With the old close (1000) still in memory the first of these would have a true range of 991, not 2.
        chop.Update(Make.Bar(high: 11m, low: 9m, close: 10m));
        Assert.False(chop.IsInitialized);
        chop.Update(Make.Bar(high: 11m, low: 9m, close: 10m));
        Assert.Equal(100m, chop.Value);
    }
}
