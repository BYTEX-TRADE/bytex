namespace Bytex.Indicators.Tests;

// Williams %R = (HH - close) / (HH - LL) * -100 over the trailing window.
// Hand-computed: period 3, bars (H,L,C): (10,8,9) (12,9,11) (11,9,10)
// window HH=12 LL=8 close=10 -> (12-10)/4 * -100 = -50.
// Next bar (13,10,13): HH=13 LL=9 close=13 -> 0. Next (12,10,10): window HH=13 LL=9 close=10 -> (13-10)/4 * -100 = -75.
public class WilliamsPercentRTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        WilliamsPercentR willr = new(3);
        willr.Update(10m, 8m, 9m);
        Assert.False(willr.IsInitialized);
        willr.Update(12m, 9m, 11m);
        willr.Update(11m, 9m, 10m);
        Assert.True(willr.IsInitialized);
        Assert.Equal(-50m, willr.Value);
        willr.Update(13m, 10m, 13m);
        Assert.Equal(0m, willr.Value);
        willr.Update(12m, 10m, 10m);
        Assert.Equal(-75m, willr.Value);
    }

    [Fact]
    public void Flat_window_reads_mid_range_and_reset_clears()
    {
        WilliamsPercentR willr = new(2);
        willr.Update(5m, 5m, 5m);
        willr.Update(5m, 5m, 5m);
        Assert.Equal(-50m, willr.Value);
        willr.Reset();
        Assert.False(willr.IsInitialized);
        Assert.Equal(0m, willr.Value);
    }

    [Fact]
    public void Factory_creates_it_by_name()
    {
        var indicator = new BuiltinIndicatorFactory().Create("WILLR", new Dictionary<string, string> { ["period"] = "5" });
        Assert.Equal("WILLR(5)", indicator.Name);
    }
}
