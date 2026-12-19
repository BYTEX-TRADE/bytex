using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

public class NormalizedAverageTrueRangeTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(-7)]
    public void Rejects_period_below_one(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new NormalizedAverageTrueRange(period));
    }

    [Fact]
    public void Computes_exact_percentage_atr_values()
    {
        // Bar 1: H=110, L=90, C=100 -> TR=20, ATR=20, NATR=20%
        // Bar 2: H=106, L=98, C=100 -> TR=8, ATR=(20+8)/2=14, NATR=14%
        NormalizedAverageTrueRange natr = new(period: 2);
        natr.Update(110m, 90m, 100m);
        Assert.True(natr.HasInputs);
        Assert.False(natr.IsInitialized);
        Assert.Equal(20m, natr.Value);

        natr.Update(106m, 98m, 100m);
        Assert.True(natr.IsInitialized);
        Assert.Equal(14m, natr.Value);

        // Bar 3: gap up H=210, L=190, C=200 -> TR=max(20, 110, 90)=110
        // ATR=(14*1+110)/2=62, NATR=62/200*100=31%
        natr.Update(210m, 190m, 200m);
        Check.Close(31m, natr.Value);
    }

    [Fact]
    public void Zero_close_returns_zero_without_division_by_zero()
    {
        NormalizedAverageTrueRange natr = new(period: 1);
        natr.Update(10m, 0m, 0m);
        Assert.True(natr.IsInitialized);
        Assert.Equal(0m, natr.Value);
    }

    [Fact]
    public void Factory_creates_natr_with_defaults_and_custom_period()
    {
        BuiltinIndicatorFactory factory = new();

        NormalizedAverageTrueRange def = Assert.IsType<NormalizedAverageTrueRange>(
            factory.Create("NATR", new Dictionary<string, string>()));
        Assert.Equal("NATR(14)", def.Name);
        Assert.Equal(14, def.Period);

        NormalizedAverageTrueRange custom = Assert.IsType<NormalizedAverageTrueRange>(
            factory.Create("natr", new Dictionary<string, string> { ["period"] = "7" }));
        Assert.Equal("NATR(7)", custom.Name);
        Assert.Equal(7, custom.Period);
    }

    [Fact]
    public void Reset_clears_state_and_replays_identically()
    {
        NormalizedAverageTrueRange natr = new(period: 2);
        natr.Update(110m, 90m, 100m);
        natr.Update(106m, 98m, 100m);
        natr.Update(210m, 190m, 200m);
        decimal before = natr.Value;

        natr.Reset();
        Assert.False(natr.HasInputs);
        Assert.False(natr.IsInitialized);
        Assert.Equal(0m, natr.Value);

        natr.Update(110m, 90m, 100m);
        natr.Update(106m, 98m, 100m);
        natr.Update(210m, 190m, 200m);
        Assert.True(natr.IsInitialized);
        Assert.Equal(before, natr.Value);
    }
}
