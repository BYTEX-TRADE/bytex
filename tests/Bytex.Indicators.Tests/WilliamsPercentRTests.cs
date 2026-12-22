using Bytex.Indicators;
using Xunit;

namespace Bytex.Indicators.Tests;

public class WilliamsPercentRTests
{
    [Fact]
    public void ComputesKnownValuesAndResets()
    {
        var wr = new WilliamsPercentR(3);
        Assert.False(wr.IsInitialized);

        // Bar 1: H=10, L=8, C=9 -> highest=10, lowest=8, %R = (10-9)/(10-8)*-100 = -50
        wr.Update(10m, 8m, 9m);
        Assert.Equal(-50m, wr.Value);
        Assert.False(wr.IsInitialized);

        // Bar 2: H=12, L=9, C=12 -> highest=12, lowest=8, %R = (12-12)/(12-8)*-100 = 0
        wr.Update(12m, 9m, 12m);
        Assert.Equal(0m, wr.Value);
        Assert.False(wr.IsInitialized);

        // Bar 3: H=11, L=7, C=7 -> highest=12, lowest=7, %R = (12-7)/(12-7)*-100 = -100
        wr.Update(11m, 7m, 7m);
        Assert.Equal(-100m, wr.Value);
        Assert.True(wr.IsInitialized);

        // Flat range edge case
        wr.Reset();
        Assert.False(wr.IsInitialized);
        wr.Update(5m, 5m, 5m);
        Assert.Equal(0m, wr.Value);
    }
}
