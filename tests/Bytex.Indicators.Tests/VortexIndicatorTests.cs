using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Vortex indicator (Botes and Siepman, 2010). For each bar after the first:
//   VM+ = |high - previous low|, VM- = |low - previous high|
//   TR  = max(high - low, |high - previous close|, |low - previous close|)
// VI+ is the sum of VM+ over the last period transitions divided by the sum of TR
// over the same transitions, and VI- likewise. The expectations below are worked
// by hand or recomputed from that definition inside the test, never read back
// from the indicator under test.
public class VortexIndicatorTests
{
    [Fact]
    public void The_starter_example_gives_eight_sixths_and_three_sixths()
    {
        // Bars (high, low, close): (10,8,9), (12,9,11), (13,10,12), period 2.
        // Transition 1: VM+ = |12-8| = 4, VM- = |9-10| = 1,
        //               TR = max(3, |12-9|, |9-9|) = 3.
        // Transition 2: VM+ = |13-9| = 4, VM- = |10-12| = 2,
        //               TR = max(3, |13-11|, |10-11|) = 3.
        // VI+ = 8/6, VI- = 3/6.
        VortexIndicator vortex = new(2);
        vortex.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        Assert.True(vortex.HasInputs);
        Assert.False(vortex.IsInitialized);

        vortex.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        Assert.False(vortex.IsInitialized, "one transition does not fill a period of two");

        vortex.Update(Make.Bar(high: 13m, low: 10m, close: 12m));
        Assert.True(vortex.IsInitialized);
        Check.Close(8m / 6m, vortex.Positive);
        Check.Close(3m / 6m, vortex.Negative);
        Check.Close(8m / 6m - 3m / 6m, vortex.Value);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(14)]
    public void Both_lines_match_a_from_scratch_recomputation_on_every_bar(int period)
    {
        VortexIndicator vortex = new(period);
        int compared = 0;
        for (int i = 0; i < Series.Bars.Length; i++)
        {
            vortex.Update(Make.Bar(Series.Bars[i]));
            if (i < period)
            {
                Assert.False(vortex.IsInitialized, $"index {i}");
                continue;
            }

            (decimal positive, decimal negative) = Reference(Series.Bars, i, period);
            Assert.True(vortex.IsInitialized, $"index {i}");
            Check.Close(positive, vortex.Positive, because: $"VI+, index {i}");
            Check.Close(negative, vortex.Negative, because: $"VI-, index {i}");
            compared++;
        }

        Assert.Equal(Series.Bars.Length - period, compared);
    }

    [Fact]
    public void A_steady_uptrend_puts_the_positive_line_above_the_negative()
    {
        // Each bar rises by 1 with range 1 and the close in the middle.
        // VM+ = |high - previous low| = 2, VM- = |low - previous high| = 0,
        // TR = max(1, 1.5, 0.5) = 1.5, so VI+ = 2/1.5 and VI- = 0 at any period.
        VortexIndicator vortex = new(4);
        for (int i = 0; i < 10; i++)
        {
            vortex.Update(Make.Bar(high: 10m + i, low: 9m + i, close: 9.5m + i));
        }

        Check.Close(2m / 1.5m, vortex.Positive);
        Assert.Equal(0m, vortex.Negative);
    }

    [Fact]
    public void A_steady_downtrend_is_the_mirror_image()
    {
        VortexIndicator vortex = new(4);
        for (int i = 0; i < 10; i++)
        {
            vortex.Update(Make.Bar(high: 100m - i, low: 99m - i, close: 99.5m - i));
        }

        Assert.Equal(0m, vortex.Positive);
        Check.Close(2m / 1.5m, vortex.Negative);
    }

    [Fact]
    public void A_gap_can_push_a_line_above_one()
    {
        // The second bar gaps far above the first: VM+ = |30-8| = 22 while
        // TR = max(2, |30-9|, |28-9|) = 21, so VI+ = 22/21 with period 1.
        // A reader who assumes both lines live in [0, 1] is wrong; pin that.
        VortexIndicator vortex = new(1);
        vortex.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        vortex.Update(Make.Bar(high: 30m, low: 28m, close: 29m));

        Check.Close(22m / 21m, vortex.Positive);
        Assert.True(vortex.Positive > 1m);
    }

    [Fact]
    public void Flat_bars_leave_both_lines_at_zero_once_initialized()
    {
        VortexIndicator vortex = new(3);
        for (int i = 0; i < 8; i++)
        {
            vortex.Update(Make.Bar(high: 5m, low: 5m, close: 5m));
        }

        Assert.True(vortex.IsInitialized);
        Assert.Equal((0m, 0m, 0m), (vortex.Positive, vortex.Negative, vortex.Value));
    }

    [Fact]
    public void Movement_that_leaves_the_window_stops_counting()
    {
        // Period 1 reads only the latest transition. After a jump up, a flat
        // bar at the new level has VM+ = |30-28| = 2, VM- = |28-30| = 2,
        // TR = 2, so both lines read 1 and the earlier gap is forgotten.
        VortexIndicator vortex = new(1);
        vortex.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        vortex.Update(Make.Bar(high: 30m, low: 28m, close: 29m));
        vortex.Update(Make.Bar(high: 30m, low: 28m, close: 29m));

        Check.Close(1m, vortex.Positive);
        Check.Close(1m, vortex.Negative);
        Check.Close(0m, vortex.Value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-14)]
    public void A_period_below_one_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new VortexIndicator(period));
    }

    [Fact]
    public void Reset_forgets_the_previous_bar_and_both_windows()
    {
        VortexIndicator vortex = new(2);
        for (int i = 0; i < 6; i++)
        {
            vortex.Update(Make.Bar(high: 100m - 10m * i, low: 90m - 10m * i, close: 95m - 10m * i));
        }

        vortex.Reset();

        Assert.False(vortex.HasInputs);
        Assert.False(vortex.IsInitialized);
        Assert.Equal((0m, 0m), (vortex.Positive, vortex.Negative));

        // The starter example again: any leftover downtrend movement would
        // change these two fractions.
        vortex.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        vortex.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        vortex.Update(Make.Bar(high: 13m, low: 10m, close: 12m));
        Check.Close(8m / 6m, vortex.Positive);
        Check.Close(3m / 6m, vortex.Negative);
    }

    [Fact]
    public void Raw_values_measure_movement_between_successive_values()
    {
        // UpdateRaw treats each value as a bar with high = low = close, so a
        // step of 2 gives VM+ = VM- = TR = 2 and both lines read 1.
        VortexIndicator vortex = new(2);
        vortex.UpdateRaw(10m);
        vortex.UpdateRaw(12m);
        vortex.UpdateRaw(14m);

        Assert.True(vortex.IsInitialized);
        Check.Close(1m, vortex.Positive);
        Check.Close(1m, vortex.Negative);
    }

    // The published definition, recomputed from the raw bars for one index.
    private static (decimal Positive, decimal Negative) Reference(Ohlcv[] bars, int index, int period)
    {
        decimal positive = 0m, negative = 0m, range = 0m;
        for (int i = index - period + 1; i <= index; i++)
        {
            positive += Math.Abs(bars[i].High - bars[i - 1].Low);
            negative += Math.Abs(bars[i].Low - bars[i - 1].High);
            range += Math.Max(
                bars[i].High - bars[i].Low,
                Math.Max(Math.Abs(bars[i].High - bars[i - 1].Close), Math.Abs(bars[i].Low - bars[i - 1].Close)));
        }

        return range == 0m ? (0m, 0m) : (positive / range, negative / range);
    }
}
