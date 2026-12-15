using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Vortex indicator (Botes and Siepman, 2010). Over `period` bar-to-bar transitions:
//   VM+ = abs(high - previous low), VM- = abs(low - previous high),
//   TR  = max(high - low, abs(high - previous close), abs(low - previous close)),
//   VI+ = sum(VM+) / sum(TR), VI- = sum(VM-) / sum(TR).
// The first bar only supplies the previous high, low and close, so the first
// textbook value is on bar period + 1. Every expectation below is worked out
// from those definitions by hand, or by the from-scratch reference at the end.
public class VortexIndicatorTests
{
    [Fact]
    public void Two_transitions_give_the_hand_computed_ratios()
    {
        // (10,8,9) -> (12,9,11): VM+ = |12-8| = 4, VM- = |9-10| = 1, TR = max(3, |12-9|, |9-9|) = 3.
        // (12,9,11) -> (13,10,12): VM+ = |13-9| = 4, VM- = |10-12| = 2, TR = max(3, |13-11|, |10-11|) = 3.
        // VI+ = (4+4)/(3+3) = 8/6, VI- = (1+2)/(3+3) = 3/6.
        VortexIndicator vortex = new(2);
        Assert.False(vortex.HasInputs);
        Assert.False(vortex.IsInitialized);

        vortex.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        Assert.True(vortex.HasInputs);
        Assert.False(vortex.IsInitialized);
        Assert.Equal((0m, 0m), (vortex.Plus, vortex.Minus));

        vortex.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        Assert.False(vortex.IsInitialized);

        vortex.Update(Make.Bar(high: 13m, low: 10m, close: 12m));
        Assert.True(vortex.IsInitialized);
        Check.Close(8m / 6m, vortex.Plus);
        Check.Close(3m / 6m, vortex.Minus);
    }

    [Fact]
    public void A_steady_uptrend_gives_plus_four_thirds_and_minus_zero()
    {
        // Each bar steps up by 1 with a range of 1 and the close in the middle:
        // VM+ = |high - previous low| = 2, VM- = |low - previous high| = 0,
        // TR = max(1, 1.5, 0.5) = 1.5, so VI+ = 2/1.5 = 4/3 on every transition.
        VortexIndicator vortex = new(3);
        for (int i = 0; i < 4; i++)
        {
            vortex.Update(Make.Bar(high: 10m + i, low: 9m + i, close: 9.5m + i));
        }

        Assert.True(vortex.IsInitialized);
        Check.Close(4m / 3m, vortex.Plus);
        Assert.Equal(0m, vortex.Minus);
    }

    [Fact]
    public void A_steady_downtrend_is_the_mirror_image()
    {
        VortexIndicator vortex = new(3);
        for (int i = 0; i < 4; i++)
        {
            vortex.Update(Make.Bar(high: 100m - i, low: 99m - i, close: 99.5m - i));
        }

        Assert.True(vortex.IsInitialized);
        Assert.Equal(0m, vortex.Plus);
        Check.Close(4m / 3m, vortex.Minus);
    }

    [Fact]
    public void The_window_drops_the_oldest_transition()
    {
        // The two transitions above, then a repeat of the last bar:
        // (13,10,12) -> (13,10,12): VM+ = |13-10| = 3, VM- = |10-13| = 3, TR = max(3, 1, 2) = 3.
        // The period-2 window now holds transitions two and three:
        // VI+ = (4+3)/(3+3) = 7/6, VI- = (2+3)/(3+3) = 5/6.
        VortexIndicator vortex = new(2);
        vortex.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        vortex.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        vortex.Update(Make.Bar(high: 13m, low: 10m, close: 12m));
        vortex.Update(Make.Bar(high: 13m, low: 10m, close: 12m));

        Check.Close(7m / 6m, vortex.Plus);
        Check.Close(5m / 6m, vortex.Minus);
    }

    [Fact]
    public void A_gap_counts_in_the_true_range_through_the_previous_close()
    {
        // (10,8,9) -> (20,19,19.5): the bar itself spans only 1, but it gapped
        // 10 above the previous close, so TR = max(1, |20-9|, |19-9|) = 11.
        // VM+ = |20-8| = 12, VM- = |19-10| = 9.
        VortexIndicator vortex = new(1);
        vortex.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        vortex.Update(Make.Bar(high: 20m, low: 19m, close: 19.5m));

        Assert.True(vortex.IsInitialized);
        Check.Close(12m / 11m, vortex.Plus);
        Check.Close(9m / 11m, vortex.Minus);
    }

    [Fact]
    public void Bars_without_any_range_leave_both_lines_at_zero()
    {
        // Every VM and TR is zero; the convention is 0/0 reads as zero on both
        // lines, and the filled window still counts as initialized.
        VortexIndicator vortex = new(2);
        for (int i = 0; i < 5; i++)
        {
            vortex.Update(Make.Bar(high: 5m, low: 5m, close: 5m));
        }

        Assert.True(vortex.IsInitialized);
        Assert.Equal((0m, 0m), (vortex.Plus, vortex.Minus));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(7)]
    [InlineData(14)]
    public void Both_lines_match_a_from_scratch_reference_over_the_shared_series(int period)
    {
        VortexIndicator vortex = new(period);
        int compared = 0;

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            vortex.Update(Make.Bar(Series.Bars[i]));
            if (i >= period)
            {
                (decimal plus, decimal minus) = ReferenceValue(Series.Bars, i, period);
                Check.Close(plus, vortex.Plus, because: $"VI+, index {i}");
                Check.Close(minus, vortex.Minus, because: $"VI-, index {i}");
                compared++;
            }
        }

        Assert.Equal(Series.Bars.Length - period, compared);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-14)]
    public void A_period_below_one_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new VortexIndicator(period));
    }

    [Fact]
    public void Reset_forgets_the_previous_bar_and_the_window()
    {
        VortexIndicator vortex = new(2);
        for (int i = 0; i < 8; i++)
        {
            vortex.Update(Make.Bar(high: 1000m - 10m * i, low: 990m - 10m * i, close: 995m - 10m * i));
        }

        vortex.Reset();

        Assert.False(vortex.HasInputs);
        Assert.False(vortex.IsInitialized);
        Assert.Equal((0m, 0m), (vortex.Plus, vortex.Minus));

        // The hand-computed case again: any leftover movement from the steep
        // downtrend above would move both ratios away from 8/6 and 3/6.
        vortex.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        vortex.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        vortex.Update(Make.Bar(high: 13m, low: 10m, close: 12m));

        Assert.True(vortex.IsInitialized);
        Check.Close(8m / 6m, vortex.Plus);
        Check.Close(3m / 6m, vortex.Minus);
    }

    /// <summary>The definition applied directly to the bars ending at <paramref name="index"/>, sharing no state with the indicator.</summary>
    private static (decimal Plus, decimal Minus) ReferenceValue(Ohlcv[] bars, int index, int period)
    {
        decimal plusMovement = 0m;
        decimal minusMovement = 0m;
        decimal trueRange = 0m;
        for (int i = index - period + 1; i <= index; i++)
        {
            plusMovement += Math.Abs(bars[i].High - bars[i - 1].Low);
            minusMovement += Math.Abs(bars[i].Low - bars[i - 1].High);
            trueRange += Math.Max(
                bars[i].High - bars[i].Low,
                Math.Max(Math.Abs(bars[i].High - bars[i - 1].Close), Math.Abs(bars[i].Low - bars[i - 1].Close)));
        }

        return trueRange == 0m ? (0m, 0m) : (plusMovement / trueRange, minusMovement / trueRange);
    }
}
