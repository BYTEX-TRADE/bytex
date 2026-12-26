using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;
using Xunit;

namespace Bytex.Indicators.Tests;

public sealed class WilliamsPercentRTests
{
    [Fact]
    public void Hand_computed_reference_values()
    {
        // Period 3. Expected values computed by hand from
        // %R = -100 * (HH - close) / (HH - LL), independently of the code:
        // bar 3: HH=12, LL=7, close=8  -> -100 * 4 / 5 = -80
        // bar 4: HH=13, LL=7, close=13 -> -100 * 0 / 6 = 0
        // bar 5: HH=13, LL=7, close=10 -> -100 * 3 / 6 = -50
        var willr = new WilliamsPercentR(3);

        willr.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        willr.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        Assert.False(willr.IsInitialized);

        willr.Update(Make.Bar(high: 11m, low: 7m, close: 8m));
        Assert.True(willr.IsInitialized);
        Check.Close(-80m, willr.Value, 0.0000001m, "bar 3");

        willr.Update(Make.Bar(high: 13m, low: 10m, close: 13m));
        Check.Close(0m, willr.Value, 0.0000001m, "bar 4");

        willr.Update(Make.Bar(high: 12m, low: 10m, close: 10m));
        Check.Close(-50m, willr.Value, 0.0000001m, "bar 5");
    }

    [Fact]
    public void Flat_window_reads_minus_fifty()
    {
        var willr = new WilliamsPercentR(3);
        for (int i = 0; i < 3; i++)
        {
            willr.Update(Make.Bar(high: 100m, low: 100m, close: 100m));
        }

        Assert.True(willr.IsInitialized);
        Check.Close(-50m, willr.Value, 0.0000001m, "flat");
    }

    [Fact]
    public void Invalid_period_throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new WilliamsPercentR(0));
    }

    [Fact]
    public void Reset_clears_state()
    {
        var willr = new WilliamsPercentR(2);
        willr.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        willr.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        Assert.True(willr.IsInitialized);

        willr.Reset();
        Assert.False(willr.IsInitialized);
        Assert.Equal(0m, willr.Value);
    }

    [Fact]
    public void Factory_creates_willr_by_name()
    {
        var indicator = new BuiltinIndicatorFactory().Create("WILLR", new Dictionary<string, string> { ["period"] = "14" });
        Assert.IsType<WilliamsPercentR>(indicator);
    }
}
