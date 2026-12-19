using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Williams %R = -100 * (HH - C) / (HH - LL) over the last N bars. Expected values below are
// computed by hand from that formula, not read off the implementation.
public class WilliamsPercentRTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // N = 3. Bars (H, L, C):
        // (10, 8, 9): window not full yet
        // (12, 9, 11)
        // (11, 7, 8): HH=12, LL=7, range=5 -> -100*(12-8)/5 = -80
        // (13, 10, 13): window (12,9,11),(11,7,8),(13,10,13): HH=13, LL=7, range=6 -> -100*0/6 = 0
        // (12, 11, 11): HH=13, LL=7, range=6 -> -100*(13-11)/6 = -33.333...
        WilliamsPercentR willr = new(3);
        willr.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        Assert.False(willr.IsInitialized);
        willr.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        Assert.False(willr.IsInitialized);
        willr.Update(Make.Bar(high: 11m, low: 7m, close: 8m));
        Assert.True(willr.IsInitialized);
        Assert.Equal(-80m, willr.Value);
        willr.Update(Make.Bar(high: 13m, low: 10m, close: 13m));
        Assert.Equal(0m, willr.Value);
        willr.Update(Make.Bar(high: 12m, low: 11m, close: 11m));
        Check.Close(-100m / 3m, willr.Value);
    }

    [Fact]
    public void Flat_window_reads_minus_fifty()
    {
        WilliamsPercentR willr = new(3);
        for (int i = 0; i < 3; i++)
        {
            willr.Update(Make.Bar(high: 5m, low: 5m, close: 5m));
        }

        Assert.Equal(-50m, willr.Value);
    }

    [Fact]
    public void Close_at_low_reads_minus_one_hundred()
    {
        WilliamsPercentR willr = new(2);
        willr.Update(Make.Bar(high: 10m, low: 5m, close: 7m));
        willr.Update(Make.Bar(high: 9m, low: 6m, close: 5m));
        // HH=10, LL=5, close=5 -> -100*(10-5)/5 = -100
        Assert.Equal(-100m, willr.Value);
    }

    [Fact]
    public void Equals_stochastic_k_minus_one_hundred_on_the_same_window()
    {
        WilliamsPercentR willr = new(4);
        Stochastics stoch = new(4, 1);
        (decimal H, decimal L, decimal C)[] bars =
        [
            (10m, 8m, 9m), (12m, 9m, 11m), (11m, 7m, 8m), (13m, 10m, 12m), (12m, 11m, 11m), (14m, 12m, 13m),
        ];
        foreach ((decimal h, decimal l, decimal c) in bars)
        {
            willr.Update(Make.Bar(high: h, low: l, close: c));
            stoch.Update(Make.Bar(high: h, low: l, close: c));
            if (willr.IsInitialized)
            {
                Check.Close(stoch.ValueK - 100m, willr.Value);
            }
        }
    }

    [Fact]
    public void Reset_clears_state()
    {
        WilliamsPercentR willr = new(2);
        willr.Update(Make.Bar(high: 10m, low: 5m, close: 9m));
        willr.Update(Make.Bar(high: 10m, low: 5m, close: 9m));
        Assert.True(willr.IsInitialized);
        willr.Reset();
        Assert.False(willr.IsInitialized);
        Assert.False(willr.HasInputs);
        Assert.Equal(0m, willr.Value);
    }

    [Fact]
    public void Period_below_one_throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new WilliamsPercentR(0));
    }
}
