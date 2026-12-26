using Bytex.Core.Indicators;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Williams %R: −100 × (highestHigh − close) / (highestHigh − lowestLow) over the last `period` bars,
// the current bar included. The window is warm when it is full (bar `period`); a flat window reads −50.
public class WilliamsPercentRTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // period 3; expected values derived by hand, not from the implementation.
        // bar   H    L    C     HH   LL   range   -100 * (HH - C) / range
        // 1     10   8    9     10   8     2      -100 * (10 - 9) / 2  =  -50   (not full yet)
        // 2     12   9    10    12   8     4      -100 * (12 - 10) / 4 =  -50   (not full yet)
        // 3     11   8    9     12   8     4      -100 * (12 - 9) / 4  = -75
        // 4     13   9    13    13   8     5      -100 * (13 - 13) / 5 =   0
        // 5     12   7    7     13   7     6      -100 * (13 - 7) / 6  = -100
        WilliamsPercentR willr = new(3);

        // A partly filled window still reports over the bars it holds, but is not ready yet.
        willr.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        Assert.True(willr.HasInputs);
        Assert.False(willr.IsInitialized);
        Check.Close(-50m, willr.Value);

        willr.Update(Make.Bar(high: 12m, low: 9m, close: 10m));
        Assert.False(willr.IsInitialized);
        Check.Close(-50m, willr.Value);

        willr.Update(Make.Bar(high: 11m, low: 8m, close: 9m));
        Assert.True(willr.IsInitialized);
        Check.Close(-75m, willr.Value);

        willr.Update(Make.Bar(high: 13m, low: 9m, close: 13m));
        Check.Close(0m, willr.Value);

        willr.Update(Make.Bar(high: 12m, low: 7m, close: 7m));
        Check.Close(-100m, willr.Value);
    }

    [Fact]
    public void A_close_at_the_highest_high_reads_zero_and_a_close_at_the_lowest_low_reads_minus_hundred()
    {
        WilliamsPercentR willr = new(2);
        willr.Update(Make.Bar(high: 20m, low: 10m, close: 15m));
        willr.Update(Make.Bar(high: 22m, low: 12m, close: 22m));

        Assert.True(willr.IsInitialized);
        Check.Close(0m, willr.Value);

        willr.Update(Make.Bar(high: 21m, low: 11m, close: 11m));
        Check.Close(-100m, willr.Value);
    }

    [Fact]
    public void A_flat_window_reads_the_middle_of_the_range_minus_fifty()
    {
        WilliamsPercentR willr = new(3);
        willr.Update(Make.Bar(high: 100m, low: 100m, close: 100m));
        willr.Update(Make.Bar(high: 100m, low: 100m, close: 100m));
        willr.Update(Make.Bar(high: 100m, low: 100m, close: 100m));

        Assert.True(willr.IsInitialized);
        Check.Close(-50m, willr.Value);
    }

    [Fact]
    public void The_current_bar_is_part_of_the_window()
    {
        // Two quiet bars, then a bar that makes a new high and closes at it: the new high is in the window at once.
        WilliamsPercentR willr = new(3);
        willr.Update(Make.Bar(high: 10m, low: 9m, close: 9.5m));
        willr.Update(Make.Bar(high: 10m, low: 9m, close: 9.8m));
        willr.Update(Make.Bar(high: 11m, low: 9m, close: 11m));

        Assert.True(willr.IsInitialized);
        Check.Close(0m, willr.Value);
    }

    [Fact]
    public void It_refuses_inputs_that_carry_no_high_and_low()
    {
        WilliamsPercentR willr = new(3);
        Assert.Throws<NotSupportedException>(() => willr.UpdateRaw(100m));
        Assert.Throws<NotSupportedException>(() => willr.Update(Make.Quote(bid: 99m, ask: 101m)));
        Assert.Throws<NotSupportedException>(() => willr.Update(Make.Trade(100m)));
        Assert.False(willr.HasInputs);
        Assert.False(willr.IsInitialized);
    }

    [Fact]
    public void A_period_below_one_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new WilliamsPercentR(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new WilliamsPercentR(-5));
    }

    [Fact]
    public void Reset_returns_the_indicator_to_a_state_that_replays_exactly()
    {
        WilliamsPercentR willr = new(3);
        List<decimal> first = [];
        foreach (Ohlcv bar in Series.Bars)
        {
            willr.Update(Make.Bar(bar));
            first.Add(willr.Value);
        }

        willr.Reset();
        Assert.False(willr.HasInputs);
        Assert.False(willr.IsInitialized);
        Assert.Equal(0m, willr.Value);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            willr.Update(Make.Bar(Series.Bars[i]));
            Assert.Equal(first[i], willr.Value);
            Assert.True(willr.HasInputs);
        }
    }

    [Fact]
    public void The_factory_creates_it_under_WILLR_with_its_default_period()
    {
        BuiltinIndicatorFactory factory = new();
        IIndicator indicator = factory.Create("WILLR", new Dictionary<string, string>());

        WilliamsPercentR willr = Assert.IsType<WilliamsPercentR>(indicator);
        Assert.Equal(14, willr.Period);
        Assert.Equal("WILLR(14)", willr.Name);
    }
}
