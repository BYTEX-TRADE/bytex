using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Vortex (Botes and Siepman, 2010), over the last N transitions between bars:
//   VM+ = |H - prevL|, VM- = |L - prevH|, TR = max(H - L, |H - prevC|, |L - prevC|)
//   VI+ = sum(VM+) / sum(TR), VI- = sum(VM-) / sum(TR)
public class VortexIndicatorTests
{
    [Fact]
    public void Two_transitions_match_the_values_worked_out_by_hand()
    {
        // H   L   C     VM+           VM-           TR
        // 10  8   9     -             -             -
        // 12  9   11    |12-8| = 4    |9-10| = 1    max(3, |12-9|, |9-9|)    = 3
        // 13  10  12    |13-9| = 4    |10-12| = 2   max(3, |13-11|, |10-11|) = 3
        VortexIndicator vortex = new(2);
        vortex.Update(Make.Bar(10m, 8m, 9m));
        vortex.Update(Make.Bar(12m, 9m, 11m));
        vortex.Update(Make.Bar(13m, 10m, 12m));

        Assert.True(vortex.IsInitialized);
        Check.Close(8m / 6m, vortex.Positive);
        Check.Close(3m / 6m, vortex.Negative);
    }

    [Fact]
    public void The_window_drops_old_transitions_and_a_gap_counts_through_the_previous_close()
    {
        // N = 2, continuing the table above with a gap down and a gap up.
        // H   L   C     VM+            VM-            TR                              sums over 2 (VM+, VM-, TR)
        // 13  10  12    4              2              3
        // 7   5   6     |7-10| = 3     |5-13| = 8     max(2, |7-12|, |5-12|)  = 7     7, 10, 10
        // 16  15  15    |16-5| = 11    |15-7| = 8     max(1, |16-6|, |15-6|)  = 10    14, 16, 17
        VortexIndicator vortex = new(2);
        vortex.Update(Make.Bar(10m, 8m, 9m));
        vortex.Update(Make.Bar(12m, 9m, 11m));
        vortex.Update(Make.Bar(13m, 10m, 12m));

        vortex.Update(Make.Bar(7m, 5m, 6m));
        Check.Close(0.7m, vortex.Positive);
        Check.Close(1m, vortex.Negative);

        vortex.Update(Make.Bar(16m, 15m, 15m));
        Check.Close(14m / 17m, vortex.Positive);
        Check.Close(16m / 17m, vortex.Negative);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(14)]
    public void Values_match_the_naive_reference_on_the_bar_series(int period)
    {
        (decimal Plus, decimal Minus)?[] want = Reference.Vortex(Series.Bars, period);
        VortexIndicator vortex = new(period);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            vortex.Update(Make.Bar(Series.Bars[i]));
            Assert.Equal(want[i].HasValue, vortex.IsInitialized);
            if (want[i] is { } expected)
            {
                Check.Close(expected.Plus, vortex.Positive, because: $"VI+ at index {i}");
                Check.Close(expected.Minus, vortex.Negative, because: $"VI- at index {i}");
            }
        }
    }

    [Fact]
    public void Turning_the_market_upside_down_swaps_the_lines()
    {
        // Mirroring prices around 200 turns every high into a low: VM+ becomes VM- and the true range is unchanged.
        VortexIndicator vortex = new(5);
        VortexIndicator mirrored = new(5);
        foreach (Ohlcv bar in Series.Bars)
        {
            vortex.Update(bar.High, bar.Low, bar.Close);
            mirrored.Update(200m - bar.Low, 200m - bar.High, 200m - bar.Close);

            Assert.Equal(vortex.Positive, mirrored.Negative);
            Assert.Equal(vortex.Negative, mirrored.Positive);
        }
    }

    [Fact]
    public void Before_the_window_is_full_the_lines_cover_the_transitions_seen_so_far()
    {
        VortexIndicator vortex = new(3);
        Assert.False(vortex.HasInputs);

        vortex.Update(Make.Bar(10m, 8m, 9m));
        Assert.True(vortex.HasInputs);
        Assert.Equal(0m, vortex.Positive);
        Assert.Equal(0m, vortex.Negative);

        vortex.Update(Make.Bar(12m, 9m, 11m)); // VM+ 4, VM- 1, TR 3
        Assert.False(vortex.IsInitialized);
        Check.Close(4m / 3m, vortex.Positive);
        Check.Close(1m / 3m, vortex.Negative);
    }

    [Fact]
    public void A_window_without_true_range_reads_zero_even_when_there_was_movement()
    {
        // The second bar sits on the previous close, so TR = 0, while |9 - 8| and |9 - 10| are both 1.
        VortexIndicator vortex = new(1);
        vortex.Update(Make.Bar(10m, 8m, 9m));
        vortex.Update(Make.Bar(9m, 9m, 9m));

        Assert.True(vortex.IsInitialized);
        Assert.Equal(0m, vortex.Positive);
        Assert.Equal(0m, vortex.Negative);

        // The next window with a range is measured normally: VM+ 3, VM- 0, TR 3.
        vortex.Update(Make.Bar(12m, 9m, 12m));
        Assert.Equal(1m, vortex.Positive);
        Assert.Equal(0m, vortex.Negative);
    }

    [Fact]
    public void A_large_bar_leaves_nothing_behind_once_it_is_out_of_the_window()
    {
        VortexIndicator vortex = new(2);
        VortexIndicator fresh = new(2);
        vortex.Update(1_000_000_000_000_000m, 0.0000000001m, 9m);
        foreach ((decimal high, decimal low, decimal close) in new[] { (10m, 8m, 9m), (12m, 9m, 11m), (13m, 10m, 12m) })
        {
            vortex.Update(high, low, close);
            fresh.Update(high, low, close);
        }

        Assert.Equal(fresh.Positive, vortex.Positive);
        Assert.Equal(fresh.Negative, vortex.Negative);
    }

    [Fact]
    public void A_single_price_is_refused_and_changes_nothing()
    {
        VortexIndicator vortex = new(2);

        Assert.Throws<NotSupportedException>(() => vortex.UpdateRaw(100m));
        Assert.Throws<NotSupportedException>(() => vortex.Update(Make.Quote(99m, 101m)));
        Assert.Throws<NotSupportedException>(() => vortex.Update(Make.Trade(100m)));
        Assert.False(vortex.HasInputs);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-14)]
    public void A_period_below_one_is_rejected(int period)
    {
        Assert.Equal("period", Assert.Throws<ArgumentOutOfRangeException>(() => new VortexIndicator(period)).ParamName);
    }

    [Fact]
    public void Reset_forgets_the_previous_bar()
    {
        VortexIndicator vortex = new(1);
        vortex.Update(Make.Bar(1001m, 999m, 1000m));
        vortex.Update(Make.Bar(1002m, 1000m, 1001m));

        vortex.Reset();
        vortex.Update(Make.Bar(10m, 8m, 9m)); // only a reference again

        Assert.False(vortex.IsInitialized);
        Assert.Equal(0m, vortex.Positive);

        vortex.Update(Make.Bar(12m, 9m, 11m));
        Check.Close(4m / 3m, vortex.Positive);
        Check.Close(1m / 3m, vortex.Negative);
    }
}
