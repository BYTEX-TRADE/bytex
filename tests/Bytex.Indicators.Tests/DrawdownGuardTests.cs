namespace Bytex.Indicators.Tests;

// Rolling drawdown: Value = (window peak - latest) / window peak * 100, never negative.
// Breached once Value >= threshold, but only after the window is full (IsInitialized).
// Expected values below are hand-computed, not read off the implementation.
public class DrawdownGuardTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        DrawdownGuard guard = new(period: 3, thresholdPercent: 10m);
        (decimal Input, decimal Peak, decimal Expected)[] rows =
        [
            (100m, 100m, 0m),
            (110m, 110m, 0m),
            (99m, 110m, 10m),
            (121m, 121m, 0m),
            (60.5m, 121m, 50m),
        ];
        foreach ((decimal input, decimal peak, decimal expected) in rows)
        {
            guard.UpdateRaw(input);
            Assert.Equal(peak, guard.Peak);
            Assert.Equal(expected, guard.Value);
        }
    }

    [Fact]
    public void Breach_needs_a_full_window_and_the_threshold()
    {
        DrawdownGuard guard = new(period: 3, thresholdPercent: 10m);
        guard.UpdateRaw(100m);
        guard.UpdateRaw(50m);
        Assert.False(guard.IsInitialized);
        Assert.False(guard.Breached);
        guard.UpdateRaw(50m);
        Assert.True(guard.IsInitialized);
        Assert.True(guard.Breached);
        guard.UpdateRaw(95m);
        Assert.Equal(0m, guard.Value);
        Assert.False(guard.Breached);
    }

    [Fact]
    public void A_new_peak_resets_the_drawdown_to_zero()
    {
        DrawdownGuard guard = new(period: 2, thresholdPercent: 5m);
        guard.UpdateRaw(100m);
        guard.UpdateRaw(90m);
        Assert.Equal(10m, guard.Value);
        Assert.True(guard.Breached);
        guard.UpdateRaw(200m);
        Assert.Equal(200m, guard.Peak);
        Assert.Equal(0m, guard.Value);
        Assert.False(guard.Breached);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void A_non_positive_threshold_is_rejected(decimal thresholdPercent)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new DrawdownGuard(thresholdPercent: thresholdPercent));
    }

    [Fact]
    public void Reset_forgets_the_peak()
    {
        DrawdownGuard guard = new(period: 2, thresholdPercent: 5m);
        guard.UpdateRaw(1000m);
        guard.UpdateRaw(500m);
        guard.Reset();
        Assert.False(guard.HasInputs);
        Assert.False(guard.IsInitialized);
        Assert.Equal(0m, guard.Peak);
        Assert.Equal(0m, guard.Value);
        Assert.False(guard.Breached);
        guard.UpdateRaw(10m);
        Assert.Equal(10m, guard.Peak);
        Assert.Equal(0m, guard.Value);
    }
}
