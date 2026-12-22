using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Williams %R: %R = (HH - close) / (HH - LL) * -100 over period bars.
// Bounded in [-100, 0]; a zero range (HH == LL) is reported as the -50 midpoint.
public class WilliamsPercentRTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // period = 3
        // bar   H   L   C    HH  LL   %R
        // 1     10  8   9    10  8    (10-9)/2 * -100   = -50
        // 2     12  9   11   12  8    (12-11)/4 * -100  = -25
        // 3     11  7   8    12  7    (12-8)/5 * -100   = -80
        // 4     13  10  13   13  7    (13-13)/6 * -100  = 0
        // 5     12  10  10   13  7    (13-10)/6 * -100  = -50
        WilliamsPercentR wr = new(3);

        wr.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        Assert.False(wr.IsInitialized);
        Check.Close(-50m, wr.Value);

        wr.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        Assert.False(wr.IsInitialized);
        Check.Close(-25m, wr.Value);

        wr.Update(Make.Bar(high: 11m, low: 7m, close: 8m));
        Assert.True(wr.IsInitialized);
        Check.Close(-80m, wr.Value);

        wr.Update(Make.Bar(high: 13m, low: 10m, close: 13m));
        Check.Close(0m, wr.Value);

        wr.Update(Make.Bar(high: 12m, low: 10m, close: 10m));
        Check.Close(-50m, wr.Value);
    }

    [Fact]
    public void Close_on_high_gives_zero_close_on_low_gives_minus_100_and_flat_window_gives_minus_50()
    {
        WilliamsPercentR wr = new(2);

        wr.Update(Make.Bar(high: 100m, low: 90m, close: 100m));
        Check.Close(0m, wr.Value);

        wr.Update(Make.Bar(high: 100m, low: 90m, close: 90m));
        Check.Close(-100m, wr.Value);

        WilliamsPercentR flat = new(2);
        flat.UpdateRaw(42m);
        flat.UpdateRaw(42m);
        Assert.True(flat.IsInitialized);
        Check.Close(-50m, flat.Value);
    }

    [Fact]
    public void Constructor_rejects_non_positive_period()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new WilliamsPercentR(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new WilliamsPercentR(-5));
    }

    [Fact]
    public void Reset_clears_state_and_replays_identically()
    {
        WilliamsPercentR wr = new(3);
        wr.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        wr.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        wr.Update(Make.Bar(high: 11m, low: 7m, close: 8m));
        decimal first = wr.Value;

        wr.Reset();
        Assert.False(wr.HasInputs);
        Assert.False(wr.IsInitialized);
        Assert.Equal(0m, wr.Value);

        wr.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        wr.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        wr.Update(Make.Bar(high: 11m, low: 7m, close: 8m));
        Assert.True(wr.IsInitialized);
        Check.Close(first, wr.Value);
    }
}
