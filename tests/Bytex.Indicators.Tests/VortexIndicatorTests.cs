using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Vortex Indicator (Botes and Siepman, 2010). Over N bar-to-bar moves:
//   VI+ = sum |high - previous low| / sum TR
//   VI- = sum |low  - previous high| / sum TR
// with TR the usual true range, max(high - low, |high - previous close|, |low - previous close|).
// Every expected value below is worked out by hand from the bars in that test, not taken from the class.
public class VortexIndicatorTests
{
    // Five bars: (10, 9, 9.5) (11, 9.5, 10.5) (12, 10, 11.5) (11.5, 10.5, 11) (13, 11, 12.5).
    // Moves |H - prevL|: 2, 2.5, 1.5, 2.5. Moves |L - prevH|: 0.5, 1, 1.5, 0.5. True ranges: 1.5, 2, 1, 2.
    private static VortexIndicator Fed(int bars, int period = 3)
    {
        decimal[][] rows =
        [
            [10m, 9m, 9.5m],
            [11m, 9.5m, 10.5m],
            [12m, 10m, 11.5m],
            [11.5m, 10.5m, 11m],
            [13m, 11m, 12.5m],
        ];

        VortexIndicator vi = new(period);
        for (int i = 0; i < bars; i++)
        {
            vi.Update(Make.Bar(high: rows[i][0], low: rows[i][1], close: rows[i][2]));
        }

        return vi;
    }

    [Fact]
    public void The_lines_are_the_summed_moves_over_the_summed_true_range()
    {
        VortexIndicator vi = Fed(4);

        // First three moves: 2 + 2.5 + 1.5 = 6 and 0.5 + 1 + 1.5 = 3, over true ranges 1.5 + 2 + 1 = 4.5.
        Check.Close(4m / 3m, vi.Plus);
        Check.Close(2m / 3m, vi.Minus);
        Assert.True(vi.IsInitialized);
    }

    [Fact]
    public void The_window_rolls_so_the_oldest_move_leaves_the_sum()
    {
        VortexIndicator vi = Fed(5);

        // Moves 2.5 + 1.5 + 2.5 = 6.5 and 1 + 1.5 + 0.5 = 3, over true ranges 2 + 1 + 2 = 5.
        Check.Close(1.3m, vi.Plus);
        Check.Close(0.6m, vi.Minus);
    }

    [Fact]
    public void A_steady_uptrend_lifts_the_plus_line_and_leaves_the_minus_line_at_zero()
    {
        // Every bar is one wide and one higher than the last: high 10 + i, low 9 + i, close 9.5 + i.
        // |high - previous low| = 2, |low - previous high| = 0, and TR = max(1, 1.5, 0.5) = 1.5 on every bar.
        VortexIndicator vi = new(3);
        for (int i = 0; i < 6; i++)
        {
            vi.Update(Make.Bar(high: 10m + i, low: 9m + i, close: 9.5m + i));
        }

        Check.Close(2m / 1.5m, vi.Plus);
        Assert.Equal(0m, vi.Minus);
    }

    [Fact]
    public void Nothing_is_reported_until_a_full_period_of_moves_has_been_summed()
    {
        VortexIndicator vi = new(3);

        Assert.False(vi.HasInputs);
        Assert.False(vi.IsInitialized);
        Assert.Equal(0m, vi.Plus);
        Assert.Equal(0m, vi.Minus);

        // One bar: it has seen a bar, but no bar-to-bar move yet.
        vi.Update(Make.Bar(high: 10m, low: 9m, close: 9.5m));
        Assert.True(vi.HasInputs);
        Assert.False(vi.IsInitialized);

        // Two and three bars: the first, second and third moves are summed, the window is not full until the fourth bar.
        vi.Update(Make.Bar(high: 11m, low: 9.5m, close: 10.5m));
        Assert.False(vi.IsInitialized);

        vi.Update(Make.Bar(high: 12m, low: 10m, close: 11.5m));
        Assert.False(vi.IsInitialized);

        vi.Update(Make.Bar(high: 11.5m, low: 10.5m, close: 11m));
        Assert.True(vi.IsInitialized);
    }

    [Fact]
    public void A_market_that_never_moves_leaves_both_lines_at_zero()
    {
        // Every true range is zero, so there is no range to divide by and neither line may claim a value.
        VortexIndicator vi = new(2);
        for (int i = 0; i < 6; i++)
        {
            vi.Update(Make.Bar(high: 10m, low: 10m, close: 10m));
        }

        Assert.Equal(0m, vi.Plus);
        Assert.Equal(0m, vi.Minus);
    }

    [Fact]
    public void Reset_returns_it_to_the_state_of_a_fresh_indicator()
    {
        VortexIndicator vi = Fed(4);
        Check.Close(4m / 3m, vi.Plus);

        vi.Reset();

        Assert.False(vi.HasInputs);
        Assert.False(vi.IsInitialized);
        Assert.Equal(0m, vi.Plus);
        Assert.Equal(0m, vi.Minus);

        // Replaying the same four bars reproduces the first run exactly.
        vi.Update(Make.Bar(high: 10m, low: 9m, close: 9.5m));
        vi.Update(Make.Bar(high: 11m, low: 9.5m, close: 10.5m));
        vi.Update(Make.Bar(high: 12m, low: 10m, close: 11.5m));
        vi.Update(Make.Bar(high: 11.5m, low: 10.5m, close: 11m));
        Check.Close(4m / 3m, vi.Plus);
        Check.Close(2m / 3m, vi.Minus);
    }

    [Fact]
    public void The_vector_in_the_starter_issue_comes_out_as_the_issue_says()
    {
        // The starter issue gives three bars: (10, 8, 9), (12, 9, 11), (13, 10, 12).
        // Two moves: plus 4 + 4 = 8, minus 1 + 2 = 3, true ranges 3 + 3 = 6. So 8/6 and 3/6.
        VortexIndicator vi = new(2);
        vi.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        vi.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        vi.Update(Make.Bar(high: 13m, low: 10m, close: 12m));

        Check.Close(8m / 6m, vi.Plus);
        Check.Close(3m / 6m, vi.Minus);
    }

    [Fact]
    public void A_period_below_one_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new VortexIndicator(0));
    }
}
