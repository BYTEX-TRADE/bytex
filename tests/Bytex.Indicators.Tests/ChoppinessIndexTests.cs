using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// CHOP(N) = 100 * log10(sum of the last N true ranges / (highest high - lowest low of those bars)) / log10(N).
// The long decimals below come from Python's decimal module at 50 digits, not from this code.
public class ChoppinessIndexTests
{
    [Fact]
    public void A_market_that_goes_one_way_reads_0()
    {
        // TR 1 + 1 = 2 over a range of 3 - 1 = 2, and log(1) = 0.
        Assert.Equal(0m, Run(2, (2m, 1m, 2m), (3m, 2m, 3m)).Value);
    }

    [Fact]
    public void Bars_that_repeat_the_same_range_read_100()
    {
        // TR 2 + 2 = 4 over a range of 2, and log(2) / log(2) = 1.
        Assert.Equal(100m, Run(2, (2m, 0m, 1m), (2m, 0m, 1m)).Value);
    }

    [Fact]
    public void Values_match_a_hand_computed_table_including_gaps()
    {
        // N = 3
        // H   L   C     TR                                 sum of 3   range          CHOP
        // 10  8   9     2
        // 11  9   10    max(2, |11-9|, |9-9|)      = 2
        // 15  13  14    max(2, |15-10|, |13-10|)   = 5     9          15 - 8  = 7    100 log(9/7) / log(3)
        // 14  12  13    max(2, |14-14|, |12-14|)   = 2     9          15 - 9  = 6    100 log(9/6) / log(3)
        // 9   8   8.5   max(1, |9-13|, |8-13|)     = 5     12         15 - 8  = 7    100 log(12/7) / log(3)
        ChoppinessIndex chop = Run(3, (10m, 8m, 9m), (11m, 9m, 10m), (15m, 13m, 14m));
        Check.Close(22.875625083857773993207169m, chop.Value);

        chop.Update(Make.Bar(14m, 12m, 13m));
        Check.Close(36.907024642854256290047289m, chop.Value);

        chop.Update(Make.Bar(9m, 8m, 8.5m));
        Check.Close(49.061575798149261413112592m, chop.Value);
    }

    [Theory]
    [InlineData(13, "43.180557481224829401703217")]
    [InlineData(20, "38.949391221431573045055854")]
    [InlineData(27, "26.278964344392569422506846")]
    [InlineData(39, "49.988341275308984340429894")]
    public void Values_match_the_independent_reference_on_the_bar_series(int index, string expected)
    {
        ChoppinessIndex chop = new(14);
        foreach (Ohlcv bar in Series.Bars.Take(index + 1))
        {
            chop.Update(Make.Bar(bar));
        }

        Check.Close(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), chop.Value);
    }

    [Fact]
    public void A_gap_just_before_the_window_lifts_it_above_100_until_that_bar_leaves()
    {
        // The second bar opens ten points above the first close: TR 11, then 1, over a range of 1. log(12) / log(2).
        ChoppinessIndex chop = Run(2, (10m, 9m, 10m), (21m, 20m, 20m), (21m, 20m, 20m));
        Check.Close(358.496250072115618145373894m, chop.Value);

        // The gap has left the window: TR 1 + 1 over a range of 1.
        chop.Update(Make.Bar(21m, 20m, 20m));
        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void A_window_without_any_range_reads_100()
    {
        ChoppinessIndex chop = Run(3, (50m, 50m, 50m), (50m, 50m, 50m), (50m, 50m, 50m));

        Assert.True(chop.IsInitialized);
        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void It_reports_nothing_until_the_window_is_full()
    {
        ChoppinessIndex chop = Run(3, (10m, 8m, 9m), (11m, 9m, 10m));

        Assert.True(chop.HasInputs);
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    [InlineData(-14)]
    public void A_period_below_two_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChoppinessIndex(period));
    }

    [Fact]
    public void Reset_forgets_the_previous_close()
    {
        ChoppinessIndex chop = Run(2, (1001m, 999m, 1000m), (1001m, 999m, 1000m));

        chop.Reset();
        chop.Update(Make.Bar(2m, 0m, 1m));
        chop.Update(Make.Bar(2m, 0m, 1m));

        // With the old close still in memory the first true range would be 1000, not 2.
        Assert.Equal(100m, chop.Value);
    }

    private static ChoppinessIndex Run(int period, params (decimal High, decimal Low, decimal Close)[] bars)
    {
        ChoppinessIndex chop = new(period);
        foreach ((decimal high, decimal low, decimal close) in bars)
        {
            chop.Update(Make.Bar(high, low, close));
        }

        return chop;
    }
}
