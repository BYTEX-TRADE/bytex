using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Bill Williams' market facilitation index: (high - low) / volume for the bar in hand.
public class MarketFacilitationIndexTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        MarketFacilitationIndex mfi = new();
        (decimal High, decimal Low, decimal Volume, decimal Expected)[] rows =
        [
            (12m, 10m, 100m, 0.02m),
            (11m, 10m, 50m, 0.02m),
            (13m, 10m, 100m, 0.03m),
            (10m, 10m, 100m, 0m),
            (12m, 10m, 0m, 0m),
        ];

        foreach ((decimal high, decimal low, decimal volume, decimal expected) in rows)
        {
            mfi.Update(Make.Bar(high: high, low: low, close: low, volume: volume));
            Assert.Equal(expected, mfi.Value);
            Assert.Equal(high - low, mfi.Range);
            Assert.Equal(volume, mfi.Volume);
            Assert.True(mfi.IsInitialized);
        }
    }

    [Fact]
    public void The_same_range_on_half_the_volume_reads_twice_as_facilitated()
    {
        MarketFacilitationIndex mfi = new();

        mfi.Update(Make.Bar(high: 12m, low: 10m, close: 11m, volume: 200m));
        decimal busy = mfi.Value;
        mfi.Update(Make.Bar(high: 12m, low: 10m, close: 11m, volume: 100m));

        Assert.Equal(busy * 2m, mfi.Value);
    }

    [Fact]
    public void Inputs_without_range_or_volume_are_refused()
    {
        MarketFacilitationIndex mfi = new();

        Assert.Throws<NotSupportedException>(() => mfi.UpdateRaw(10m));
        Assert.Throws<NotSupportedException>(() => mfi.Update(Make.Quote(bid: 9m, ask: 11m)));
        Assert.Throws<NotSupportedException>(() => mfi.Update(Make.Trade(price: 10m, size: 5m)));
        Assert.False(mfi.HasInputs);
    }

    [Fact]
    public void Reset_clears_the_last_bar()
    {
        MarketFacilitationIndex mfi = new();
        mfi.Update(Make.Bar(high: 12m, low: 10m, close: 11m, volume: 100m));

        mfi.Reset();

        Assert.False(mfi.HasInputs);
        Assert.False(mfi.IsInitialized);
        Assert.Equal(0m, mfi.Value);
        Assert.Equal(0m, mfi.Range);
        Assert.Equal(0m, mfi.Volume);
    }
}
