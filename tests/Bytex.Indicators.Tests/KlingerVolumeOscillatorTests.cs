using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Klinger's volume force: trend is +1 when high + low + close rises and -1 otherwise. The accumulated range adds
// the current range while the trend holds, and restarts from the previous plus current range when it flips.
// Volume force = volume * |2 * (range / accumulated range) - 1| * trend * 100, and the oscillator is
// EMA(fast) - EMA(slow) of that force with an EMA(signal) signal line.
public class KlingerVolumeOscillatorTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // fast 2, slow 3, signal 2; volume 10 on every bar after the seed.
        // H     L     C     sum   trend  range  accumulated  volume force
        // 10    9     9.5   28.5  seed   1      1            -
        // 12    9     11    32    +      3      1 + 3 = 4    10 * |2*3/4 - 1| * 100 = 500
        // 13    10    12    35    +      3      4 + 3 = 7    10 * |2*3/7 - 1| * 100 = 1000/7
        // 12    9     10    31    -      3      3 + 3 = 6    -10 * |2*3/6 - 1| * 100 = 0
        // 11    9.5   10    30.5  -      1.5    6 + 1.5      -10 * |2*1.5/7.5 - 1| * 100 = -600
        // EMA(2) of force: 500, 5500/21, 5500/63, -70100/189. EMA(3): 500, 2250/7, 1125/7, -3075/14.
        KlingerVolumeOscillator kvo = new(2, 3, 2);
        kvo.Update(Make.Bar(high: 10m, low: 9m, close: 9.5m, volume: 10m));
        Assert.True(kvo.HasInputs);
        Assert.False(kvo.IsInitialized);

        (decimal High, decimal Low, decimal Close, decimal Force, decimal Value, decimal Signal)[] rows =
        [
            (12m, 9m, 11m, 500m, 0m, 0m),
            (13m, 10m, 12m, 1000m / 7m, -1250m / 21m, -2500m / 63m),
            (12m, 9m, 10m, 0m, -4625m / 63m, -11750m / 189m),
            (11m, 9.5m, 10m, -600m, -57175m / 378m, -22975m / 189m),
        ];

        foreach ((decimal high, decimal low, decimal close, decimal force, decimal value, decimal signal) in rows)
        {
            kvo.Update(Make.Bar(high, low, close, volume: 10m));
            Check.Close(force, kvo.VolumeForce, because: "volume force");
            Check.Close(value, kvo.Value, because: "oscillator");
            Check.Close(signal, kvo.Signal, because: "signal");
            Check.Close(value - signal, kvo.Histogram, because: "histogram");
        }

        Assert.True(kvo.IsInitialized);
    }

    [Fact]
    public void A_flat_series_has_no_volume_force()
    {
        KlingerVolumeOscillator kvo = new(2, 3, 2);
        for (int i = 0; i < 6; i++)
        {
            kvo.Update(Make.Bar(high: 10m, low: 10m, close: 10m, volume: 100m));
        }

        Assert.Equal((0m, 0m, 0m), (kvo.VolumeForce, kvo.Value, kvo.Signal));
        Assert.True(kvo.IsInitialized);
    }

    [Fact]
    public void It_refuses_inputs_without_range_and_volume()
    {
        KlingerVolumeOscillator kvo = new();
        Assert.Throws<NotSupportedException>(() => kvo.UpdateRaw(10m));
        Assert.Throws<NotSupportedException>(() => kvo.Update(Make.Quote(bid: 9m, ask: 11m)));
        Assert.Throws<NotSupportedException>(() => kvo.Update(Make.Trade(price: 10m)));
    }

    [Theory]
    [InlineData(0, 55, 13)]
    [InlineData(34, 0, 13)]
    [InlineData(34, 55, 0)]
    public void A_period_below_one_is_rejected(int fast, int slow, int signal)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new KlingerVolumeOscillator(fast, slow, signal));
    }

    [Fact]
    public void Reset_forgets_the_previous_bar()
    {
        KlingerVolumeOscillator kvo = new(2, 3, 2);
        kvo.Update(Make.Bar(high: 10m, low: 9m, close: 9.5m, volume: 10m));
        kvo.Update(Make.Bar(high: 12m, low: 9m, close: 11m, volume: 10m));
        Assert.Equal(500m, kvo.VolumeForce);

        kvo.Reset();

        Assert.False(kvo.HasInputs);
        Assert.False(kvo.IsInitialized);
        Assert.Equal((0m, 0m, 0m), (kvo.VolumeForce, kvo.Value, kvo.Signal));

        // The same two bars after a reset reproduce the same force, so nothing of the first run survives.
        kvo.Update(Make.Bar(high: 10m, low: 9m, close: 9.5m, volume: 10m));
        kvo.Update(Make.Bar(high: 12m, low: 9m, close: 11m, volume: 10m));
        Assert.Equal(500m, kvo.VolumeForce);
    }
}
