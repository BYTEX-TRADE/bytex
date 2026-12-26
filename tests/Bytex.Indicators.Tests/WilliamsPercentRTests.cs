using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

public class WilliamsPercentRTests
{
    [Fact]
    public void The_default_period_includes_fourteen_bars()
    {
        WilliamsPercentR willr = new();
        Assert.Equal(14, willr.Period);
        for (int i = 1; i <= 14; i++)
        {
            Assert.False(willr.IsInitialized);
            willr.Update(high: i + 1m, low: i, close: i);
        }

        Assert.True(willr.IsInitialized);
        Check.Close(-100m / 14m, willr.Value); // Close 14 is one point below the high in the range 1–15.
    }

    [Fact]
    public void The_first_complete_window_reads_minus_75_on_bar_three()
    {
        WilliamsPercentR willr = new(3);
        willr.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        Assert.True(willr.HasInputs);
        Assert.False(willr.IsInitialized);
        Assert.Equal(-50m, willr.Value);

        willr.Update(Make.Bar(high: 12m, low: 9m, close: 10m));
        Assert.False(willr.IsInitialized);
        Assert.Equal(-50m, willr.Value);

        willr.Update(Make.Bar(high: 11m, low: 8m, close: 9m));
        Assert.True(willr.IsInitialized);
        Assert.Equal(-75m, willr.Value); // 9 is 3 points below 12 in the 4-point range 8–12.
    }

    [Fact]
    public void The_old_high_and_low_leave_on_separate_bars()
    {
        // Hold the close at 13 so only the rolling extremes change.
        WilliamsPercentR willr = new(3);
        willr.Update(Make.Bar(high: 20m, low: 10m, close: 13m));
        willr.Update(Make.Bar(high: 15m, low: 4m, close: 13m));
        willr.Update(Make.Bar(high: 16m, low: 8m, close: 13m));
        Assert.Equal(-43.75m, willr.Value); // 4–20, down 7/16

        willr.Update(Make.Bar(high: 14m, low: 9m, close: 13m));
        Assert.Equal(-25m, willr.Value); // 4–16, down 3/12

        willr.Update(Make.Bar(high: 15m, low: 10m, close: 13m));
        Assert.Equal(-37.5m, willr.Value); // 8–16, down 3/8
    }

    [Fact]
    public void A_close_at_a_new_high_reads_zero_and_at_a_new_low_reads_minus_100()
    {
        WilliamsPercentR willr = new(2);
        willr.Update(Make.Bar(high: 10m, low: 5m, close: 7m));

        willr.Update(Make.Bar(high: 12m, low: 6m, close: 12m));
        Assert.Equal(0m, willr.Value);

        willr.Update(Make.Bar(high: 11m, low: 4m, close: 4m));
        Assert.Equal(-100m, willr.Value);
    }

    [Fact]
    public void A_flat_window_reads_minus_50_and_recovers_when_the_range_reopens()
    {
        WilliamsPercentR willr = new(2);
        willr.Update(Make.Bar(high: 12m, low: 8m, close: 10m));
        willr.Update(Make.Bar(high: 9m, low: 9m, close: 9m));
        Assert.Equal(-75m, willr.Value);

        willr.Update(Make.Bar(high: 9m, low: 9m, close: 9m));
        Assert.True(willr.IsInitialized);
        Assert.Equal(-50m, willr.Value);

        willr.Update(Make.Bar(high: 13m, low: 11m, close: 12m));
        Assert.Equal(-25m, willr.Value); // 9–13, down 1/4
    }

    [Fact]
    public void Period_one_uses_only_the_current_bar_even_for_large_ranges()
    {
        WilliamsPercentR willr = new(1);
        willr.Update(high: 1e27m, low: 0m, close: 2.5e26m);
        Assert.True(willr.IsInitialized);
        Assert.Equal(-75m, willr.Value);

        willr.Update(high: 10.5m, low: 8.5m, close: 10.25m);
        Assert.Equal(-12.5m, willr.Value); // down 0.25 of 2
    }

    [Fact]
    public void Reset_discards_both_extremes_and_raw_prices_start_a_new_window()
    {
        WilliamsPercentR willr = new(3);
        willr.Update(100m, 1m, 50m);
        willr.Update(80m, 2m, 40m);
        willr.Update(60m, 3m, 30m);
        willr.Reset();

        Assert.False(willr.HasInputs);
        Assert.False(willr.IsInitialized);
        Assert.Equal(0m, willr.Value);

        willr.UpdateRaw(10m);
        Assert.Equal(-50m, willr.Value);
        willr.UpdateRaw(18m);
        Assert.False(willr.IsInitialized);
        Assert.Equal(0m, willr.Value);
        willr.UpdateRaw(12m);
        Assert.True(willr.IsInitialized);
        Assert.Equal(-75m, willr.Value); // 10–18, down 6/8
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_period_below_one_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>("period", () => new WilliamsPercentR(period));
    }
}
