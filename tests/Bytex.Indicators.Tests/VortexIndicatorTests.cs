using Xunit;

namespace Bytex.Indicators.Tests;

public sealed class VortexIndicatorTests
{
    [Fact]
    public void RisingBars_PlusViExceedsMinusVi()
    {
        var vortex = new VortexIndicator(period: 3);
        for (var i = 0; i < 6; i++)
        {
            vortex.Update(Make.Bar(high: 102m + i, low: 100m + i, close: 101m + i));
        }

        Assert.True(vortex.IsInitialized);
        Assert.True(vortex.PlusVI > vortex.MinusVI);
    }

    [Fact]
    public void FallingBars_MinusViExceedsPlusVi()
    {
        var vortex = new VortexIndicator(period: 3);
        for (var i = 0; i < 6; i++)
        {
            vortex.Update(Make.Bar(high: 102m - i, low: 100m - i, close: 101m - i));
        }

        Assert.True(vortex.IsInitialized);
        Assert.True(vortex.MinusVI > vortex.PlusVI);
    }

    [Fact]
    public void NotInitializedBeforePeriodBars()
    {
        var vortex = new VortexIndicator(period: 3);
        vortex.Update(Make.Bar(high: 102m, low: 100m, close: 101m));
        vortex.Update(Make.Bar(high: 103m, low: 101m, close: 102m));

        Assert.False(vortex.IsInitialized);
    }

    [Fact]
    public void Reset_ClearsState()
    {
        var vortex = new VortexIndicator(period: 2);
        for (var i = 0; i < 4; i++)
        {
            vortex.Update(Make.Bar(high: 102m + i, low: 100m + i, close: 101m + i));
        }

        vortex.Reset();

        Assert.False(vortex.IsInitialized);
        Assert.Equal(0m, vortex.PlusVI);
        Assert.Equal(0m, vortex.MinusVI);
    }

    [Fact]
    public void InvalidPeriod_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new VortexIndicator(period: 0));
    }
}
