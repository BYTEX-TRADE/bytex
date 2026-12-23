using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Hand-computed: period 3
// bars (H,L,C): (10,8,9) (12,9,11) (11,7,8) -> HH=12 LL=7 %R=(12-8)/5*-100=-80
// next (13,10,13) -> HH=13 LL=7 %R=0 ; next (12,10,10) -> HH=13 LL=7 %R=(13-10)/6*-100=-50
public class WilliamsPercentRTests
{
    [Fact]
    public void Values_match_hand_computed_table()
    {
        WilliamsPercentR w = new(3);
        w.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        w.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        Assert.False(w.IsInitialized);
        w.Update(Make.Bar(high: 11m, low: 7m, close: 8m));
        Assert.True(w.IsInitialized);
        Check.Close(-80m, w.Value);
        w.Update(Make.Bar(high: 13m, low: 10m, close: 13m));
        Check.Close(0m, w.Value);
        w.Update(Make.Bar(high: 12m, low: 10m, close: 10m));
        Check.Close(-50m, w.Value);
    }

    [Fact]
    public void Close_on_low_is_minus_100_and_flat_window_is_midpoint()
    {
        WilliamsPercentR w = new(2);
        w.Update(Make.Bar(high: 10m, low: 5m, close: 7m));
        w.Update(Make.Bar(high: 12m, low: 6m, close: 6m));
        Assert.Equal(-100m, w.Value);
        WilliamsPercentR flat = new(3);
        for (int i = 0; i < 3; i++) { flat.Update(Make.Bar(high: 100m, low: 100m, close: 100m)); }
        Assert.Equal(-50m, flat.Value);
    }

    [Fact]
    public void Period_below_one_rejected_and_reset_forgets()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new WilliamsPercentR(0));
        WilliamsPercentR w = new(3);
        w.Update(Make.Bar(high: 1000m, low: 1m, close: 500m));
        w.Reset();
        Assert.False(w.HasInputs);
        Assert.Equal(0m, w.Value);
    }
}
