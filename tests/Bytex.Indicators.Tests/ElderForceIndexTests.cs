using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

public class ElderForceIndexTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(-4)]
    public void Rejects_period_below_one(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ElderForceIndex(period));
    }

    [Fact]
    public void Rejects_negative_volume()
    {
        ElderForceIndex efi = new(period: 1);
        Assert.Throws<ArgumentException>(() => efi.Update(close: 100m, volume: -10m));
    }

    [Fact]
    public void Computes_exact_raw_and_ema_smoothed_force_values()
    {
        // Period 1 (raw force)
        ElderForceIndex raw = new(period: 1);
        raw.Update(close: 100m, volume: 1000m);
        Assert.True(raw.HasInputs);
        Assert.False(raw.IsInitialized);

        raw.Update(close: 105m, volume: 200m); // (105 - 100) * 200 = +1000
        Assert.True(raw.IsInitialized);
        Assert.Equal(1000m, raw.Value);

        raw.Update(close: 102m, volume: 500m); // (102 - 105) * 500 = -1500
        Assert.Equal(-1500m, raw.Value);

        // Period 3 (alpha = 2 / 4 = 0.5)
        ElderForceIndex smoothed = new(period: 3);
        smoothed.Update(100m, 1000m); // seed close
        Assert.False(smoothed.IsInitialized);
        smoothed.Update(105m, 200m);  // raw = 1000 -> ema = 1000
        Assert.False(smoothed.IsInitialized);
        smoothed.Update(102m, 500m);  // raw = -1500 -> ema = 0.5*(-1500)+0.5*1000 = -250
        Assert.False(smoothed.IsInitialized);
        smoothed.Update(108m, 300m);  // raw = 1800 -> ema = 0.5*1800+0.5*(-250) = 775
        Assert.True(smoothed.IsInitialized);
        Check.Close(775m, smoothed.Value);
    }

    [Fact]
    public void Zero_volume_produces_zero_force()
    {
        ElderForceIndex efi = new(period: 1);
        efi.UpdateRaw(100m);
        efi.UpdateRaw(125m);
        Assert.True(efi.IsInitialized);
        Assert.Equal(0m, efi.Value);
    }

    [Fact]
    public void Factory_creates_elder_force_index_with_defaults_and_custom_period()
    {
        BuiltinIndicatorFactory factory = new();

        ElderForceIndex def = Assert.IsType<ElderForceIndex>(
            factory.Create("EFI", new Dictionary<string, string>()));
        Assert.Equal("EFI(13)", def.Name);
        Assert.Equal(13, def.Period);

        ElderForceIndex custom = Assert.IsType<ElderForceIndex>(
            factory.Create("efi", new Dictionary<string, string> { ["period"] = "2" }));
        Assert.Equal("EFI(2)", custom.Name);
        Assert.Equal(2, custom.Period);
    }

    [Fact]
    public void Reset_clears_state_and_replays_identically()
    {
        ElderForceIndex efi = new(period: 2);
        efi.Update(100m, 500m);
        efi.Update(104m, 300m);
        efi.Update(101m, 400m);
        decimal before = efi.Value;

        efi.Reset();
        Assert.False(efi.HasInputs);
        Assert.False(efi.IsInitialized);
        Assert.Equal(0m, efi.Value);

        efi.Update(100m, 500m);
        efi.Update(104m, 300m);
        efi.Update(101m, 400m);
        Assert.True(efi.IsInitialized);
        Assert.Equal(before, efi.Value);
    }
}
