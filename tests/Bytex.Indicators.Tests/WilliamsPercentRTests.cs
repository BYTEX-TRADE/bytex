using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Williams %R: -100 * (HH - close) / (HH - LL) over the last period bars, the current bar included.
// The result is between -100 (close at the lowest low) and 0 (close at the highest high).
// A window whose high equals its low has no range to divide by and reads -50, the middle of the scale.
public class WilliamsPercentRTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // period 3
        // bar   H   L   C    HH  LL   %R
        // 1     10  8   9    -   -    (window filling)
        // 2     12  9   10   -   -    (window filling)
        // 3     11  8   9    12  8    -100 * (12 - 9) / (12 - 8) = -75
        // 4     11  7   8    12  7    -100 * (12 - 8) / (12 - 7) = -80
        // 5     9   7   9    11  7    -100 * (11 - 9) / (11 - 7) = -50
        WilliamsPercentR willr = new(3);

        willr.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        Assert.True(willr.HasInputs);
        Assert.False(willr.IsInitialized);

        willr.Update(Make.Bar(high: 12m, low: 9m, close: 10m));
        Assert.False(willr.IsInitialized);

        willr.Update(Make.Bar(high: 11m, low: 8m, close: 9m));
        Assert.True(willr.IsInitialized);
        Check.Close(-75m, willr.Value);

        willr.Update(Make.Bar(high: 11m, low: 7m, close: 8m));
        Check.Close(-80m, willr.Value);

        willr.Update(Make.Bar(high: 9m, low: 7m, close: 9m));
        Check.Close(-50m, willr.Value);
    }

    [Fact]
    public void A_close_at_the_highest_high_gives_0_and_a_close_at_the_lowest_low_gives_minus_100()
    {
        WilliamsPercentR willr = new(2);
        willr.Update(Make.Bar(high: 10m, low: 5m, close: 7m));

        willr.Update(Make.Bar(high: 12m, low: 6m, close: 12m));
        Assert.Equal(0m, willr.Value);

        willr.Update(Make.Bar(high: 11m, low: 4m, close: 4m));
        Assert.Equal(-100m, willr.Value);
    }

    [Fact]
    public void A_flat_window_gives_the_midpoint_instead_of_dividing_by_zero()
    {
        WilliamsPercentR willr = new(3);
        for (int i = 0; i < 2; i++)
        {
            willr.Update(Make.Bar(high: 100m, low: 100m, close: 100m));
        }

        Assert.False(willr.IsInitialized);

        willr.Update(Make.Bar(high: 100m, low: 100m, close: 100m));
        Assert.True(willr.IsInitialized);
        Assert.Equal(-50m, willr.Value);

        willr.Update(Make.Bar(high: 100m, low: 100m, close: 100m));
        Assert.Equal(-50m, willr.Value);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(14)]
    public void From_the_first_textbook_value_on_values_match_the_naive_reference(int period)
    {
        decimal?[] expected = Reference.WilliamsPercentR(Series.Bars, period);
        WilliamsPercentR willr = new(period);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            willr.Update(Make.Bar(Series.Bars[i]));
            if (expected[i] is { } value)
            {
                Check.Close(value, willr.Value, because: $"index {i}");
            }
        }
    }

    [Fact]
    public void Every_value_reported_as_initialized_equals_the_textbook_value()
    {
        decimal?[] expected = Reference.WilliamsPercentR(Series.Bars, 5);
        WilliamsPercentR willr = new(5);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            willr.Update(Make.Bar(Series.Bars[i]));
            if (willr.IsInitialized)
            {
                Assert.True(expected[i].HasValue, $"initialized at index {i}, before the textbook value exists (index 4)");
                Check.Close(expected[i]!.Value, willr.Value, because: $"index {i}");
            }
        }
    }

    [Fact]
    public void It_is_not_initialized_before_period_bars()
    {
        WilliamsPercentR willr = new(4);
        for (int i = 1; i <= 3; i++)
        {
            willr.Update(Make.Bar(high: 10m + i, low: 9m, close: 10m));
            Assert.True(willr.HasInputs);
            Assert.False(willr.IsInitialized, $"after {i} bars");
        }

        willr.Update(Make.Bar(high: 14m, low: 9m, close: 10m));
        Assert.True(willr.IsInitialized);
    }

    [Fact]
    public void Raw_values_are_treated_as_bars_with_high_low_and_close_equal()
    {
        WilliamsPercentR willr = new(3);
        foreach (decimal v in new[] { 10m, 20m, 15m })
        {
            willr.UpdateRaw(v);
        }

        Assert.True(willr.IsInitialized);
        Assert.Equal(-50m, willr.Value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_period_below_one_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new WilliamsPercentR(period));
    }

    [Fact]
    public void Reset_forgets_old_extremes_and_the_window()
    {
        WilliamsPercentR willr = new(3);
        willr.Update(Make.Bar(high: 1000m, low: 1m, close: 500m));
        willr.Update(Make.Bar(high: 1000m, low: 1m, close: 500m));
        willr.Update(Make.Bar(high: 1000m, low: 1m, close: 500m));

        willr.Reset();

        Assert.False(willr.HasInputs);
        Assert.False(willr.IsInitialized);
        Assert.Equal(0m, willr.Value);

        willr.Update(Make.Bar(high: 20m, low: 10m, close: 20m));
        Assert.False(willr.IsInitialized); // the old 1..1000 range is gone, but three new bars are not here yet
        willr.Update(Make.Bar(high: 20m, low: 10m, close: 20m));
        willr.Update(Make.Bar(high: 20m, low: 10m, close: 20m));

        Assert.Equal(0m, willr.Value); // close at the highest high of the new window
    }
}
