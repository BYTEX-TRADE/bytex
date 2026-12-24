using Bytex.Core.Indicators;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Williams %R = -100 * (HH - close) / (HH - LL) over the last period bars, current bar included.
// 0 means the close is at the highest high, -100 at the lowest low. A flat window reads -50.
public class WilliamsPercentRTests
{
    [Fact]
    public void First_complete_value_matches_the_hand_computed_expectation()
    {
        // period 3, bars (H,L,C): (10,8,9), (12,9,10), (11,8,9)
        // HH = 12, LL = 8, close = 9 -> -100 * (12 - 9) / (12 - 8) = -75
        WilliamsPercentR willr = new(3);
        willr.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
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
    public void Rolling_window_drops_bars_older_than_the_period()
    {
        // period 2: after the third bar the first bar's 100 high must no longer count.
        WilliamsPercentR willr = new(2);
        willr.Update(Make.Bar(high: 100m, low: 90m, close: 95m));
        willr.Update(Make.Bar(high: 20m, low: 10m, close: 15m));
        willr.Update(Make.Bar(high: 20m, low: 10m, close: 15m));
        // HH = 20, LL = 10, close = 15 -> -100 * 5 / 10 = -50
        Check.Close(-50m, willr.Value);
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
    public void Raw_values_are_treated_as_bars_with_high_low_and_close_equal()
    {
        WilliamsPercentR willr = new(3);
        foreach (decimal v in new[] { 10m, 20m, 15m })
        {
            willr.UpdateRaw(v);
        }

        // HH = 20, LL = 10, close = 15 -> -50
        Check.Close(-50m, willr.Value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_period_below_one_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new WilliamsPercentR(period));
    }

    [Fact]
    public void Reset_forgets_old_extremes()
    {
        WilliamsPercentR willr = new(2);
        willr.Update(Make.Bar(high: 1000m, low: 1m, close: 500m));
        willr.Update(Make.Bar(high: 1000m, low: 1m, close: 500m));

        willr.Reset();

        Assert.False(willr.HasInputs);
        Assert.False(willr.IsInitialized);
        Assert.Equal(0m, willr.Value);

        willr.Update(Make.Bar(high: 20m, low: 10m, close: 20m));
        willr.Update(Make.Bar(high: 20m, low: 10m, close: 20m));
        Assert.Equal(0m, willr.Value); // would be about -98 if the old range had survived
    }

    [Fact]
    public void Factory_creates_it_by_the_WILLR_key()
    {
        BuiltinIndicatorFactory factory = new();
        Assert.Contains("WILLR", factory.Names);
        IIndicator indicator = factory.Create("WILLR", new Dictionary<string, string> { ["period"] = "3" });
        WilliamsPercentR willr = Assert.IsType<WilliamsPercentR>(indicator);
        willr.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        willr.Update(Make.Bar(high: 12m, low: 9m, close: 10m));
        willr.Update(Make.Bar(high: 11m, low: 8m, close: 9m));
        Check.Close(-75m, willr.Value);
    }
}
