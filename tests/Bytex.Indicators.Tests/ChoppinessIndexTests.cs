using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Why: choppiness is the one reading in the library that is a logarithm, so the numbers below are worked out from the
// definition with the textbook logarithms rather than from a run of the code.
//
// CI = 100 * log10(sum of true ranges over the window / (highest high - lowest low over the window)) / log10(period).
public class ChoppinessIndexTests
{
    // Two bars that each travelled their own range without overlapping: bar one 9->10, bar two 10->11.
    // True ranges 1 + 1 = 2, window range 11 - 9 = 2, so the ratio is 1 and log10(1) is 0: the market covered the
    // whole of its range in a straight line, which is a reading of zero.
    [Fact]
    public void A_market_that_travelled_straight_from_one_edge_to_the_other_reads_zero()
    {
        ChoppinessIndex chop = new(2);

        chop.Update(10m, 9m, 10m);
        Assert.False(chop.IsInitialized);

        chop.Update(11m, 10m, 11m);

        Assert.True(chop.IsInitialized);
        Check.Close(0m, chop.Value);
    }

    // Four bars of range 1 that only cover a range of 2 between them: true ranges 1 + 1 + 1 + 1 = 4 against a range
    // of 2, so the ratio is 2. log10(2) / log10(4) is one half, and the index reads 50.
    [Fact]
    public void A_window_that_travelled_twice_its_range_reads_half_way_up_the_scale()
    {
        ChoppinessIndex chop = new(4);

        chop.Update(11m, 10m, 10m);   // TR 1
        chop.Update(11m, 10m, 10m);   // TR 1
        Assert.False(chop.IsInitialized);

        chop.Update(10m, 9m, 9.5m);   // TR 1: the previous close, 10, is the high of this bar
        chop.Update(10.5m, 9.5m, 10m); // TR 1

        Assert.True(chop.IsInitialized);
        Check.Close(50m, chop.Value);
    }

    // A window in which nothing moved: every true range is zero and the range is zero. The ratio is undefined, and
    // the documented convention is the top of the scale - the limit of a market that keeps ending where it started.
    [Fact]
    public void A_window_that_never_moved_reads_the_top_of_the_scale()
    {
        ChoppinessIndex chop = new(3);

        for (int i = 0; i < 3; i++)
        {
            chop.Update(100m, 100m, 100m);
        }

        Assert.True(chop.IsInitialized);
        Assert.Equal(100m, chop.Value);
    }

    // The same bars, but each one moving up by a full range: the travel and the range stay equal, so the index stays
    // at zero however far the market goes, while a window that gives the same distance back reads higher.
    [Fact]
    public void A_directional_window_reads_lower_than_one_that_gives_its_range_back()
    {
        ChoppinessIndex trending = new(4);
        ChoppinessIndex choppy = new(4);

        for (int i = 0; i < 4; i++)
        {
            decimal low = 10m + i;
            trending.Update(low + 1m, low, low + 1m);
        }

        choppy.Update(11m, 10m, 10m);
        choppy.Update(11m, 10m, 10m);
        choppy.Update(10m, 9m, 9.5m);
        choppy.Update(10.5m, 9.5m, 10m);

        Assert.True(trending.IsInitialized);
        Assert.True(choppy.IsInitialized);
        Assert.True(trending.Value < choppy.Value, $"trending {trending.Value} should be below choppy {choppy.Value}");
    }

    // The true range of a bar is not its own range when it gaps: the gap is travel too, and it counts against the
    // window's range exactly as the definition says.
    [Fact]
    public void A_gap_is_travel_and_counts_towards_the_true_range()
    {
        ChoppinessIndex chop = new(2);

        // Bars [10, 11] then [13, 14] with closes at the highs: the second true range is the 3-point gap from 11 to
        // 14, not the 1-point range of the bar, so the ratio is (1 + 3) / (14 - 10) = 1 and the reading is zero.
        chop.Update(11m, 10m, 11m);
        chop.Update(14m, 13m, 14m);

        Check.Close(0m, chop.Value);
    }

    [Fact]
    public void It_waits_for_the_whole_window_before_it_reports()
    {
        ChoppinessIndex chop = new(5);

        for (int i = 0; i < 4; i++)
        {
            chop.Update(11m, 10m, 10.5m);
            Assert.False(chop.IsInitialized);
            Assert.Equal(0m, chop.Value);
        }

        chop.Update(11m, 10m, 10.5m);

        Assert.True(chop.IsInitialized);
        Assert.True(chop.Value is >= 0m and <= 100m);
    }

    [Fact]
    public void The_name_carries_the_period()
    {
        Assert.Equal("CHOP(14)", new ChoppinessIndex().Name);
        Assert.Equal("CHOP(7)", new ChoppinessIndex(7).Name);
    }

    [Fact]
    public void One_bar_is_not_a_window()
    {
        // The constructor refuses it because log10(1) is zero, and the index would be a share of nothing.
        Assert.Equal("period", Assert.Throws<ArgumentOutOfRangeException>(() => new ChoppinessIndex(1)).ParamName);
    }

    [Fact]
    public void It_refuses_inputs_that_carry_no_high_or_low()
    {
        ChoppinessIndex chop = new(2);

        Assert.Throws<NotSupportedException>(() => chop.UpdateRaw(100m));
        Assert.Throws<NotSupportedException>(() => chop.Update(Make.Quote(100m, 101m)));
        Assert.Throws<NotSupportedException>(() => chop.Update(Make.Trade(100m)));
    }

    [Fact]
    public void Every_reading_over_a_real_series_stays_on_the_scale()
    {
        ChoppinessIndex chop = new(4);

        foreach (Ohlcv bar in Series.Bars)
        {
            chop.Update(Make.Bar(bar));
            if (chop.IsInitialized)
            {
                Assert.InRange(chop.Value, 0m, 100m);
            }
        }

        Assert.True(chop.IsInitialized);
    }

    [Fact]
    public void Reset_returns_it_to_the_first_run()
    {
        ChoppinessIndex chop = new(4);
        foreach (Ohlcv bar in Series.Bars)
        {
            chop.Update(Make.Bar(bar));
        }

        decimal first = chop.Value;
        chop.Reset();

        Assert.False(chop.HasInputs);
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        foreach (Ohlcv bar in Series.Bars)
        {
            chop.Update(Make.Bar(bar));
        }

        Assert.Equal(first, chop.Value);
    }
}
