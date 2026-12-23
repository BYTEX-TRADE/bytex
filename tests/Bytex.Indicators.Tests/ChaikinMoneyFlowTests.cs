using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Hand-computed, period 3. Multiplier = ((C-L)-(H-C))/(H-L), flow = multiplier*volume.
// (H,L,C,V) = (10,8,9,100):  mult 0            -> flow 0
//             (12,9,11,200): mult (2-1)/3=1/3  -> flow 200/3
//             (11,7,8,300):  mult (1-3)/4=-1/2 -> flow -150
// CMF = (0 + 200/3 - 150) / 600 = -250/1800 = -0.138888...
// Next (13,10,13,400): mult 1 -> flow 400; window drops bar 1:
// CMF = (200/3 - 150 + 400) / 900 = 950/2700 = 0.351851...
public class ChaikinMoneyFlowTests
{
    [Fact]
    public void Values_match_hand_computed_table()
    {
        ChaikinMoneyFlow cmf = new(3);
        cmf.Update(Make.Bar(high: 10m, low: 8m, close: 9m, volume: 100m));
        cmf.Update(Make.Bar(high: 12m, low: 9m, close: 11m, volume: 200m));
        Assert.False(cmf.IsInitialized);
        cmf.Update(Make.Bar(high: 11m, low: 7m, close: 8m, volume: 300m));
        Assert.True(cmf.IsInitialized);
        Check.Close(-250m / 1800m, cmf.Value, 0.0000000001m);
        cmf.Update(Make.Bar(high: 13m, low: 10m, close: 13m, volume: 400m));
        Check.Close(950m / 2700m, cmf.Value, 0.0000000001m);
    }

    [Fact]
    public void Closes_on_highs_read_plus_one_and_on_lows_minus_one()
    {
        ChaikinMoneyFlow up = new(2);
        up.Update(Make.Bar(high: 10m, low: 8m, close: 10m, volume: 5m));
        up.Update(Make.Bar(high: 12m, low: 9m, close: 12m, volume: 7m));
        Assert.Equal(1m, up.Value);

        ChaikinMoneyFlow down = new(2);
        down.Update(Make.Bar(high: 10m, low: 8m, close: 8m, volume: 5m));
        down.Update(Make.Bar(high: 12m, low: 9m, close: 9m, volume: 7m));
        Assert.Equal(-1m, down.Value);
    }

    [Fact]
    public void Flat_bars_and_zero_volume_read_zero()
    {
        ChaikinMoneyFlow flat = new(2);
        flat.Update(Make.Bar(high: 100m, low: 100m, close: 100m, volume: 10m));
        flat.Update(Make.Bar(high: 100m, low: 100m, close: 100m, volume: 10m));
        Assert.Equal(0m, flat.Value);

        ChaikinMoneyFlow noVolume = new(2);
        noVolume.Update(Make.Bar(high: 10m, low: 8m, close: 10m, volume: 0m));
        noVolume.Update(Make.Bar(high: 10m, low: 8m, close: 10m, volume: 0m));
        Assert.Equal(0m, noVolume.Value);
    }

    [Fact]
    public void It_refuses_what_carries_no_volume()
    {
        ChaikinMoneyFlow cmf = new(3);
        Assert.Throws<NotSupportedException>(() => cmf.Update(Make.Quote(10m, 11m)));
        Assert.Throws<NotSupportedException>(() => cmf.UpdateRaw(10m));
    }

    [Fact]
    public void Period_below_one_rejected_and_reset_forgets()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChaikinMoneyFlow(0));
        ChaikinMoneyFlow cmf = new(3);
        cmf.Update(Make.Bar(high: 10m, low: 8m, close: 10m, volume: 5m));
        cmf.Reset();
        Assert.False(cmf.HasInputs);
        Assert.False(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);
    }

    [Fact]
    public void Factory_builds_it_by_name()
    {
        BuiltinIndicatorFactory factory = new();
        Assert.IsType<ChaikinMoneyFlow>(factory.Create("CMF", new Dictionary<string, string>()));
        Assert.Equal("CMF(21)", factory.Create("cmf", new Dictionary<string, string> { ["period"] = "21" }).Name);
    }
}
