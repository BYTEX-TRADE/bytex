namespace Bytex.Indicators.Tests;

public class BalanceOfPowerTests
{
    [Fact]
    public void Rejects_period_below_one()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new BalanceOfPower(0));
    }

    [Fact]
    public void Computes_exact_raw_and_smoothed_balance_of_power()
    {
        BalanceOfPower raw = new(period: 1);
        raw.Update(open: 100m, high: 110m, low: 90m, close: 105m);
        Assert.True(raw.IsInitialized);
        Assert.Equal(0.25m, raw.Value);

        raw.Update(open: 105m, high: 115m, low: 95m, close: 95m);
        Assert.Equal(-0.5m, raw.Value);

        BalanceOfPower smoothed = new(period: 2);
        smoothed.Update(100m, 110m, 90m, 110m); // +1.0
        Assert.False(smoothed.IsInitialized);
        smoothed.Update(100m, 110m, 90m, 90m);  // -1.0
        Assert.True(smoothed.IsInitialized);
        Assert.Equal(0m, smoothed.Value);
    }

    [Fact]
    public void Flat_bar_produces_zero_without_division_by_zero()
    {
        BalanceOfPower bop = new(period: 1);
        bop.UpdateRaw(123m);
        Assert.True(bop.IsInitialized);
        Assert.Equal(0m, bop.Value);
    }

    [Fact]
    public void Factory_creates_balance_of_power_with_defaults_and_custom_period()
    {
        BuiltinIndicatorFactory factory = new();

        BalanceOfPower def = Assert.IsType<BalanceOfPower>(factory.Create("BOP", new Dictionary<string, string>()));
        Assert.Equal("BOP(14)", def.Name);
        Assert.Equal(14, def.Period);

        BalanceOfPower custom = Assert.IsType<BalanceOfPower>(factory.Create("bop", new Dictionary<string, string> { ["period"] = "5" }));
        Assert.Equal("BOP(5)", custom.Name);
        Assert.Equal(5, custom.Period);
    }

    [Fact]
    public void Reset_clears_state_and_replays_identically()
    {
        BalanceOfPower bop = new(3);
        bop.Update(100m, 110m, 95m, 108m);
        bop.Update(108m, 112m, 100m, 102m);
        bop.Update(102m, 105m, 98m, 104m);
        decimal before = bop.Value;

        bop.Reset();
        Assert.False(bop.HasInputs);
        Assert.False(bop.IsInitialized);
        Assert.Equal(0m, bop.Value);

        bop.Update(100m, 110m, 95m, 108m);
        bop.Update(108m, 112m, 100m, 102m);
        bop.Update(102m, 105m, 98m, 104m);
        Assert.Equal(before, bop.Value);
    }
}
