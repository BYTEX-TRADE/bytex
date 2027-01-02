using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Martin & McCann's ulcer index: for each close in the period, the percentage
// drawdown from the period's highest close, squared, averaged, square-rooted.
// Expected values below are derived by hand from that definition.
public class UlcerIndexTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // Period 3, closes 100, 90, 100: peak 100, drawdowns 0%, -10%, 0%,
        // so sqrt((0 + 100 + 0) / 3) = sqrt(100/3).
        UlcerIndex ulcer = new(3);
        ulcer.UpdateRaw(100m);
        Assert.False(ulcer.IsInitialized);
        ulcer.UpdateRaw(90m);
        Assert.False(ulcer.IsInitialized);
        ulcer.UpdateRaw(100m);

        Assert.True(ulcer.HasInputs);
        Assert.True(ulcer.IsInitialized);
        Check.Close(5.773502691896257645091487805m, ulcer.Value);

        // Next close 80 slides the window to 90, 100, 80: peak still 100,
        // drawdowns -10%, 0%, -20%, so sqrt((100 + 0 + 400) / 3) = sqrt(500/3).
        ulcer.UpdateRaw(80m);
        Check.Close(12.90994448735805628393088466m, ulcer.Value);
    }

    [Fact]
    public void A_series_that_never_falls_reads_zero_however_fast_it_rises()
    {
        UlcerIndex ulcer = new(4);
        foreach (decimal close in new[] { 10m, 20m, 40m, 80m })
        {
            ulcer.UpdateRaw(close);
        }

        Assert.True(ulcer.IsInitialized);
        Assert.Equal(0m, ulcer.Value);
    }

    [Fact]
    public void A_flat_series_reads_zero()
    {
        UlcerIndex ulcer = new(3);
        foreach (decimal close in new[] { 50m, 50m, 50m })
        {
            ulcer.UpdateRaw(close);
        }

        Assert.Equal(0m, ulcer.Value);
    }

    [Fact]
    public void One_deep_drawdown_counts_for_more_than_shallow_ones()
    {
        // Period 2, closes 100 then 80: drawdowns 0% and -20%,
        // so sqrt((0 + 400) / 2) = sqrt(200).
        UlcerIndex ulcer = new(2);
        ulcer.UpdateRaw(100m);
        ulcer.UpdateRaw(80m);

        Check.Close(14.14213562373095048801688724m, ulcer.Value);
    }

    [Fact]
    public void Bars_feed_the_close()
    {
        UlcerIndex ulcer = new(2);
        ulcer.Update(Make.Bar(high: 101m, low: 99m, close: 100m));
        ulcer.Update(Make.Bar(high: 81m, low: 79m, close: 80m));

        Check.Close(14.14213562373095048801688724m, ulcer.Value);
    }

    [Fact]
    public void Reset_clears_the_window_and_the_value()
    {
        UlcerIndex ulcer = new(2);
        ulcer.UpdateRaw(100m);
        ulcer.UpdateRaw(80m);
        Assert.True(ulcer.Value > 0m);

        ulcer.Reset();

        Assert.False(ulcer.HasInputs);
        Assert.False(ulcer.IsInitialized);
        Assert.Equal(0m, ulcer.Value);

        // The first close after a reset must not be measured against the peak
        // remembered before it: 50 then 50 is flat, not a 50% drawdown.
        ulcer.UpdateRaw(50m);
        ulcer.UpdateRaw(50m);
        Assert.Equal(0m, ulcer.Value);
    }

    [Fact]
    public void A_period_below_one_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new UlcerIndex(0));
    }
}
