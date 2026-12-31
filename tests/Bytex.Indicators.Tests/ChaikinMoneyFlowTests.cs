using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Chaikin money flow: over the last `period` bars, sum(multiplier * volume) / sum(volume), where the multiplier is
// (2 * close - high - low) / (high - low) - the close's position in the bar's range, on a -1..1 scale. A bar with no
// range has multiplier 0, and a window with no volume at all reads 0.
public class ChaikinMoneyFlowTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // Period 2.
        // bar 1: (12, 8, 11, 3): multiplier (22 - 12 - 8) / 4 =  0.5, signed volume  1.5
        // bar 2: (12, 8,  8, 1): multiplier (16 - 12 - 8) / 4 = -1.0, signed volume -1.0
        // CMF = (1.5 - 1) / (3 + 1) = 0.125.
        ChaikinMoneyFlow cmf = new(2);
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 11m, volume: 3m));
        Assert.False(cmf.IsInitialized);

        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 8m, volume: 1m));
        Check.Close(0.125m, cmf.Value);
        Assert.True(cmf.IsInitialized);
    }

    [Fact]
    public void A_third_bar_evicts_the_first_from_the_window()
    {
        // Period 3, continuing the table above by hand.
        // bar 3: (10, 6, 6, 4): multiplier (12 - 10 - 6) / 4 = -1, signed volume -4.
        //   CMF over bars 1-3 = (1.5 - 1 - 4) / (3 + 1 + 4) = -3.5 / 8 = -0.4375.
        // bar 4: (14, 10, 14, 2): multiplier (28 - 14 - 10) / 4 = 1, signed volume 2.
        //   Bar 1 leaves the window: CMF over bars 2-4 = (-1 - 4 + 2) / (1 + 4 + 2) = -3 / 7.
        ChaikinMoneyFlow cmf = new(3);
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 11m, volume: 3m));
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 8m, volume: 1m));
        cmf.Update(Make.Bar(high: 10m, low: 6m, close: 6m, volume: 4m));
        Check.Close(-0.4375m, cmf.Value);

        cmf.Update(Make.Bar(high: 14m, low: 10m, close: 14m, volume: 2m));
        Check.Close(-3m / 7m, cmf.Value);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(14)]
    [InlineData(20)]
    public void From_the_first_complete_window_on_both_sides_match_the_naive_reference(int period)
    {
        decimal?[] expected = Reference.ChaikinMoneyFlow(Series.Bars, period);
        ChaikinMoneyFlow cmf = new(period);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            cmf.Update(Make.Bar(Series.Bars[i]));
            Assert.Equal(expected[i].HasValue, cmf.IsInitialized);
            if (expected[i] is { } value)
            {
                Check.Close(value, cmf.Value, because: $"index {i}");
            }
        }
    }

    [Fact]
    public void A_close_on_the_high_gives_one_and_on_the_low_gives_minus_one()
    {
        ChaikinMoneyFlow cmf = new(2);
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 12m, volume: 3m));
        cmf.Update(Make.Bar(high: 20m, low: 16m, close: 20m, volume: 1m));
        Assert.Equal(1m, cmf.Value);

        cmf.Reset();
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 8m, volume: 1m));
        cmf.Update(Make.Bar(high: 20m, low: 16m, close: 16m, volume: 3m));
        Assert.Equal(-1m, cmf.Value);
    }

    [Fact]
    public void A_close_in_the_middle_of_the_range_gives_zero()
    {
        ChaikinMoneyFlow cmf = new(1);
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 10m, volume: 5m));

        Assert.True(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);
    }

    [Fact]
    public void A_flat_bar_contributes_no_signed_volume_but_its_volume_still_counts()
    {
        // Bar 1 has no range, so its multiplier is 0 by definition rather than a division by zero.
        // Bar 2 closes on its high: multiplier 1, signed volume 2.
        // CMF = (0 + 2) / (10 + 2) = 1/6 - the flat bar dilutes the reading through the denominator.
        ChaikinMoneyFlow cmf = new(2);
        cmf.Update(Make.Bar(high: 100m, low: 100m, close: 100m, volume: 10m));
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 12m, volume: 2m));

        Check.Close(1m / 6m, cmf.Value);
    }

    [Fact]
    public void A_window_with_no_volume_reads_zero_once_complete()
    {
        // Nothing traded, so there is nothing to weight by. The window is still complete: the
        // reading is defined (0) rather than the indicator staying uninitialized for ever.
        ChaikinMoneyFlow cmf = new(2);
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 11m, volume: 0m));
        Assert.False(cmf.IsInitialized);

        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 8m, volume: 0m));
        Assert.True(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);
    }

    [Fact]
    public void It_is_not_initialized_before_a_full_window()
    {
        ChaikinMoneyFlow cmf = new(4);
        for (int i = 1; i <= 3; i++)
        {
            cmf.Update(Make.Bar(high: 10m + i, low: 9m, close: 10m));
            Assert.True(cmf.HasInputs);
            Assert.False(cmf.IsInitialized, $"after {i} bars");
        }
    }

    [Fact]
    public void It_refuses_inputs_that_carry_no_bar_volume()
    {
        // The money flow index refuses the same inputs for the same reason: a single value and a
        // quote have no volume, and a trade is one print within a bar, not the bar's whole volume.
        ChaikinMoneyFlow cmf = new(2);

        Assert.Throws<NotSupportedException>(() => cmf.UpdateRaw(10m));
        Assert.Throws<NotSupportedException>(() => cmf.Update(Make.Quote(bid: 10m, ask: 11m)));
        Assert.Throws<NotSupportedException>(() => cmf.Update(Make.Trade(price: 10m)));
        Assert.False(cmf.HasInputs);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-25)]
    public void A_period_below_one_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChaikinMoneyFlow(period));
    }

    [Fact]
    public void Reset_forgets_signed_and_total_volume()
    {
        ChaikinMoneyFlow cmf = new(2);
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 11m, volume: 3m));
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 8m, volume: 1m));
        Check.Close(0.125m, cmf.Value);

        cmf.Reset();

        Assert.False(cmf.HasInputs);
        Assert.False(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        // One bar is not a window any more, and its reading must not lean on the pre-reset samples.
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 12m, volume: 2m));
        Assert.False(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 8m, volume: 1m));
        Check.Close(1m / 3m, cmf.Value); // (2 - 1) / (2 + 1), from the post-reset bars alone
    }
}
