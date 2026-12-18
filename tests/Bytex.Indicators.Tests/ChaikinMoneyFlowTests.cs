using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Chaikin money flow: multiplier = ((close-low) - (high-close)) / (high-low),
// value = sum(multiplier * volume) / sum(volume) over the window.
// Expected values are hand-derived from that definition.
public class ChaikinMoneyFlowTests
{
    [Fact]
    public void Values_match_a_hand_computed_window()
    {
        // Period 3: multipliers +1, -1, 0 with volumes 100, 100, 200 -> 0/400 = 0.
        // Next bar (+1, volume 300) slides the window: (-100 + 0 + 300) / 600 = 1/3.
        ChaikinMoneyFlow cmf = new(3);
        cmf.Update(Make.Bar(high: 10m, low: 0m, close: 10m, volume: 100m));
        Assert.False(cmf.IsInitialized);
        cmf.Update(Make.Bar(high: 10m, low: 0m, close: 0m, volume: 100m));
        Assert.False(cmf.IsInitialized);
        cmf.Update(Make.Bar(high: 10m, low: 0m, close: 5m, volume: 200m));
        Assert.True(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);
        cmf.Update(Make.Bar(high: 10m, low: 0m, close: 10m, volume: 300m));
        Assert.Equal(1m / 3m, cmf.Value);
    }

    [Fact]
    public void Flat_bar_is_neutral_not_a_division_by_zero()
    {
        ChaikinMoneyFlow cmf = new(1);
        cmf.Update(Make.Bar(high: 5m, low: 5m, close: 5m, volume: 100m));
        Assert.True(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);
    }

    [Fact]
    public void Zero_volume_window_is_not_initialized()
    {
        ChaikinMoneyFlow cmf = new(2);
        cmf.Update(Make.Bar(high: 10m, low: 0m, close: 10m, volume: 0m));
        cmf.Update(Make.Bar(high: 10m, low: 0m, close: 10m, volume: 0m));
        Assert.False(cmf.IsInitialized);
    }

    [Fact]
    public void Bounds_are_plus_and_minus_one()
    {
        ChaikinMoneyFlow up = new(2);
        up.Update(Make.Bar(high: 10m, low: 0m, close: 10m, volume: 10m));
        up.Update(Make.Bar(high: 12m, low: 2m, close: 12m, volume: 30m));
        Assert.Equal(1m, up.Value);

        ChaikinMoneyFlow down = new(2);
        down.Update(Make.Bar(high: 10m, low: 0m, close: 0m, volume: 10m));
        down.Update(Make.Bar(high: 12m, low: 2m, close: 2m, volume: 30m));
        Assert.Equal(-1m, down.Value);
    }

    [Fact]
    public void Reset_clears_the_window()
    {
        ChaikinMoneyFlow cmf = new(1);
        cmf.Update(Make.Bar(high: 10m, low: 0m, close: 10m, volume: 100m));
        Assert.Equal(1m, cmf.Value);
        cmf.Reset();
        Assert.False(cmf.HasInputs);
        Assert.False(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);
    }

    [Fact]
    public void Refuses_inputs_it_cannot_measure()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChaikinMoneyFlow(0));
        ChaikinMoneyFlow cmf = new(3);
        Assert.Throws<NotSupportedException>(() => cmf.UpdateRaw(1m));
    }

    [Fact]
    public void Factory_creates_it_by_name()
    {
        BuiltinIndicatorFactory factory = new();
        Assert.Contains("CMF", factory.Names);
        Assert.IsType<ChaikinMoneyFlow>(factory.Create("CMF", new Dictionary<string, string> { ["period"] = "5" }));
    }
}
