using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Vortex (Botes & Siepman, 2010): VM+ = |H - previous L|, VM- = |L - previous H|,
// VI+ = sum(VM+) / sum(TR) and VI- = sum(VM-) / sum(TR) over the period's moves.
public class VortexIndicatorTests
{
    [Fact]
    public void A_steady_uptrend_gives_plus_vi_above_one_and_minus_vi_below_one()
    {
        // Each bar rises by 1 with range 1 and close in the middle: VM+ = 2, VM- = 0, TR = 1.5.
        VortexIndicator vortex = new(4);
        for (int i = 0; i < 20; i++)
        {
            vortex.Update(Make.Bar(high: 10m + i, low: 9m + i, close: 9.5m + i));
        }

        Check.Close(4m / 3m, vortex.PlusVi);
        Assert.Equal(0m, vortex.MinusVi);
        Check.Close(4m / 3m, vortex.Value);
    }

    [Fact]
    public void A_steady_downtrend_is_the_mirror_image()
    {
        VortexIndicator vortex = new(4);
        for (int i = 0; i < 20; i++)
        {
            vortex.Update(Make.Bar(high: 100m - i, low: 99m - i, close: 99.5m - i));
        }

        Assert.Equal(0m, vortex.PlusVi);
        Check.Close(4m / 3m, vortex.MinusVi);
        Check.Close(-4m / 3m, vortex.Value);
    }

    [Fact]
    public void It_matches_a_hand_computed_two_move_window_and_then_rolls()
    {
        VortexIndicator vortex = new(2);
        vortex.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        Assert.False(vortex.IsInitialized);
        Assert.Equal((0m, 0m, 0m), (vortex.PlusVi, vortex.MinusVi, vortex.Value));

        // Move 1: VM+ = |12 - 8| = 4, VM- = |9 - 10| = 1, TR = max(3, |12 - 9|, |9 - 9|) = 3.
        vortex.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        Assert.False(vortex.IsInitialized);

        // Move 2: VM+ = |11 - 9| = 2, VM- = |7 - 12| = 5, TR = max(4, |11 - 11|, |7 - 11|) = 4.
        // Window sums: VM+ 6, VM- 6, TR 7.
        vortex.Update(Make.Bar(high: 11m, low: 7m, close: 8m));
        Assert.True(vortex.IsInitialized);
        Check.Close(6m / 7m, vortex.PlusVi);
        Check.Close(6m / 7m, vortex.MinusVi);
        Check.Close(0m, vortex.Value);

        // Move 3: VM+ = |13 - 7| = 6, VM- = |10 - 11| = 1, TR = max(3, |13 - 8|, |10 - 8|) = 5.
        // The first move leaves the window: VM+ 8, VM- 6, TR 9.
        vortex.Update(Make.Bar(high: 13m, low: 10m, close: 12m));
        Check.Close(8m / 9m, vortex.PlusVi);
        Check.Close(6m / 9m, vortex.MinusVi);
        Check.Close(2m / 9m, vortex.Value);
    }

    [Fact]
    public void It_matches_the_starter_issue_example()
    {
        // (10,8,9), (12,9,11), (13,10,12): VM+ sums to 4 + 4, VM- to 1 + 2, TR to 3 + 3.
        VortexIndicator vortex = new(2);
        vortex.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        vortex.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        vortex.Update(Make.Bar(high: 13m, low: 10m, close: 12m));

        Check.Close(8m / 6m, vortex.PlusVi);
        Check.Close(3m / 6m, vortex.MinusVi);
        Check.Close(5m / 6m, vortex.Value);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(7)]
    [InlineData(14)]
    public void It_matches_an_independent_window_sum_over_the_shared_series(int period)
    {
        VortexIndicator vortex = new(period);
        int compared = 0;

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            vortex.Update(Make.Bar(Series.Bars[i]));
            if (i < period)
            {
                Assert.False(vortex.IsInitialized, $"after {i + 1} bars");
                continue;
            }

            decimal plus = 0m;
            decimal minus = 0m;
            decimal trueRange = 0m;
            for (int j = i - period + 1; j <= i; j++)
            {
                Ohlcv bar = Series.Bars[j];
                Ohlcv previous = Series.Bars[j - 1];
                plus += Math.Abs(bar.High - previous.Low);
                minus += Math.Abs(bar.Low - previous.High);
                trueRange += Math.Max(bar.High - bar.Low,
                    Math.Max(Math.Abs(bar.High - previous.Close), Math.Abs(bar.Low - previous.Close)));
            }

            Assert.True(vortex.IsInitialized, $"after {i + 1} bars");
            Check.Close(plus / trueRange, vortex.PlusVi, because: $"VI+, index {i}");
            Check.Close(minus / trueRange, vortex.MinusVi, because: $"VI-, index {i}");
            Check.Close((plus - minus) / trueRange, vortex.Value, because: $"value, index {i}");
            compared++;
        }

        Assert.Equal(Series.Bars.Length - period, compared);
    }

    [Fact]
    public void Bars_without_any_range_leave_every_output_at_zero()
    {
        VortexIndicator vortex = new(3);
        for (int i = 0; i < 12; i++)
        {
            vortex.Update(Make.Bar(high: 5m, low: 5m, close: 5m));
        }

        Assert.True(vortex.IsInitialized);
        Assert.Equal((0m, 0m, 0m), (vortex.PlusVi, vortex.MinusVi, vortex.Value));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-14)]
    public void A_period_below_one_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new VortexIndicator(period));
    }

    [Fact]
    public void Reset_forgets_the_previous_bar_and_all_window_sums()
    {
        VortexIndicator vortex = new(2);
        for (int i = 0; i < 8; i++)
        {
            vortex.Update(Make.Bar(high: 1000m - 10m * i, low: 990m - 10m * i, close: 995m - 10m * i));
        }

        vortex.Reset();

        Assert.False(vortex.HasInputs);
        Assert.False(vortex.IsInitialized);
        Assert.Equal((0m, 0m, 0m), (vortex.PlusVi, vortex.MinusVi, vortex.Value));

        // A clean uptrend after the reset: any leftover VM- from the downtrend would make VI- non-zero.
        for (int i = 0; i < 3; i++)
        {
            vortex.Update(Make.Bar(high: 10m + i, low: 9m + i, close: 9.5m + i));
        }

        Check.Close(4m / 3m, vortex.PlusVi);
        Assert.Equal(0m, vortex.MinusVi);
    }
}
