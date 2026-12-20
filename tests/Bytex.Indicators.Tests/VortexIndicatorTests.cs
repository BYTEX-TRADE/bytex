using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Vortex indicator (Botes and Siepman, 2010). For each bar-to-bar move: VM+ = |high - previous low|,
// VM- = |low - previous high|, TR = max(high - low, |high - previous close|, |low - previous close|).
// VI+ = sum(VM+) / sum(TR) and VI- = sum(VM-) / sum(TR) over the period, so the first full value needs
// period + 1 bars. The lines are ratios, not percentages: a gap can push VM+ past TR, so VI+ can exceed 1.
public class VortexIndicatorTests
{
    [Fact]
    public void The_worked_example_gives_plus_eight_sixths_and_minus_three_sixths()
    {
        // (10,8,9) -> (12,9,11): VM+ = |12-8| = 4, VM- = |9-10| = 1, TR = max(3, 3, 0) = 3.
        // (12,9,11) -> (13,10,12): VM+ = |13-9| = 4, VM- = |10-12| = 2, TR = max(3, 2, 1) = 3.
        // Sums over the two moves: VM+ 8, VM- 3, TR 6.
        VortexIndicator vortex = new(2);
        vortex.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        Assert.False(vortex.IsInitialized);

        vortex.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        Assert.False(vortex.IsInitialized);

        vortex.Update(Make.Bar(high: 13m, low: 10m, close: 12m));
        Assert.True(vortex.IsInitialized);
        Check.Close(8m / 6m, vortex.Plus);
        Check.Close(3m / 6m, vortex.Minus);
        Check.Close(5m / 6m, vortex.Value);
    }

    [Fact]
    public void The_window_drops_the_oldest_move_once_it_is_full()
    {
        VortexIndicator vortex = new(2);
        vortex.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        vortex.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        vortex.Update(Make.Bar(high: 13m, low: 10m, close: 12m));

        // (13,10,12) -> (13,12,12.5): VM+ = |13-10| = 3, VM- = |12-13| = 1, TR = max(1, 1, 0) = 1.
        // The window now holds moves two and three: VM+ 4+3 = 7, VM- 2+1 = 3, TR 3+1 = 4.
        vortex.Update(Make.Bar(high: 13m, low: 12m, close: 12.5m));
        Check.Close(7m / 4m, vortex.Plus);
        Check.Close(3m / 4m, vortex.Minus);
    }

    [Fact]
    public void A_steady_uptrend_gives_plus_four_thirds_and_minus_zero()
    {
        // Each move: VM+ = |high - previous low| = 2, VM- = |low - previous high| = 0,
        // TR = max(1, 1.5, 0.5) = 1.5, so VI+ = 2 / 1.5 on every full window.
        VortexIndicator vortex = new(4);
        for (int i = 0; i < 20; i++)
        {
            vortex.Update(Make.Bar(high: 10m + i, low: 9m + i, close: 9.5m + i));
        }

        Check.Close(4m / 3m, vortex.Plus);
        Assert.Equal(0m, vortex.Minus);
    }

    [Fact]
    public void A_steady_downtrend_is_the_mirror_image()
    {
        VortexIndicator vortex = new(4);
        for (int i = 0; i < 20; i++)
        {
            vortex.Update(Make.Bar(high: 100m - i, low: 99m - i, close: 99.5m - i));
        }

        Assert.Equal(0m, vortex.Plus);
        Check.Close(4m / 3m, vortex.Minus);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(7)]
    [InlineData(14)]
    public void Both_lines_match_a_from_scratch_recomputation_once_initialized(int period)
    {
        VortexIndicator vortex = new(period);
        int compared = 0;

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            vortex.Update(Make.Bar(Series.Bars[i]));
            if (!vortex.IsInitialized)
            {
                continue;
            }

            // Naive textbook sums over the last `period` moves, recomputed from the raw bars.
            decimal plus = 0m, minus = 0m, tr = 0m;
            for (int t = i - period + 1; t <= i; t++)
            {
                plus += Math.Abs(Series.Bars[t].High - Series.Bars[t - 1].Low);
                minus += Math.Abs(Series.Bars[t].Low - Series.Bars[t - 1].High);
                tr += Math.Max(
                    Series.Bars[t].High - Series.Bars[t].Low,
                    Math.Max(Math.Abs(Series.Bars[t].High - Series.Bars[t - 1].Close), Math.Abs(Series.Bars[t].Low - Series.Bars[t - 1].Close)));
            }

            Check.Close(plus / tr, vortex.Plus, because: $"VI+, index {i}");
            Check.Close(minus / tr, vortex.Minus, because: $"VI-, index {i}");
            compared++;
        }

        Assert.Equal(Series.Bars.Length - period, compared);
    }

    [Fact]
    public void It_initializes_on_the_period_plus_one_bar_not_before()
    {
        VortexIndicator vortex = new(4);
        Assert.False(vortex.HasInputs);

        for (int i = 0; i < 4; i++)
        {
            vortex.Update(Make.Bar(Series.Bars[i]));
            Assert.True(vortex.HasInputs);
            Assert.False(vortex.IsInitialized, $"after {i + 1} bars");
        }

        vortex.Update(Make.Bar(Series.Bars[4]));
        Assert.True(vortex.IsInitialized);
    }

    [Fact]
    public void Bars_without_any_range_leave_both_lines_at_zero()
    {
        VortexIndicator vortex = new(3);
        for (int i = 0; i < 12; i++)
        {
            vortex.Update(Make.Bar(high: 5m, low: 5m, close: 5m));
        }

        Assert.Equal((0m, 0m, 0m), (vortex.Plus, vortex.Minus, vortex.Value));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-14)]
    public void A_period_below_one_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new VortexIndicator(period));
    }

    [Fact]
    public void Reset_forgets_the_previous_bar_and_all_summed_moves()
    {
        VortexIndicator vortex = new(2);
        for (int i = 0; i < 8; i++)
        {
            vortex.Update(Make.Bar(high: 1000m - 10m * i, low: 990m - 10m * i, close: 995m - 10m * i));
        }

        vortex.Reset();

        Assert.False(vortex.HasInputs);
        Assert.False(vortex.IsInitialized);
        Assert.Equal((0m, 0m, 0m), (vortex.Plus, vortex.Minus, vortex.Value));

        // The worked example again: any leftover sums from the downtrend above would move these off 8/6 and 3/6.
        vortex.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        vortex.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        vortex.Update(Make.Bar(high: 13m, low: 10m, close: 12m));
        Check.Close(8m / 6m, vortex.Plus);
        Check.Close(3m / 6m, vortex.Minus);
    }
}
