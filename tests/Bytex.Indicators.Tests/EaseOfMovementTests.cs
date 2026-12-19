namespace Bytex.Indicators.Tests;

public class EaseOfMovementTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public void Rejects_period_below_one(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new EaseOfMovement(period));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-100)]
    public void Rejects_non_positive_volume_scale(decimal volumeScale)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new EaseOfMovement(14, volumeScale));
    }

    [Fact]
    public void Rejects_inverted_bar_and_negative_volume()
    {
        EaseOfMovement emv = new(period: 1);
        Assert.Throws<ArgumentException>(() => emv.Update(high: 90m, low: 100m, volume: 1000m));
        Assert.Throws<ArgumentException>(() => emv.Update(high: 100m, low: 90m, volume: -1m));
    }

    [Fact]
    public void Computes_exact_hand_calculated_raw_and_smoothed_values()
    {
        // Bar 1: H=110, L=100 (mid=105) — reference bar only.
        // Bar 2: H=116, L=104 (mid=110, range=12, dist=+5), vol=60_000, scale=10_000
        //   raw = 5 * 12 * 10_000 / 60_000 = 10.
        // Bar 3: H=110, L=102 (mid=106, range=8, dist=-4), vol=80_000, scale=10_000
        //   raw = -4 * 8 * 10_000 / 80_000 = -4.
        EaseOfMovement raw = new(period: 1);
        raw.Update(110m, 100m, 50_000m);
        Assert.True(raw.HasInputs);
        Assert.False(raw.IsInitialized);

        raw.Update(116m, 104m, 60_000m);
        Assert.True(raw.IsInitialized);
        Assert.Equal(10m, raw.Value);

        raw.Update(110m, 102m, 80_000m);
        Assert.Equal(-4m, raw.Value);

        EaseOfMovement smoothed = new(period: 2);
        smoothed.Update(110m, 100m, 50_000m);
        Assert.False(smoothed.IsInitialized);
        smoothed.Update(116m, 104m, 60_000m); // 10
        Assert.False(smoothed.IsInitialized);
        smoothed.Update(110m, 102m, 80_000m); // -4 => avg(10, -4) = 3
        Assert.True(smoothed.IsInitialized);
        Assert.Equal(3m, smoothed.Value);
    }

    [Fact]
    public void Zero_volume_and_flat_bars_produce_zero_without_division_by_zero()
    {
        EaseOfMovement emv = new(period: 2);
        emv.Update(100m, 90m, 10_000m);
        emv.Update(105m, 105m, 10_000m); // flat bar -> 0
        Assert.False(emv.IsInitialized);
        emv.Update(120m, 110m, 0m);      // zero volume -> 0
        Assert.True(emv.IsInitialized);
        Assert.Equal(0m, emv.Value);

        emv.UpdateRaw(130m);
        Assert.Equal(0m, emv.Value);
    }

    [Fact]
    public void Factory_creates_ease_of_movement_with_defaults_and_custom_parameters()
    {
        BuiltinIndicatorFactory factory = new();

        EaseOfMovement def = Assert.IsType<EaseOfMovement>(
            factory.Create("EMV", new Dictionary<string, string>()));
        Assert.Equal("EMV(14)", def.Name);
        Assert.Equal(14, def.Period);
        Assert.Equal(10_000m, def.VolumeScale);

        EaseOfMovement custom = Assert.IsType<EaseOfMovement>(
            factory.Create("emv", new Dictionary<string, string> { ["period"] = "5", ["volumeScale"] = "1000" }));
        Assert.Equal("EMV(5,1000)", custom.Name);
        Assert.Equal(5, custom.Period);
        Assert.Equal(1_000m, custom.VolumeScale);
    }

    [Fact]
    public void Reset_clears_state_and_replays_identically()
    {
        EaseOfMovement emv = new(period: 2);
        emv.Update(110m, 100m, 50_000m);
        emv.Update(116m, 104m, 60_000m);
        emv.Update(110m, 102m, 80_000m);
        decimal before = emv.Value;

        emv.Reset();
        Assert.False(emv.HasInputs);
        Assert.False(emv.IsInitialized);
        Assert.Equal(0m, emv.Value);

        emv.Update(110m, 100m, 50_000m);
        emv.Update(116m, 104m, 60_000m);
        emv.Update(110m, 102m, 80_000m);
        Assert.True(emv.IsInitialized);
        Assert.Equal(before, emv.Value);
    }
}
