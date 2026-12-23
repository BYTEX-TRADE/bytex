using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

public class MassIndexTests
{
    [Fact]
    public void Rejects_periods_below_one()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new MassIndex(0, 25));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MassIndex(9, 0));
    }

    [Fact]
    public void Constant_range_series_initializes_at_sum_period()
    {
        MassIndex mass = new(emaPeriod: 3, sumPeriod: 5);
        int warmupNeeded = (3 - 1) + (3 - 1) + 5; // singleEma(3) ready at bar 3, doubleEma(3) ready at bar 5, window(5) full at bar 9

        for (int bar = 1; bar < warmupNeeded; bar++)
        {
            mass.Update(110m, 100m);
            Assert.False(mass.IsInitialized);
        }

        mass.Update(110m, 100m);
        Assert.True(mass.IsInitialized);
        Assert.Equal(5m, mass.Value, precision: 10);
    }

    [Fact]
    public void Zero_range_bars_return_neutral_ratio_without_dividing_by_zero()
    {
        MassIndex mass = new(emaPeriod: 2, sumPeriod: 4);
        for (int i = 0; i < 8; i++)
        {
            mass.UpdateRaw(100m);
        }

        Assert.True(mass.IsInitialized);
        Assert.Equal(4m, mass.Value);
    }

    [Fact]
    public void Expanding_range_pushes_mass_index_above_baseline()
    {
        MassIndex mass = new(emaPeriod: 3, sumPeriod: 5);
        for (int i = 0; i < 10; i++)
        {
            mass.Update(105m, 100m);
        }

        decimal baseline = mass.Value;
        for (int i = 1; i <= 4; i++)
        {
            mass.Update(105m + (i * 8m), 100m - (i * 8m));
        }

        Assert.True(mass.Value > baseline);
    }

    [Fact]
    public void Factory_creates_mass_index_with_defaults_and_custom_parameters()
    {
        BuiltinIndicatorFactory factory = new();

        MassIndex def = Assert.IsType<MassIndex>(factory.Create("MASS", new Dictionary<string, string>()));
        Assert.Equal("MASS(9,25)", def.Name);
        Assert.Equal(9, def.EmaPeriod);
        Assert.Equal(25, def.SumPeriod);

        MassIndex custom = Assert.IsType<MassIndex>(factory.Create("mass", new Dictionary<string, string> { ["ema"] = "5", ["sum"] = "15" }));
        Assert.Equal("MASS(5,15)", custom.Name);
        Assert.Equal(5, custom.EmaPeriod);
        Assert.Equal(15, custom.SumPeriod);
    }

    [Fact]
    public void Reset_clears_state_and_matches_fresh_instance()
    {
        MassIndex mass = new(3, 5);
        for (int i = 1; i <= 12; i++)
        {
            mass.Update(100m + i * 2m, 95m + i);
        }

        Assert.True(mass.IsInitialized);
        decimal beforeReset = mass.Value;

        mass.Reset();
        Assert.False(mass.HasInputs);
        Assert.False(mass.IsInitialized);
        Assert.Equal(0m, mass.Value);

        for (int i = 1; i <= 12; i++)
        {
            mass.Update(100m + i * 2m, 95m + i);
        }

        Assert.Equal(beforeReset, mass.Value);
    }
}
