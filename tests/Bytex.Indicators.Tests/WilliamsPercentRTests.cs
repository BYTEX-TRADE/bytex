using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Williams %R = -100 * (highestHigh - close) / (highestHigh - lowestLow)
// over the last `period` bars, current bar included. A flat window reads -50.
public class WilliamsPercentRTests
{
    [Fact]
    public void First_complete_window_matches_the_hand_computed_value()
    {
        // period 3: (H,L,C) = (10,8,9), (12,9,10), (11,8,9)
        // highest high 12, lowest low 8, close 9 -> -100 * (12-9)/(12-8) = -75
        WilliamsPercentR willr = new(3);
        willr.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        Assert.False(willr.IsInitialized);
        willr.Update(Make.Bar(high: 12m, low: 9m, close: 10m));
        Assert.False(willr.IsInitialized);

        willr.Update(Make.Bar(high: 11m, low: 8m, close: 9m));

        Assert.True(willr.IsInitialized);
        Check.Close(-75m, willr.Value);
    }

    [Fact]
    public void A_close_at_the_highest_high_gives_zero_and_at_the_lowest_low_gives_minus_100()
    {
        WilliamsPercentR willr = new(2);
        willr.Update(Make.Bar(high: 10m, low: 5m, close: 7m));

        willr.Update(Make.Bar(high: 12m, low: 6m, close: 12m));
        Assert.Equal(0m, willr.Value);

        willr.Update(Make.Bar(high: 11m, low: 4m, close: 4m));
        Assert.Equal(-100m, willr.Value);
    }

    [Fact]
    public void A_flat_window_gives_minus_50_instead_of_dividing_by_zero()
    {
        WilliamsPercentR willr = new(3);
        for (int i = 0; i < 3; i++)
        {
            willr.Update(Make.Bar(high: 100m, low: 100m, close: 100m));
        }

        Assert.True(willr.IsInitialized);
        Assert.Equal(-50m, willr.Value);
    }

    [Fact]
    public void The_window_rolls_old_extremes_out()
    {
        // period 2: after (20,0,10) and (11,9,10) the range is 0-20 -> -50;
        // one more (11,9,11) drops the first bar, range 9-11, close at high -> 0
        WilliamsPercentR willr = new(2);
        willr.Update(Make.Bar(high: 20m, low: 0m, close: 10m));
        willr.Update(Make.Bar(high: 11m, low: 9m, close: 10m));
        Check.Close(-50m, willr.Value);

        willr.Update(Make.Bar(high: 11m, low: 9m, close: 11m));
        Assert.Equal(0m, willr.Value);
    }

    [Fact]
    public void Reset_clears_state()
    {
        WilliamsPercentR willr = new(2);
        willr.Update(Make.Bar(high: 10m, low: 5m, close: 9m));
        willr.Update(Make.Bar(high: 10m, low: 5m, close: 9m));
        Assert.True(willr.IsInitialized);

        willr.Reset();

        Assert.False(willr.HasInputs);
        Assert.False(willr.IsInitialized);
        Assert.Equal(0m, willr.Value);
    }

    [Fact]
    public void A_period_below_one_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new WilliamsPercentR(0));
    }

    [Fact]
    public void The_factory_creates_it_by_name()
    {
        BuiltinIndicatorFactory factory = new();
        Bytex.Core.Indicators.IIndicator indicator =
            factory.Create("WILLR", new Dictionary<string, string> { ["period"] = "14" });

        Assert.IsType<WilliamsPercentR>(indicator);
        Assert.Equal("WILLR(14)", indicator.Name);
    }
}
