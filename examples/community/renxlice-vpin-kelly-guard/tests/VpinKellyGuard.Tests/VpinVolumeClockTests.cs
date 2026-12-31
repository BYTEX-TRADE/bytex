using Renxlice.VpinKellyGuard;

namespace VpinKellyGuard.Tests;

public sealed class VpinVolumeClockTests
{
    [Fact]
    public void ClassifyBuyFraction_matches_independent_hand_derived_values()
    {
        VpinVolumeClock clock = new(bucketVolume: 100m, windowBuckets: 4, bvcSteepness: 2.0m);

        // Flat doji bar with no prior close: signal = 0 => buyFraction = 0.5
        Assert.Equal(0.5m, clock.ClassifyBuyFraction(100m, 110m, 90m, 100m, previousClose: 0m, atr: 0m));

        // Full bullish marubozu with no prior close: bodyPressure = +1, signal = +1, scaled = 2 => 0.5 + 0.5 * (2 / 3) = 5/6
        decimal expectedBull = 0.5m + (0.5m * (2m / 3m));
        Assert.Equal(expectedBull, clock.ClassifyBuyFraction(100m, 120m, 100m, 120m, previousClose: 0m, atr: 0m));

        // Full bearish marubozu with no prior close: signal = -1, scaled = -2 => 0.5 - 0.5 * (2 / 3) = 1/6
        decimal expectedBear = 0.5m - (0.5m * (2m / 3m));
        Assert.Equal(expectedBear, clock.ClassifyBuyFraction(120m, 120m, 100m, 100m, previousClose: 0m, atr: 0m));

        // Blended with ATR return pressure: body = +1.0, return = (110 - 100) / (2 * 10) = +0.5
        // signal = 0.6 * 1.0 + 0.4 * 0.5 = 0.8 => scaled = 1.6 => 0.5 + 0.5 * (1.6 / 2.6)
        decimal expectedBlended = 0.5m + (0.5m * (1.6m / 2.6m));
        decimal actualBlended = clock.ClassifyBuyFraction(100m, 110m, 100m, 110m, previousClose: 100m, atr: 10m);
        Assert.True(Math.Abs(expectedBlended - actualBlended) < 0.000000000001m);
    }

    [Fact]
    public void Volume_buckets_split_cleanly_across_large_bars_and_match_exact_vpin()
    {
        // Window of 4 buckets, each 100 base units.
        VpinVolumeClock clock = new(bucketVolume: 100m, windowBuckets: 4, bvcSteepness: 2.0m, recentBuckets: 2);

        // Single huge bearish marubozu bar with 400 volume fills all 4 buckets identically.
        // Without prior close, buyFraction = 1/6, sellFraction = 5/6 => |buy - sell| / V = 4/6 = 2/3.
        clock.Update(open: 120m, high: 120m, low: 100m, close: 100m, volume: 400m, atr: 0m);

        Assert.True(clock.IsInitialized);
        Assert.Equal(4L, clock.CompletedBuckets);

        decimal expectedVpin = 2m / 3m;
        decimal expectedSigned = -(2m / 3m);
        Assert.True(Math.Abs(clock.Value - expectedVpin) < 0.000000000001m);
        Assert.True(Math.Abs(clock.SignedFlowImbalance - expectedSigned) < 0.000000000001m);
        Assert.True(Math.Abs(clock.RecentSignedFlow - expectedSigned) < 0.000000000001m);
    }

    [Fact]
    public void Zero_volume_bars_do_not_complete_phantom_buckets()
    {
        VpinVolumeClock clock = new(bucketVolume: 50m, windowBuckets: 3);

        clock.Update(100m, 105m, 95m, 102m, volume: 0m, atr: 5m);
        clock.Update(102m, 104m, 99m, 100m, volume: 0m, atr: 5m);

        Assert.True(clock.HasInputs);
        Assert.False(clock.IsInitialized);
        Assert.Equal(0L, clock.CompletedBuckets);
        Assert.Equal(0m, clock.Value);
    }

    [Fact]
    public void Reset_restores_exact_initial_state_for_deterministic_replay()
    {
        VpinVolumeClock clock = new(bucketVolume: 50m, windowBuckets: 3);

        for (int i = 0; i < 6; i++)
        {
            clock.Update(100m + i, 105m + i, 99m + i, 104m + i, volume: 35m, atr: 4m);
        }

        decimal firstVpin = clock.Value;
        decimal firstSigned = clock.SignedFlowImbalance;
        long firstBuckets = clock.CompletedBuckets;

        clock.Reset();
        Assert.False(clock.HasInputs);
        Assert.False(clock.IsInitialized);
        Assert.Equal(0L, clock.CompletedBuckets);

        for (int i = 0; i < 6; i++)
        {
            clock.Update(100m + i, 105m + i, 99m + i, 104m + i, volume: 35m, atr: 4m);
        }

        Assert.Equal(firstVpin, clock.Value);
        Assert.Equal(firstSigned, clock.SignedFlowImbalance);
        Assert.Equal(firstBuckets, clock.CompletedBuckets);
    }
}
