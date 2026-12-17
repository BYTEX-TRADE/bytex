using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Choppiness Index: 100 * log10(sum(true range) / (highest high - lowest low)) / log10(period)
// over the last `period` bars. True range uses the previous close; the first bar's is its high - low.
// The first value is reported once `period` bars have arrived, and a window with no price range reads 100.
public class ChoppinessIndexTests
{
    [Fact]
    public void The_two_starter_vectors_give_zero_and_hundred()
    {
        ChoppinessIndex chop = new(2);

        chop.Update(Make.Bar(high: 2m, low: 1m, close: 2m));
        Assert.False(chop.IsInitialized);

        chop.Update(Make.Bar(high: 3m, low: 2m, close: 3m));
        Assert.True(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        chop.Reset();

        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        Assert.False(chop.IsInitialized);

        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void Values_match_a_hand_computed_table_including_a_gap()
    {
        // N = 4: every range is 2, the window's range is 12 - 8 = 4, ratio 8 / 4 = 2,
        // log10(2) / log10(4) = 1/2.
        // H   L   C     TR
        // 10  8   9     2
        // 11  9   10    2
        // 12  10  11    2
        // 11  9   10    max(2, |11-11|, |9-11|) = 2 -> 50
        ChoppinessIndex chop = new(4);
        (decimal High, decimal Low, decimal Close)[] rows =
        [
            (10m, 8m, 9m),
            (11m, 9m, 10m),
            (12m, 10m, 11m),
            (11m, 9m, 10m),
        ];

        foreach ((decimal high, decimal low, decimal close) in rows)
        {
            chop.Update(Make.Bar(high, low, close));
        }

        Check.Close(50m, chop.Value);

        // N = 3, with a gap against the previous close:
        // 10  8   9     2
        // 15  14  14.5  max(1, |15-9|, |14-9|)  = 6
        // 16  15  15.5  max(1, |16-14.5|, |15-14.5|) = 1.5
        // sum = 9.5, range = 16 - 8 = 8, ratio = 1.1875 -> 100 * log10(1.1875) / log10(3)
        chop = new(3);
        chop.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        chop.Update(Make.Bar(high: 15m, low: 14m, close: 14.5m));
        chop.Update(Make.Bar(high: 16m, low: 15m, close: 15.5m));

        Check.Close(15.64248449605456m, chop.Value, 0.000000000001m);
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
            if (want[i] is { } expected)
            {
                Check.Close(expected, chop.Value, 0.000000000001m, because: $"index {i}");
            }
        }
    }

    [Fact]
    public void It_becomes_initialized_on_exactly_the_Nth_bar()
    {
        ChoppinessIndex chop = new(4);
        Assert.False(chop.HasInputs);
        Assert.False(chop.IsInitialized);

        for (int i = 1; i <= 3; i++)
        {
            chop.Update(Make.Bar(high: 11m, low: 9m, close: 10m));
            Assert.True(chop.HasInputs);
            Assert.False(chop.IsInitialized, $"after {i} bars");
        }

        chop.Update(Make.Bar(high: 11m, low: 9m, close: 10m));
        Assert.True(chop.IsInitialized);
    }

    [Fact]
    public void A_window_with_no_price_range_reads_100()
    {
        ChoppinessIndex chop = new(3);
        for (int i = 0; i < 6; i++)
        {
            chop.Update(Make.Bar(high: 50m, low: 50m, close: 50m));
        }

        Assert.True(chop.IsInitialized);
        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void Raw_values_are_bars_without_a_range()
    {
        ChoppinessIndex chop = new(3);

        // Raw bars have H = L = C, so the true range is the move from the previous close.
        // 1, 2, 3, 4: the window (2, 3, 4) has TRs 1, 1, 1 and range 4 - 2 = 2 -> ratio 1.5.
        for (int i = 1; i <= 4; i++)
        {
            chop.UpdateRaw(i);
        }

        Check.Close(36.90702464285425m, chop.Value, 0.000000000001m);
    }

    [Fact]
    public void An_extreme_falls_out_of_the_window()
    {
        ChoppinessIndex chop = new(3);
        chop.Update(Make.Bar(high: 100m, low: 99m, close: 100m));
        chop.Update(Make.Bar(high: 101m, low: 100m, close: 101m));
        chop.Update(Make.Bar(high: 102m, low: 101m, close: 102m));

        // Each bar moves 1 in a straight line: sum TR = 3, range = 3, ratio 1 -> 0.
        Check.Close(0m, chop.Value);

        // The spike leaves the window; the remaining bars still move one step at a time, ratio 1 -> 0.
        chop.Update(Make.Bar(high: 103m, low: 102m, close: 103m));
        Check.Close(0m, chop.Value);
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
    public void Reset_forgets_the_previous_close_and_the_window()
    {
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 1001m, low: 999m, close: 1000m));
        chop.Update(Make.Bar(high: 1001m, low: 999m, close: 1000m));
        Assert.True(chop.IsInitialized);

        chop.Reset();

        Assert.False(chop.HasInputs);
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        // With the old close (1000) still in memory the next true range would be ~998, not 1.
        chop.Update(Make.Bar(high: 2m, low: 1m, close: 2m));
        Assert.False(chop.IsInitialized);
        chop.Update(Make.Bar(high: 3m, low: 2m, close: 3m));
        Assert.Equal(0m, chop.Value);
    }
}
