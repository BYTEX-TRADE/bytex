using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// AO = SMA(fast) - SMA(slow) of median price (H+L)/2; defaults 5/34.
public class AwesomeOscillatorTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // fast=2, slow=4; medians 1,2,3,4,5
        // bar4: SMA2=(3+4)/2=3.5, SMA4=(1+2+3+4)/4=2.5, AO=1
        // bar5: SMA2=(4+5)/2=4.5, SMA4=(2+3+4+5)/4=3.5, AO=1
        AwesomeOscillator ao = new(2, 4);
        for (int i = 1; i <= 3; i++)
        {
            ao.Update(Make.Bar(high: i + 0.5m, low: i - 0.5m, close: i));
            Assert.False(ao.IsInitialized);
        }

        ao.Update(Make.Bar(high: 4.5m, low: 3.5m, close: 4m));
        Assert.True(ao.IsInitialized);
        Assert.Equal(1m, ao.Value);

        ao.Update(Make.Bar(high: 5.5m, low: 4.5m, close: 5m));
        Assert.Equal(1m, ao.Value);
    }

    [Fact]
    public void A_constant_series_gives_zero()
    {
        AwesomeOscillator ao = new();
        for (int i = 0; i < 40; i++)
        {
            ao.UpdateRaw(10m);
        }

        Assert.True(ao.IsInitialized);
        Assert.Equal(0m, ao.Value);
    }

    [Fact]
    public void Reset_clears_state()
    {
        AwesomeOscillator ao = new(2, 4);
        for (int i = 1; i <= 5; i++)
        {
            ao.UpdateRaw(i);
        }

        ao.Reset();
        Assert.False(ao.HasInputs);
        Assert.False(ao.IsInitialized);
        Assert.Equal(0m, ao.Value);
    }
}
