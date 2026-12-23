using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Williams %R = (HH - close) / (HH - LL) * -100 over period bars.
// 0 when the close is the highest high, -100 at the lowest low.
// A zero range (HH == LL) is reported as the -50 midpoint, mirroring the
// Stochastics convention so that %R = %K - 100 holds there too.
public class WilliamsPercentRTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // period = 3
        // bar   H   L   C    HH  LL   %R
        // 3     11  7   8    12  7    (12-8)/5  * -100 = -80
        // 4     13  10  13   13  7    (13-13)/6 * -100 = 0
        // 5     12  10  10   13  7    (13-10)/6 * -100 = -50
        WilliamsPercentR willr = new(3);
        willr.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        willr.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        Assert.False(willr.IsInitialized);

        willr.Update(Make.Bar(high: 11m, low: 7m, close: 8m));
        Check.Close(-80m, willr.Value);
        Assert.True(willr.IsInitialized);

        willr.Update(Make.Bar(high: 13m, low: 10m, close: 13m));
        Check.Close(0m, willr.Value);

        willr.Update(Make.Bar(high: 12m, low: 10m, close: 10m));
        Check.Close(-50m, willr.Value);
    }

    [Fact]
    public void Flat_window_reads_the_midpoint()
    {
        WilliamsPercentR willr = new(3);
        willr.Update(Make.Bar(high: 10m, low: 10m, close: 10m));
        willr.Update(Make.Bar(high: 10m, low: 10m, close: 10m));
        willr.Update(Make.Bar(high: 10m, low: 10m, close: 10m));
        Check.Close(-50m, willr.Value);
    }

    [Fact]
    public void Mirrors_stochastic_k()
    {
        // %R and %K measure the same position from opposite ends: %R = %K - 100.
        WilliamsPercentR willr = new(3);
        Stochastics stoch = new(3, 1);
        (decimal h, decimal l, decimal c)[] bars =
        [
            (10m, 8m, 9m),
            (12m, 9m, 11m),
            (11m, 7m, 8m),
            (13m, 10m, 12m),
            (12m, 10m, 10m),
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
        WilliamsPercentR willr = new(3);
        willr.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        willr.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        willr.Update(Make.Bar(high: 11m, low: 7m, close: 8m));
        willr.Reset();
        Assert.False(willr.HasInputs);
        Assert.False(willr.IsInitialized);
        Check.Close(0m, willr.Value);
    }
}
