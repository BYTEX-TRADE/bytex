using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Choppiness index: 100 * log10(sum(trueRange) / (highestHigh - lowestLow)) / log10(period) over the
// last `period` bars. True range uses the previous close; the first input's true range is its high-low
// range. The value is reported only once the window is full, and a zero price range reads 0.
public class ChoppinessIndexTests
{
    [Fact]
    public void A_clean_trend_at_period_two_gives_zero()
    {
        // TR = 1, then max(1, |3-2|, |2-2|) = 1; sum 2 over a range of 3 - 1 = 2, ratio 1, log10(1) = 0.
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 2m, low: 1m, close: 2m));
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        chop.Update(Make.Bar(high: 3m, low: 2m, close: 3m));
        Assert.True(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);
    }

    [Fact]
    public void Churn_inside_the_same_range_at_period_two_gives_one_hundred()
    {
        // TR = 2, then max(2, |2-1|, |0-1|) = 2; sum 4 over a range of 2 - 0 = 2, ratio 2,
        // and 100 * log10(2) / log10(2) = 100.
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));

        Assert.True(chop.IsInitialized);
        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // Period 4, bars oscillating between the same bounds:
        // H   L   C    TR
        // 10  8   9    2          (first input: high - low)
        // 11  9   10   max(2, |11-9|, |9-9|)   = 2
        // 10  8   9    max(2, |10-10|, |8-10|) = 2
        // 11  9   10   max(2, |11-9|, |9-9|)   = 2
        // sum(TR) = 8, highest high 11, lowest low 8, range 3:
        // 100 * log10(8/3) / log10(4) = 70.75187496394219...
        ChoppinessIndex chop = new(4);
        (decimal High, decimal Low, decimal Close)[] bars =
        [
            (10m, 8m, 9m),
            (11m, 9m, 10m),
            (10m, 8m, 9m),
            (11m, 9m, 10m),
        ];

        foreach ((decimal high, decimal low, decimal close) in bars)
        {
            chop.Update(Make.Bar(high, low, close));
        }

        Assert.True(chop.IsInitialized);
        Check.Close(70.75187496394219m, chop.Value, tolerance: 0.000000000001m);
    }

    [Fact]
    public void A_gap_counts_in_the_true_range()
    {
        // Period 2: TR = 1, then max(1, |20-9|, |19-9|) = 11; sum 12 over a range of 20 - 9 = 11:
        // 100 * log10(12/11) / log10(2) = 12.553088208385882...
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 10m, low: 9m, close: 9m));
        chop.Update(Make.Bar(high: 20m, low: 19m, close: 20m));

        Check.Close(12.553088208385882m, chop.Value, tolerance: 0.000000000001m);
    }

    [Fact]
    public void The_window_rolls_old_bars_out()
    {
        // Period 2: after the churn pair above (100), a trending pair replaces both bars and reads 0.
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        Assert.Equal(100m, chop.Value);

        chop.Update(Make.Bar(high: 3m, low: 2m, close: 3m));
        chop.Update(Make.Bar(high: 4m, low: 3m, close: 4m));
        Assert.Equal(0m, chop.Value);
    }

    [Fact]
    public void A_zero_price_range_reads_zero()
    {
        ChoppinessIndex chop = new(3);
        for (int i = 0; i < 3; i++)
        {
            chop.Update(Make.Bar(high: 50m, low: 50m, close: 50m));
        }

        Assert.True(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);
    }

    [Fact]
    public void Raw_values_measure_the_absolute_change_between_inputs()
    {
        // Period 2 on raw values 1, 1: TR = 0 then 0 over a zero range, so 0.
        // A third raw value of 3 rolls the window to (1, 3): TR = 0, max(0, |3-1|) = 2,
        // sum 2 over a range of 3 - 1 = 2, ratio 1, so 0 again but through the formula.
        ChoppinessIndex chop = new(2);
        chop.UpdateRaw(1m);
        chop.UpdateRaw(1m);
        Assert.Equal(0m, chop.Value);

        chop.UpdateRaw(3m);
        Assert.True(chop.IsInitialized);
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
    public void Reset_forgets_the_previous_close_and_window()
    {
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        Assert.Equal(100m, chop.Value);

        chop.Reset();

        Assert.False(chop.HasInputs);
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        chop.Update(Make.Bar(high: 2m, low: 1m, close: 2m));
        chop.Update(Make.Bar(high: 3m, low: 2m, close: 3m));
        Assert.Equal(0m, chop.Value);
    }
}
