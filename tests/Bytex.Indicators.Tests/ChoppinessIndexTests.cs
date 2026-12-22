using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// CHOP = 100 * log10(sum of true range / (highest high - lowest low)) / log10(period).
// Every expected number below is worked out from that definition in the comment above it.
public class ChoppinessIndexTests
{
    [Fact]
    public void A_clean_trend_is_not_choppy()
    {
        // Ten bars rising by one: each true range is 1, sum 10; highest high 10, lowest low 0,
        // range 10. Ratio 1, log10(1) = 0, so CHOP = 0.
        ChoppinessIndex chop = new(10);
        for (int i = 0; i < 9; i++)
        {
            chop.Update(Make.Bar(i + 1m, i, i + 1m));
        }

        Assert.False(chop.IsInitialized);
        chop.Update(Make.Bar(10m, 9m, 10m));

        Assert.True(chop.IsInitialized);
        Check.Close(0m, chop.Value);
    }

    [Fact]
    public void A_sideways_market_is_fully_choppy()
    {
        // Ten identical bars, high 11 low 9: each true range is 2, sum 20; range is 2.
        // Ratio 10, log10(10)/log10(10) = 1, so CHOP = 100.
        ChoppinessIndex chop = new(10);
        for (int i = 0; i < 10; i++)
        {
            chop.Update(Make.Bar(11m, 9m, 10m));
        }

        Check.Close(100m, chop.Value);
    }

    [Fact]
    public void A_noisy_trend_lands_between_the_extremes()
    {
        // Bars high i+2, low i, close i+1 for i = 0..9: each true range is 2, sum 20;
        // highest high 11, lowest low 0, range 11. 100 * log10(20/11) / log10(10) = 25.9637...
        ChoppinessIndex chop = new(10);
        for (int i = 0; i < 10; i++)
        {
            chop.Update(Make.Bar(i + 2m, i, i + 1m));
        }

        Check.Close(25.9637m, chop.Value, 0.001m);
    }

    [Fact]
    public void A_market_that_has_not_moved_is_the_choppiest_there_is()
    {
        ChoppinessIndex chop = new(3);
        for (int i = 0; i < 3; i++)
        {
            chop.Update(Make.Bar(5m, 5m, 5m));
        }

        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void A_gap_against_the_previous_close_can_push_it_above_100()
    {
        // Period 10. A close at 101, then ten bars in a 10-11 window.
        // True ranges in the window: first bar max(1, |11-101|, |10-101|) = 91,
        // then nine bars of 1. Sum 100, range 1, ratio 100.
        // 100 * log10(100) / log10(10) = 200. The value is not capped at 100.
        ChoppinessIndex chop = new(10);
        chop.Update(Make.Bar(101m, 101m, 101m));
        for (int i = 0; i < 10; i++)
        {
            chop.Update(Make.Bar(11m, 10m, 10.5m));
        }

        Check.Close(200m, chop.Value, 0.001m);
    }

    [Fact]
    public void A_single_value_cannot_feed_it()
    {
        ChoppinessIndex chop = new();
        Assert.Throws<NotSupportedException>(() => chop.UpdateRaw(10m));
    }

    [Fact]
    public void Reset_forgets_every_bar()
    {
        ChoppinessIndex chop = new(3);
        for (int i = 0; i < 3; i++)
        {
            chop.Update(Make.Bar(11m, 9m, 10m));
        }

        chop.Reset();

        Assert.False(chop.HasInputs);
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);
    }
}
