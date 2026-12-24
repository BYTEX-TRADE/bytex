using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Choppiness index: 100 * log10(sum(TR) / (highest high - lowest low)) / log10(N) over the last N bars, with the true
// range measured from the previous close (the first bar's is H - L).
// The decimal literals were worked out outside this repository, with Python's decimal module at 60 digits.
public class ChoppinessIndexTests
{
    [Fact]
    public void One_way_travel_reads_zero()
    {
        // TR 1 + 1 = 2 over a range of 3 - 1 = 2, and log(1) is 0.
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 2m, low: 1m, close: 2m));
        chop.Update(Make.Bar(high: 3m, low: 2m, close: 3m));

        Assert.True(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(14)]
    [InlineData(200)]
    public void The_same_bar_over_and_over_reads_exactly_one_hundred(int period)
    {
        // N times the range over the range is N, so the two logarithms are the same number.
        ChoppinessIndex chop = new(period);
        for (int i = 0; i < period; i++)
        {
            chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        }

        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void Values_match_a_hand_computed_table_including_gaps()
    {
        // N = 3
        // H   L   C     TR              sum   range
        // 10  8   9     2
        // 11  9   10    2
        // 15  13  14    5   gap up      9     15 - 8  = 7    log(9/7)  / log(3)
        // 14  12  13    2               9     15 - 9  = 6    log(3/2)  / log(3)
        // 9   8   8.5   5   gap down    12    15 - 8  = 7    log(12/7) / log(3)
        ChoppinessIndex chop = new(3);
        (decimal High, decimal Low, decimal Close, decimal Expected)[] rows =
        [
            (10m, 8m, 9m, 0m),
            (11m, 9m, 10m, 0m),
            (15m, 13m, 14m, 22.875625083857773993207169m),
            (14m, 12m, 13m, 36.907024642854256290047289m),
            (9m, 8m, 8.5m, 49.061575798149261413112592m),
        ];

        foreach ((decimal high, decimal low, decimal close, decimal expected) in rows)
        {
            chop.Update(Make.Bar(high, low, close));
            Check.Close(expected, chop.Value);
        }
    }

    [Theory]
    [InlineData(5, 5, "47.721535748556648842987621")]
    [InlineData(5, 24, "18.213757091846927497938302")]
    [InlineData(14, 14, "43.180557481224829401703217")]
    [InlineData(14, 27, "23.796924065028395545304340")]
    [InlineData(14, 40, "49.988341275308984340429894")]
    public void Values_match_the_ones_computed_outside_the_repository(int period, int bars, string expected)
    {
        ChoppinessIndex chop = new(period);
        foreach (Ohlcv row in Series.Bars.Take(bars))
        {
            chop.Update(Make.Bar(row));
        }

        Check.Close(Series.Parse(expected)[0], chop.Value);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(14)]
    [InlineData(40)]
    public void Values_match_the_naive_reference_on_every_bar(int period)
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
    public void Nothing_is_reported_before_the_window_is_full()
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
    public void A_gap_into_the_window_can_take_it_above_one_hundred()
    {
        // The close of 5 is outside the window. Its gap to the first bar counts, 10 - 5 = 5, but the range is only 1:
        // log(6 / 1) / log(2).
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 5m, low: 5m, close: 5m));
        chop.Update(Make.Bar(high: 10m, low: 9m, close: 9.5m));
        chop.Update(Make.Bar(high: 10m, low: 9m, close: 9.5m));
        Check.Close(258.496250072115618145373894m, chop.Value);

        // One bar later the gap has left the window.
        chop.Update(Make.Bar(high: 10m, low: 9m, close: 9.5m));
        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void A_gap_into_a_two_bar_window_can_read_exactly_two_hundred()
    {
        // N = 2, after a close of 13
        // H   L   C     TR
        // 11  10  10.5  3   gap down, 13 - 10
        // 11  10  10.5  1             sum 4, range 11 - 10 = 1    log(4) / log(2) = 2
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 13m, low: 13m, close: 13m));
        chop.Update(Make.Bar(high: 11m, low: 10m, close: 10.5m));
        chop.Update(Make.Bar(high: 11m, low: 10m, close: 10.5m));

        Assert.Equal(200m, chop.Value);
    }

    [Fact]
    public void A_window_without_any_range_reads_one_hundred()
    {
        ChoppinessIndex chop = new(3);
        for (int i = 0; i < 3; i++)
        {
            chop.Update(Make.Bar(high: 50m, low: 50m, close: 50m));
            Assert.Equal(i == 2 ? 100m : 0m, chop.Value);
        }

        // A jump to a new flat level: once the old level has left, the sum still holds the gap but the range is zero.
        for (int i = 0; i < 3; i++)
        {
            chop.Update(Make.Bar(high: 60m, low: 60m, close: 60m));
        }

        Assert.Equal(100m, chop.Value);
    }

    [Theory]
    [InlineData("0.0001")]
    [InlineData("1000")]
    public void The_size_of_the_prices_does_not_matter(string factor)
    {
        // Fed as raw decimals, because a Price would round the small ones.
        decimal scale = Series.Parse(factor)[0];
        ChoppinessIndex plain = new(14);
        ChoppinessIndex scaled = new(14);
        foreach (Ohlcv row in Series.Bars)
        {
            plain.Update(row.High, row.Low, row.Close);
            scaled.Update(row.High * scale, row.Low * scale, row.Close * scale);
            Check.Close(plain.Value, scaled.Value);
        }
    }

    [Fact]
    public void Raw_values_measure_the_path_between_closes()
    {
        ChoppinessIndex chop = new(2);
        chop.UpdateRaw(100m);
        chop.UpdateRaw(104m); // path 4, range 4
        Assert.Equal(0m, chop.Value);

        chop.UpdateRaw(100m); // path 8, range 4
        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void A_straight_line_of_raw_values_leaves_zero_when_the_window_moves()
    {
        ChoppinessIndex chop = new(2);
        chop.UpdateRaw(1m);
        chop.UpdateRaw(2m); // path 1, range 1
        Assert.Equal(0m, chop.Value);

        chop.UpdateRaw(3m); // path 2, because the step from 1 to 2 still counts, range 3 - 2 = 1
        Assert.Equal(100m, chop.Value);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    [InlineData(-14)]
    public void A_period_below_two_is_rejected(int period)
    {
        ArgumentOutOfRangeException error = Assert.Throws<ArgumentOutOfRangeException>(() => new ChoppinessIndex(period));
        Assert.Equal("period", error.ParamName);
    }

    [Fact]
    public void Reset_forgets_the_previous_close()
    {
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 1001m, low: 999m, close: 1000m));
        chop.Update(Make.Bar(high: 1001m, low: 999m, close: 1000m));

        chop.Reset();

        Assert.False(chop.HasInputs);
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        // With the old close (1000) still in memory the first of these would add a true range of 991.
        chop.Update(Make.Bar(high: 11m, low: 9m, close: 10m));
        chop.Update(Make.Bar(high: 11m, low: 9m, close: 10m));
        Assert.Equal(100m, chop.Value);
    }
}
