using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

public class VortexIndicatorTests
{
    [Fact]
    public void The_first_bar_seeds_the_two_transition_example()
    {
        VortexIndicator vi = new(2);
        vi.Update(Make.Bar(10m, 8m, 9m));
        Assert.True(vi.HasInputs);
        Assert.False(vi.IsInitialized);
        vi.Update(Make.Bar(12m, 9m, 11m));
        Assert.False(vi.IsInitialized);
        Assert.Equal((0m, 0m), (vi.Positive, vi.Negative));

        vi.Update(Make.Bar(13m, 10m, 12m));
        // VM+ = 4 + 4, VM- = 1 + 2 and TR = 3 + 3. Ratios can exceed one.
        Assert.True(vi.IsInitialized);
        Assert.Equal((8m / 6m, 3m / 6m), (vi.Positive, vi.Negative));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(7)]
    [InlineData(14)]
    [InlineData(39)]
    public void Every_complete_window_agrees_with_a_fresh_sum(int period)
    {
        VortexIndicator vi = new(period);
        Ohlcv[] bars = Series.Bars;
        for (int i = 0; i < bars.Length; i++)
        {
            vi.Update(Make.Bar(bars[i]));
            Assert.Equal(i >= period, vi.IsInitialized);
            if (i < period)
            {
                Assert.Equal((0m, 0m), (vi.Positive, vi.Negative));
                continue;
            }

            // Recompute each window from scratch using Wilder's three candidate ranges.
            decimal up = 0m, down = 0m, tr = 0m;
            for (int j = i - period; j < i; j++)
            {
                Ohlcv a = bars[j], b = bars[j + 1];
                up += Math.Abs(a.Low - b.High);
                down += Math.Abs(a.High - b.Low);
                tr += Math.Max(b.High - b.Low, Math.Max(Math.Abs(b.High - a.Close), Math.Abs(b.Low - a.Close)));
            }

            Assert.Equal((up / tr, down / tr), (vi.Positive, vi.Negative));
        }
    }

    [Fact]
    public void Gaps_include_the_previous_close_and_a_flat_window_clears_both_lines()
    {
        VortexIndicator vi = new(1);
        vi.Update(10m, 8m, 9m);
        vi.Update(16m, 14m, 15m); // gap up, true range 16 - 9
        Assert.Equal((8m / 7m, 4m / 7m), (vi.Positive, vi.Negative));
        vi.Update(9m, 7m, 8m); // gap down, true range 15 - 7
        Assert.Equal((5m / 8m, 9m / 8m), (vi.Positive, vi.Negative));

        vi.UpdateRaw(8m); // zero range even though both movements are nonzero
        Assert.True(vi.IsInitialized);
        Assert.Equal((0m, 0m), (vi.Positive, vi.Negative));
        vi.UpdateRaw(9m);
        Assert.Equal((1m, 1m), (vi.Positive, vi.Negative));
    }

    [Fact]
    public void Reset_drops_the_anchor_and_evicted_history()
    {
        VortexIndicator vi = new(2);
        vi.UpdateRaw(100m);
        vi.UpdateRaw(200m);
        vi.UpdateRaw(300m);
        vi.UpdateRaw(400m);
        vi.Reset();
        Assert.False(vi.HasInputs);
        Assert.False(vi.IsInitialized);
        Assert.Equal((0m, 0m), (vi.Positive, vi.Negative));
        vi.Update(10m, 8m, 9m);
        vi.Update(12m, 9m, 11m);
        Assert.False(vi.IsInitialized);
        vi.Update(13m, 10m, 12m);
        Assert.Equal((8m / 6m, 3m / 6m), (vi.Positive, vi.Negative));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void The_period_must_be_positive(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>("period", () => new VortexIndicator(period));
    }
}
