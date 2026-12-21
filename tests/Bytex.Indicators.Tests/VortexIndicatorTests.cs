using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

public class VortexIndicatorTests
{
    [Fact]
    public void Extreme_movements_keep_both_ratios_and_expire_exactly()
    {
        VortexIndicator vortex = new(2);
        vortex.UpdateRaw(decimal.MinValue);
        vortex.UpdateRaw(decimal.MaxValue);
        vortex.UpdateRaw(decimal.MinValue);
        Assert.Equal((1m, 1m), (vortex.Positive, vortex.Negative));

        vortex.UpdateRaw(1m);
        vortex.Update(3m, 1m, 2m);
        vortex.Update(4m, 2m, 3m);
        Assert.Equal((1.25m, 0.25m), (vortex.Positive, vortex.Negative));
    }

    [Fact]
    public void Two_transitions_require_three_bars_and_share_the_same_true_range_sum()
    {
        VortexIndicator vortex = new(2);
        vortex.Update(Make.Bar(10m, 8m, 9m));
        Assert.True(vortex.HasInputs);
        Assert.False(vortex.IsInitialized);

        vortex.Update(Make.Bar(12m, 9m, 11m));
        Assert.False(vortex.IsInitialized);
        Assert.Equal((0m, 0m), (vortex.Positive, vortex.Negative));

        vortex.Update(Make.Bar(13m, 10m, 12m));

        // VM+ = 4 + 4, VM- = 1 + 2, TR = 3 + 3.
        Assert.True(vortex.IsInitialized);
        Assert.Equal(8m / 6m, vortex.Positive);
        Assert.Equal(3m / 6m, vortex.Negative);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(14)]
    public void Both_lines_match_a_fresh_sum_over_each_window(int period)
    {
        VortexIndicator vortex = new(period);
        (decimal?[] positive, decimal?[] negative) = Reference.Vortex(Series.Bars, period);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            vortex.Update(Make.Bar(Series.Bars[i]));

            Assert.Equal(i >= period, vortex.IsInitialized);
            Assert.Equal(positive[i] ?? 0m, vortex.Positive);
            Assert.Equal(negative[i] ?? 0m, vortex.Negative);
        }
    }

    [Fact]
    public void Gaps_count_from_the_previous_close_and_expire_with_their_movements()
    {
        VortexIndicator vortex = new(2);
        vortex.Update(10m, 8m, 9m);
        vortex.Update(15m, 14m, 15m); // Gap up. VM+ = 7, VM- = 4, TR = 15 - 9.
        vortex.Update(12m, 9m, 11m);  // Gap down. VM+ = 2, VM- = 6, TR = 15 - 9.
        Assert.Equal((9m / 12m, 10m / 12m), (vortex.Positive, vortex.Negative));

        vortex.Update(13m, 10m, 12m); // Replaces the gap up with VM+ = 4, VM- = 2, TR = 3.
        Assert.Equal((6m / 9m, 8m / 9m), (vortex.Positive, vortex.Negative));
    }

    [Fact]
    public void A_flat_window_initializes_and_clears_both_lines_when_movement_rolls_out()
    {
        VortexIndicator vortex = new(2);
        for (int i = 0; i < 3; i++)
        {
            vortex.Update(Make.Bar(5m, 5m, 5m));
        }

        Assert.True(vortex.IsInitialized);
        Assert.Equal((0m, 0m), (vortex.Positive, vortex.Negative));

        vortex.UpdateRaw(7m);
        Assert.Equal((1m, 1m), (vortex.Positive, vortex.Negative));

        vortex.UpdateRaw(7m);
        vortex.UpdateRaw(7m);
        Assert.True(vortex.IsInitialized);
        Assert.Equal((0m, 0m), (vortex.Positive, vortex.Negative));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_period_below_one_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>("period", () => new VortexIndicator(period));
    }
}
