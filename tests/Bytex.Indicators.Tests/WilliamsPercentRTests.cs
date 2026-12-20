using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Williams %R = (HH - close) / (HH - LL) * -100 over period bars.
// 0 = close at the highest high, -100 = close at the lowest low.
// A zero range (HH == LL) is reported as the -50 midpoint.
public class WilliamsPercentRTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // period = 3
        // bar   H   L   C    HH  LL   %R
        // 3     11  7   8    12  7    (12-8)/5 * -100 = -80
        // 4     13  10  13   13  7    (13-13)/6 * -100 = 0
        // 5     12  10  10   13  7    (13-10)/6 * -100 = -50
        WilliamsPercentR willr = new(3);
        willr.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        Assert.False(willr.IsInitialized);
        willr.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        Assert.False(willr.IsInitialized);

        willr.Update(Make.Bar(high: 11m, low: 7m, close: 8m));
        Assert.True(willr.IsInitialized);
        Check.Close(-80m, willr.Value);

        willr.Update(Make.Bar(high: 13m, low: 10m, close: 13m));
        Check.Close(0m, willr.Value);

        willr.Update(Make.Bar(high: 12m, low: 10m, close: 10m));
        Check.Close(-50m, willr.Value);
    }

    [Fact]
    public void Close_at_the_lowest_low_reads_minus_100()
    {
        WilliamsPercentR willr = new(2);
        willr.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        willr.Update(Make.Bar(high: 10m, low: 6m, close: 6m));
        Check.Close(-100m, willr.Value);
    }

    [Fact]
    public void A_flat_window_reads_the_midpoint()
    {
        WilliamsPercentR willr = new(3);
        for (int i = 0; i < 3; i++)
        {
            willr.Update(Make.Bar(high: 10m, low: 10m, close: 10m));
        }

        Check.Close(-50m, willr.Value);
    }

    [Fact]
    public void It_refuses_inputs_without_a_high_and_low()
    {
        WilliamsPercentR willr = new(14);
        Assert.Throws<InvalidOperationException>(() => willr.UpdateRaw(10m));
        Assert.Throws<InvalidOperationException>(() => willr.Update(Make.Quote(9m, 11m)));
        Assert.Throws<InvalidOperationException>(() => willr.Update(Make.Trade(10m)));
    }

    [Fact]
    public void Reset_clears_the_window()
    {
        WilliamsPercentR willr = new(2);
        willr.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        willr.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        Assert.True(willr.IsInitialized);

        willr.Reset();
        Assert.False(willr.HasInputs);
        Assert.False(willr.IsInitialized);
        Check.Close(0m, willr.Value);
    }

    [Fact]
    public void The_factory_creates_it_by_name()
    {
        BuiltinIndicatorFactory factory = new();
        WilliamsPercentR willr = Assert.IsType<WilliamsPercentR>(
            factory.Create("WILLR", new Dictionary<string, string> { ["period"] = "5" }));
        Assert.Equal("WILLR(5)", willr.Name);
    }
}
