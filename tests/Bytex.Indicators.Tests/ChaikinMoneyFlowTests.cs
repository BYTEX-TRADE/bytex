using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Chaikin money flow: multiplier = ((close - low) - (high - close)) / (high - low),
// money flow volume = multiplier * volume, CMF = sum(MFV, period) / sum(volume, period).
// A bar with high == low has multiplier 0 but its volume still counts in the denominator.
public class ChaikinMoneyFlowTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // period 2
        // bar  H   L   C   V     multiplier        MFV
        // 1    10  0   10  100   +1                +100
        // 2    10  0   0   100   -1                -100   CMF = 0 / 200 = 0
        // 3    10  10  10  50    0 (no range)      0      CMF = -100 / 150
        ChaikinMoneyFlow cmf = new(2);
        cmf.Update(Make.Bar(high: 10m, low: 0m, close: 10m, volume: 100m));
        Assert.False(cmf.IsInitialized);

        cmf.Update(Make.Bar(high: 10m, low: 0m, close: 0m, volume: 100m));
        Assert.True(cmf.IsInitialized);
        Check.Close(0m, cmf.Value);

        cmf.Update(Make.Bar(high: 10m, low: 10m, close: 10m, volume: 50m));
        Check.Close(-100m / 150m, cmf.Value);
    }

    [Fact]
    public void Closes_on_the_high_give_one_and_closes_on_the_low_give_minus_one()
    {
        ChaikinMoneyFlow up = new(3);
        ChaikinMoneyFlow down = new(3);
        for (int i = 0; i < 3; i++)
        {
            up.Update(Make.Bar(high: 10m, low: 0m, close: 10m, volume: 10m));
            down.Update(Make.Bar(high: 10m, low: 0m, close: 0m, volume: 10m));
        }

        Assert.Equal(1m, up.Value);
        Assert.Equal(-1m, down.Value);
    }

    [Fact]
    public void A_mid_range_close_contributes_nothing()
    {
        ChaikinMoneyFlow cmf = new(2);
        cmf.Update(Make.Bar(high: 10m, low: 0m, close: 5m, volume: 100m));
        cmf.Update(Make.Bar(high: 20m, low: 10m, close: 15m, volume: 300m));
        Assert.Equal(0m, cmf.Value);
    }

    [Fact]
    public void Zero_volume_in_the_window_gives_zero_instead_of_dividing_by_zero()
    {
        ChaikinMoneyFlow cmf = new(2);
        cmf.Update(Make.Bar(high: 10m, low: 0m, close: 10m, volume: 0m));
        cmf.Update(Make.Bar(high: 10m, low: 0m, close: 10m, volume: 0m));
        Assert.True(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);
    }

    [Fact]
    public void It_is_not_initialized_before_the_window_fills()
    {
        ChaikinMoneyFlow cmf = new(4);
        for (int i = 1; i <= 3; i++)
        {
            cmf.Update(Make.Bar(high: 10m, low: 0m, close: 10m, volume: 10m));
            Assert.True(cmf.HasInputs);
            Assert.False(cmf.IsInitialized, $"after {i} bars");
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_period_below_one_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChaikinMoneyFlow(period));
    }

    [Fact]
    public void Inputs_without_range_and_volume_are_refused()
    {
        ChaikinMoneyFlow cmf = new();
        Assert.Throws<NotSupportedException>(() => cmf.UpdateRaw(100m));
        Assert.Throws<NotSupportedException>(() => cmf.Update(Make.Quote(99m, 101m)));
    }

    [Fact]
    public void Reset_forgets_the_window()
    {
        ChaikinMoneyFlow cmf = new(2);
        cmf.Update(Make.Bar(high: 10m, low: 0m, close: 10m, volume: 100m));
        cmf.Update(Make.Bar(high: 10m, low: 0m, close: 10m, volume: 100m));
        Assert.Equal(1m, cmf.Value);

        cmf.Reset();
        Assert.False(cmf.HasInputs);
        Assert.False(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        cmf.Update(Make.Bar(high: 10m, low: 0m, close: 0m, volume: 100m));
        cmf.Update(Make.Bar(high: 10m, low: 0m, close: 0m, volume: 100m));
        Assert.Equal(-1m, cmf.Value); // would be 0 if the old +100 MFV had survived
    }
}
