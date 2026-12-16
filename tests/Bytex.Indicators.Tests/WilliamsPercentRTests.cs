using Bytex.Core.Indicators;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Williams %R = (HH - close) / (HH - LL) * -100 over the period, read on the close.
// A zero range (HH == LL) is reported as the -50 midpoint, the mirror of Stochastics' 50.
public class WilliamsPercentRTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // period 3
        // bar  H   L   C    HH  LL   %R
        // 3    11  7   8    12  7    (12-8)/5  * -100 = -80
        // 4    13  10  13   13  7    (13-13)/6 * -100 = 0
        // 5    12  10  10   13  7    (13-10)/6 * -100 = -50
        // 6    14  12  14   14  10   (14-14)/4 * -100 = 0
        WilliamsPercentR williams = new(3);
        williams.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        williams.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        Assert.False(williams.IsInitialized);

        williams.Update(Make.Bar(high: 11m, low: 7m, close: 8m));
        Check.Close(-80m, williams.Value);
        Assert.True(williams.IsInitialized);

        williams.Update(Make.Bar(high: 13m, low: 10m, close: 13m));
        Check.Close(0m, williams.Value);

        williams.Update(Make.Bar(high: 12m, low: 10m, close: 10m));
        Check.Close(-50m, williams.Value);

        williams.Update(Make.Bar(high: 14m, low: 12m, close: 14m));
        Check.Close(0m, williams.Value);
    }

    [Fact]
    public void A_flat_window_reads_as_the_midpoint()
    {
        WilliamsPercentR williams = new(2);
        williams.Update(Make.Bar(high: 5m, low: 5m, close: 5m));
        williams.Update(Make.Bar(high: 5m, low: 5m, close: 5m));
        Check.Close(-50m, williams.Value);
    }

    [Fact]
    public void Reset_clears_the_window()
    {
        WilliamsPercentR williams = new(2);
        williams.Update(Make.Bar(high: 10m, low: 4m, close: 6m));
        williams.Update(Make.Bar(high: 11m, low: 5m, close: 7m));
        williams.Reset();
        Assert.False(williams.IsInitialized);
        Assert.False(williams.HasInputs);
        williams.Update(Make.Bar(high: 8m, low: 8m, close: 8m));
        Assert.False(williams.IsInitialized);
    }

    [Fact]
    public void The_factory_builds_it_by_name()
    {
        IIndicator williams = new BuiltinIndicatorFactory().Create("WILLR", new Dictionary<string, string> { ["period"] = "21" });
        Assert.IsType<WilliamsPercentR>(williams);
        Assert.Equal("WILLR(21)", williams.Name);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_period_below_one_is_refused(int period) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new WilliamsPercentR(period));
}
