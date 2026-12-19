namespace Bytex.Indicators.Tests;

public class VolumeWeightedMovingAverageTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void Rejects_period_below_one(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new VolumeWeightedMovingAverage(period));
    }

    [Fact]
    public void Rejects_negative_volume()
    {
        VolumeWeightedMovingAverage vwma = new(2);
        Assert.Throws<ArgumentException>(() => vwma.Update(price: 100m, volume: -1m));
    }

    [Fact]
    public void Computes_exact_rolling_volume_weighted_average()
    {
        VolumeWeightedMovingAverage vwma = new(period: 2);
        vwma.Update(100m, 10m);
        Assert.True(vwma.HasInputs);
        Assert.False(vwma.IsInitialized);
        Assert.Equal(100m, vwma.Value);

        // (100*10 + 120*30) / (10 + 30) = 4600 / 40 = 115
        vwma.Update(120m, 30m);
        Assert.True(vwma.IsInitialized);
        Assert.Equal(115m, vwma.Value);

        // (120*30 + 150*10) / (30 + 10) = 5100 / 40 = 127.5
        vwma.Update(150m, 10m);
        Assert.Equal(127.5m, vwma.Value);
    }

    [Fact]
    public void Zero_volume_window_falls_back_to_zero_without_division_by_zero()
    {
        VolumeWeightedMovingAverage vwma = new(period: 2);
        vwma.UpdateRaw(100m);
        vwma.UpdateRaw(120m);
        Assert.True(vwma.IsInitialized);
        Assert.Equal(0m, vwma.Value);
    }

    [Fact]
    public void Factory_creates_vwma_with_defaults_and_custom_period()
    {
        BuiltinIndicatorFactory factory = new();

        VolumeWeightedMovingAverage def = Assert.IsType<VolumeWeightedMovingAverage>(
            factory.Create("VWMA", new Dictionary<string, string>()));
        Assert.Equal("VWMA(20)", def.Name);
        Assert.Equal(20, def.Period);

        VolumeWeightedMovingAverage custom = Assert.IsType<VolumeWeightedMovingAverage>(
            factory.Create("vwma", new Dictionary<string, string> { ["period"] = "5" }));
        Assert.Equal("VWMA(5)", custom.Name);
        Assert.Equal(5, custom.Period);
    }

    [Fact]
    public void Reset_clears_state_and_replays_identically()
    {
        VolumeWeightedMovingAverage vwma = new(period: 2);
        vwma.Update(100m, 10m);
        vwma.Update(120m, 30m);
        decimal before = vwma.Value;

        vwma.Reset();
        Assert.False(vwma.HasInputs);
        Assert.False(vwma.IsInitialized);
        Assert.Equal(0m, vwma.Value);

        vwma.Update(100m, 10m);
        vwma.Update(120m, 30m);
        Assert.True(vwma.IsInitialized);
        Assert.Equal(before, vwma.Value);
    }
}
