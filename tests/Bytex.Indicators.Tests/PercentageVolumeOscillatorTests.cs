using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Percentage Volume Oscillator (PVO):
//   line = ((EMA(fast, volume) - EMA(slow, volume)) / EMA(slow, volume)) * 100  (0 when slow == 0)
//   signal = EMA(signal, line)
//   histogram = line - signal
public class PercentageVolumeOscillatorTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // fast 1 (alpha 1), slow 3 (alpha 0.5), signal 3 (alpha 0.5)
        // vol      100    300         200
        // fast     100    300         200
        // slow     100    200         200
        // line       0     50           0
        // signal     0     25          12.5
        // hist       0     25         -12.5
        PercentageVolumeOscillator pvo = new(1, 3, 3);
        decimal[] volumes = [100m, 300m, 200m];
        decimal[] expectedLine = [0m, 50m, 0m];
        decimal[] expectedSignal = [0m, 25m, 12.5m];
        decimal[] expectedHist = [0m, 25m, -12.5m];

        for (int i = 0; i < volumes.Length; i++)
        {
            pvo.UpdateRaw(volumes[i]);
            Assert.Equal(expectedLine[i], pvo.Value);
            Assert.Equal(expectedSignal[i], pvo.Signal);
            Assert.Equal(expectedHist[i], pvo.Histogram);
        }
    }

    [Theory]
    [InlineData(12, 26, 9)]
    [InlineData(3, 10, 16)]
    [InlineData(5, 8, 1)]
    public void Values_match_independent_ema_reference_on_a_long_series(int fast, int slow, int signal)
    {
        decimal[] volumes = Series.Closes;
        ExponentialMovingAverage fastEma = new(fast);
        ExponentialMovingAverage slowEma = new(slow);
        ExponentialMovingAverage signalEma = new(signal);
        PercentageVolumeOscillator pvo = new(fast, slow, signal);

        for (int i = 0; i < volumes.Length; i++)
        {
            fastEma.UpdateRaw(volumes[i]);
            slowEma.UpdateRaw(volumes[i]);
            decimal expectedLine = slowEma.Value == 0m ? 0m : (fastEma.Value - slowEma.Value) / slowEma.Value * 100m;
            signalEma.UpdateRaw(expectedLine);

            pvo.UpdateRaw(volumes[i]);
            Check.Close(expectedLine, pvo.Value, because: $"line, index {i}");
            Check.Close(signalEma.Value, pvo.Signal, because: $"signal, index {i}");
            Check.Close(expectedLine - signalEma.Value, pvo.Histogram, because: $"histogram, index {i}");
        }
    }

    [Theory]
    [InlineData(3, 6, 4, 6)]
    [InlineData(2, 4, 9, 9)]
    [InlineData(12, 26, 9, 26)]
    public void It_becomes_initialized_when_the_longest_period_has_been_seen(int fast, int slow, int signal, int expectedInputs)
    {
        PercentageVolumeOscillator pvo = new(fast, slow, signal);

        for (int i = 1; i < expectedInputs; i++)
        {
            pvo.UpdateRaw(100m + i);
            Assert.True(pvo.HasInputs);
            Assert.False(pvo.IsInitialized, $"after {i} inputs");
        }

        pvo.UpdateRaw(200m);
        Assert.True(pvo.IsInitialized);
    }

    [Fact]
    public void Constant_volume_gives_zero_everywhere()
    {
        PercentageVolumeOscillator pvo = new();
        for (int i = 0; i < 60; i++)
        {
            pvo.UpdateRaw(500m);
        }

        Check.Close(0m, pvo.Value);
        Check.Close(0m, pvo.Signal);
        Check.Close(0m, pvo.Histogram);
    }

    [Fact]
    public void Zero_volume_bars_yield_zero_without_throwing()
    {
        PercentageVolumeOscillator pvo = new(3, 6, 3);
        for (int i = 0; i < 10; i++)
        {
            pvo.UpdateRaw(0m);
        }

        Assert.True(pvo.IsInitialized);
        Assert.Equal(0m, pvo.Value);
        Assert.Equal(0m, pvo.Signal);
        Assert.Equal(0m, pvo.Histogram);
    }

    [Fact]
    public void Expanding_volume_is_positive_and_contracting_volume_is_negative()
    {
        PercentageVolumeOscillator rising = new(3, 6, 4);
        PercentageVolumeOscillator falling = new(3, 6, 4);

        for (int i = 1; i <= 20; i++)
        {
            rising.UpdateRaw(100m + i * 25m);
            falling.UpdateRaw(1000m - i * 25m);
        }

        Assert.True(rising.Value > 0m);
        Assert.True(falling.Value < 0m);
    }

    [Fact]
    public void Bar_updates_use_volume_not_price_and_quotes_are_refused()
    {
        PercentageVolumeOscillator fromBars = new(3, 6, 3);
        PercentageVolumeOscillator fromRaw = new(3, 6, 3);

        decimal[] volumes = [10m, 25m, 15m, 40m, 30m, 55m, 20m];
        for (int i = 0; i < volumes.Length; i++)
        {
            fromBars.Update(Make.Bar(50_200m + i * 100m, 49_900m + i * 100m, 50_100m + i * 100m, volumes[i]));
            fromRaw.UpdateRaw(volumes[i]);
        }

        Assert.Equal(fromRaw.Value, fromBars.Value);
        Assert.Equal(fromRaw.Signal, fromBars.Signal);
        Assert.Equal(fromRaw.Histogram, fromBars.Histogram);

        Assert.Throws<NotSupportedException>(() => fromBars.Update(Make.Quote(100m, 101m)));
    }

    [Fact]
    public void Trade_updates_use_trade_size()
    {
        PercentageVolumeOscillator fromTrades = new(3, 6, 3);
        PercentageVolumeOscillator fromRaw = new(3, 6, 3);

        decimal[] sizes = [2m, 5m, 3m, 8m, 4m, 9m];
        for (int i = 0; i < sizes.Length; i++)
        {
            fromTrades.Update(Make.Trade(100m + i, sizes[i]));
            fromRaw.UpdateRaw(sizes[i]);
        }

        Assert.Equal(fromRaw.Value, fromTrades.Value);
        Assert.Equal(fromRaw.Signal, fromTrades.Signal);
        Assert.Equal(fromRaw.Histogram, fromTrades.Histogram);
    }

    [Theory]
    [InlineData(0, 26, 9)]
    [InlineData(12, 0, 9)]
    [InlineData(12, 26, 0)]
    [InlineData(-1, 26, 9)]
    public void Non_positive_periods_are_refused(int fast, int slow, int signal)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new PercentageVolumeOscillator(fast, slow, signal));
    }

    [Fact]
    public void Reset_restores_initial_state_and_replays_identically()
    {
        PercentageVolumeOscillator pvo = new(3, 6, 4);
        decimal[] volumes = [100m, 150m, 220m, 180m, 300m, 250m, 400m, 320m];

        foreach (decimal v in volumes)
        {
            pvo.UpdateRaw(v);
        }

        decimal[] first = [pvo.Value, pvo.Signal, pvo.Histogram];
        pvo.Reset();

        Assert.False(pvo.HasInputs);
        Assert.False(pvo.IsInitialized);
        Assert.Equal(0m, pvo.Value);
        Assert.Equal(0m, pvo.Signal);
        Assert.Equal(0m, pvo.Histogram);

        foreach (decimal v in volumes)
        {
            pvo.UpdateRaw(v);
        }

        Assert.Equal(first[0], pvo.Value);
        Assert.Equal(first[1], pvo.Signal);
        Assert.Equal(first[2], pvo.Histogram);
    }
}
