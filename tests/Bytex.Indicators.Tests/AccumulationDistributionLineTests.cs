using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Chaikin's accumulation/distribution line: each bar adds volume times
// ((close - low) - (high - close)) / (high - low) to a running total.
public class AccumulationDistributionLineTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // high  12    12    10    10    10
        // low   10    10    10     8     8
        // close 12    10    10     9     8
        // vol   100   200   300   400   50
        // mult  +1    -1     0     0    -1
        // ADL   100   -100  -100  -100  -150
        AccumulationDistributionLine adl = new();
        (decimal High, decimal Low, decimal Close, decimal Volume, decimal Multiplier, decimal Expected)[] rows =
        [
            (12m, 10m, 12m, 100m, 1m, 100m),
            (12m, 10m, 10m, 200m, -1m, -100m),
            (10m, 10m, 10m, 300m, 0m, -100m),
            (10m, 8m, 9m, 400m, 0m, -100m),
            (10m, 8m, 8m, 50m, -1m, -150m),
        ];

        foreach ((decimal high, decimal low, decimal close, decimal volume, decimal multiplier, decimal expected) in rows)
        {
            adl.Update(Make.Bar(high: high, low: low, close: close, volume: volume));
            Assert.Equal(multiplier, adl.Multiplier);
            Assert.Equal(expected, adl.Value);
        }
    }

    [Fact]
    public void A_close_three_quarters_up_the_range_adds_half_the_volume()
    {
        AccumulationDistributionLine adl = new();

        adl.Update(Make.Bar(high: 14m, low: 10m, close: 13m, volume: 80m));

        Assert.Equal(0.5m, adl.Multiplier);
        Assert.Equal(40m, adl.Value);
        Assert.True(adl.HasInputs);
        Assert.True(adl.IsInitialized);
    }

    [Fact]
    public void Inputs_without_range_or_volume_are_refused()
    {
        AccumulationDistributionLine adl = new();

        Assert.Throws<NotSupportedException>(() => adl.UpdateRaw(10m));
        Assert.Throws<NotSupportedException>(() => adl.Update(Make.Quote(bid: 9m, ask: 11m)));
        Assert.Throws<NotSupportedException>(() => adl.Update(Make.Trade(price: 10m, size: 5m)));
        Assert.False(adl.HasInputs);
    }

    [Fact]
    public void Reset_returns_the_running_total_to_zero()
    {
        AccumulationDistributionLine adl = new();
        adl.Update(Make.Bar(high: 12m, low: 10m, close: 12m, volume: 100m));

        adl.Reset();

        Assert.False(adl.HasInputs);
        Assert.False(adl.IsInitialized);
        Assert.Equal(0m, adl.Value);
        Assert.Equal(0m, adl.Multiplier);
    }
}
