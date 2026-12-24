using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// DeMark's DeMarker: SMA(DeMax) / (SMA(DeMax) + SMA(DeMin)) * 100, where DeMax is the rise in the
// high (else 0) and DeMin is the fall in the low (else 0).
public class DeMarkerTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // (high, low)  (10,9)  (11,9.5)  (10.5,9)  (12,10)  (11,10.5)
        // DeMax                  1         0         1.5      0
        // DeMin                  0         0.5       0        0
        // period 3: after bar 4, sums are 2.5 and 0.5 -> 83.33...; after bar 5, 1.5 and 0.5 -> 75.
        DeMarker dem = new(period: 3);
        (decimal High, decimal Low)[] bars = [(10m, 9m), (11m, 9.5m), (10.5m, 9m), (12m, 10m), (11m, 10.5m)];

        for (int i = 0; i < 3; i++)
        {
            dem.Update(Make.Bar(high: bars[i].High, low: bars[i].Low, close: bars[i].Low));
            Assert.False(dem.IsInitialized);
        }

        dem.Update(Make.Bar(high: bars[3].High, low: bars[3].Low, close: bars[3].Low));
        Assert.True(dem.IsInitialized);
        Check.Close(250m / 3m, dem.Value);

        dem.Update(Make.Bar(high: bars[4].High, low: bars[4].Low, close: bars[4].Low));
        Assert.Equal(75m, dem.Value);
    }

    [Fact]
    public void Only_falling_lows_read_zero_and_only_rising_highs_read_one_hundred()
    {
        DeMarker falling = new(period: 2);
        falling.Update(Make.Bar(high: 10m, low: 9m, close: 9m));
        falling.Update(Make.Bar(high: 10m, low: 8m, close: 8m));
        falling.Update(Make.Bar(high: 10m, low: 7m, close: 7m));
        Assert.Equal(0m, falling.Value);

        DeMarker rising = new(period: 2);
        rising.Update(Make.Bar(high: 10m, low: 9m, close: 10m));
        rising.Update(Make.Bar(high: 11m, low: 9m, close: 11m));
        rising.Update(Make.Bar(high: 12m, low: 9m, close: 12m));
        Assert.Equal(100m, rising.Value);
    }

    [Fact]
    public void A_window_with_no_expansion_reads_the_neutral_midpoint()
    {
        DeMarker dem = new(period: 2);
        dem.Update(Make.Bar(high: 10m, low: 9m, close: 9.5m));
        dem.Update(Make.Bar(high: 10m, low: 9m, close: 9.5m));
        dem.Update(Make.Bar(high: 10m, low: 9m, close: 9.5m));

        Assert.True(dem.IsInitialized);
        Assert.Equal(50m, dem.Value);
    }

    [Fact]
    public void Inputs_without_a_bar_range_are_refused()
    {
        DeMarker dem = new();

        Assert.Throws<NotSupportedException>(() => dem.UpdateRaw(10m));
        Assert.Throws<NotSupportedException>(() => dem.Update(Make.Quote(bid: 9m, ask: 11m)));
        Assert.Throws<NotSupportedException>(() => dem.Update(Make.Trade(price: 10m, size: 5m)));
        Assert.False(dem.HasInputs);
    }

    [Fact]
    public void Reset_forgets_the_reference_bar()
    {
        DeMarker dem = new(period: 1);
        dem.Update(Make.Bar(high: 10m, low: 9m, close: 10m));
        dem.Update(Make.Bar(high: 11m, low: 9m, close: 11m));
        Assert.Equal(100m, dem.Value);

        dem.Reset();
        Assert.False(dem.HasInputs);
        Assert.False(dem.IsInitialized);
        Assert.Equal(0m, dem.Value);

        // The first bar after a reset only sets the reference, however far it is from the old one.
        dem.Update(Make.Bar(high: 100m, low: 99m, close: 100m));
        Assert.False(dem.IsInitialized);
    }
}
