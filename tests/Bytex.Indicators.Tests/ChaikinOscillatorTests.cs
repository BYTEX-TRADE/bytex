using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

public class ChaikinOscillatorTests
{
    [Theory]
    [InlineData(0, 10)]
    [InlineData(3, 0)]
    [InlineData(-1, 10)]
    public void Rejects_periods_below_one(int fast, int slow)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChaikinOscillator(fast, slow));
    }

    [Theory]
    [InlineData(10, 10)]
    [InlineData(12, 5)]
    public void Rejects_fast_period_not_less_than_slow(int fast, int slow)
    {
        Assert.Throws<ArgumentException>(() => new ChaikinOscillator(fast, slow));
    }

    [Fact]
    public void Rejects_inverted_bar_and_negative_volume()
    {
        ChaikinOscillator adosc = new(1, 2);
        Assert.Throws<ArgumentException>(() => adosc.Update(high: 90m, low: 100m, close: 95m, volume: 100m));
        Assert.Throws<ArgumentException>(() => adosc.Update(high: 100m, low: 90m, close: 95m, volume: -1m));
    }

    [Fact]
    public void Computes_exact_hand_calculated_adl_and_oscillator()
    {
        // fast=1 (EMA=ADL), slow=2 (alpha=2/3).
        ChaikinOscillator adosc = new(fastPeriod: 1, slowPeriod: 2);

        // Bar 1: close at high => mfm = +1, adl = +100, fast = 100, slow = 100 => value = 0.
        adosc.Update(high: 110m, low: 100m, close: 110m, volume: 100m);
        Assert.True(adosc.HasInputs);
        Assert.False(adosc.IsInitialized);
        Assert.Equal(100m, adosc.AccumulationDistribution);
        Assert.Equal(0m, adosc.Value);

        // Bar 2: close at low => mfm = -1, adl = 100 - 150 = -50.
        // fast = -50, slow = (2/3)*(-50) + (1/3)*100 = 0 => value = -50.
        adosc.Update(high: 110m, low: 100m, close: 100m, volume: 150m);
        Assert.True(adosc.IsInitialized);
        Assert.Equal(-50m, adosc.AccumulationDistribution);
        Check.Close(-50m, adosc.Value);
    }

    [Fact]
    public void Flat_bar_and_zero_volume_leave_adl_unchanged()
    {
        ChaikinOscillator adosc = new(fastPeriod: 1, slowPeriod: 2);
        adosc.Update(110m, 100m, 110m, 50m); // adl = 50
        adosc.UpdateRaw(105m);               // flat, vol=0 -> mfm=0, adl stays 50
        Assert.True(adosc.IsInitialized);
        Assert.Equal(50m, adosc.AccumulationDistribution);
        Assert.Equal(0m, adosc.Value);
    }

    [Fact]
    public void Factory_creates_chaikin_oscillator_with_defaults_and_custom_periods()
    {
        BuiltinIndicatorFactory factory = new();

        ChaikinOscillator def = Assert.IsType<ChaikinOscillator>(
            factory.Create("ADOSC", new Dictionary<string, string>()));
        Assert.Equal("ADOSC(3,10)", def.Name);
        Assert.Equal(3, def.FastPeriod);
        Assert.Equal(10, def.SlowPeriod);

        ChaikinOscillator custom = Assert.IsType<ChaikinOscillator>(
            factory.Create("adosc", new Dictionary<string, string> { ["fast"] = "2", ["slow"] = "5" }));
        Assert.Equal("ADOSC(2,5)", custom.Name);
        Assert.Equal(2, custom.FastPeriod);
        Assert.Equal(5, custom.SlowPeriod);
    }

    [Fact]
    public void Reset_clears_state_and_replays_identically()
    {
        ChaikinOscillator adosc = new(2, 4);
        adosc.Update(110m, 100m, 108m, 100m);
        adosc.Update(112m, 102m, 104m, 200m);
        adosc.Update(115m, 105m, 114m, 150m);
        adosc.Update(114m, 106m, 107m, 80m);
        decimal beforeVal = adosc.Value;
        decimal beforeAdl = adosc.AccumulationDistribution;

        adosc.Reset();
        Assert.False(adosc.HasInputs);
        Assert.False(adosc.IsInitialized);
        Assert.Equal(0m, adosc.Value);
        Assert.Equal(0m, adosc.AccumulationDistribution);

        adosc.Update(110m, 100m, 108m, 100m);
        adosc.Update(112m, 102m, 104m, 200m);
        adosc.Update(115m, 105m, 114m, 150m);
        adosc.Update(114m, 106m, 107m, 80m);
        Assert.Equal(beforeVal, adosc.Value);
        Assert.Equal(beforeAdl, adosc.AccumulationDistribution);
    }
}
