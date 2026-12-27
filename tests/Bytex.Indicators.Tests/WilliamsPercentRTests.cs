using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Williams %R: %R = (HH - close) / (HH - LL) * -100 over the trailing period, HH/LL taken from the highs and lows.
// The first textbook value needs a full window, i.e. period bars. A flat window (HH == LL) reads as the -50 midpoint.
public class WilliamsPercentRTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // period = 3
        // bar   H   L   C    HH  LL   %R = (HH - C) / (HH - LL) * -100
        // 1     10  8   9
        // 2     12  9   11
        // 3     11  7   8    12  7    (12 - 8)  / 5 * -100 = -80
        // 4     13  10  13   13  7    (13 - 13) / 6 * -100 =   0
        // 5     12  10  10   13  7    (13 - 10) / 6 * -100 = -50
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

    [Theory]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(14)]
    public void From_the_first_textbook_value_on_it_matches_the_naive_reference(int period)
    {
        decimal?[] expected = Reference.WilliamsPercentR(Series.Bars, period);
        WilliamsPercentR willr = new(period);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            willr.Update(Make.Bar(Series.Bars[i]));
            if (expected[i] is { } value)
            {
                Assert.True(willr.IsInitialized, $"not initialized at index {i}, where the textbook value exists");
                Check.Close(value, willr.Value, because: $"index {i}");
            }
        }
    }

    [Fact]
    public void It_is_not_initialized_before_the_window_has_filled()
    {
        WilliamsPercentR willr = new(4);
        for (int i = 1; i <= 3; i++)
        {
            willr.Update(Make.Bar(Series.Bars[i]));
            Assert.False(willr.IsInitialized, $"initialized after {i} bars");
        }

        willr.Update(Make.Bar(Series.Bars[4]));
        Assert.True(willr.IsInitialized);
    }

    [Fact]
    public void A_flat_window_reads_as_the_midpoint()
    {
        WilliamsPercentR willr = new(2);
        willr.Update(Make.Bar(high: 5m, low: 5m, close: 5m));
        willr.Update(Make.Bar(high: 5m, low: 5m, close: 5m));

        Assert.True(willr.IsInitialized);
        Check.Close(-50m, willr.Value);
    }

    [Fact]
    public void The_close_at_the_window_high_reads_zero_and_at_the_window_low_reads_minus_one_hundred()
    {
        WilliamsPercentR willr = new(2);
        willr.Update(Make.Bar(high: 10m, low: 8m, close: 9m));

        willr.Update(Make.Bar(high: 12m, low: 9m, close: 12m));
        Check.Close(0m, willr.Value);

        willr.Update(Make.Bar(high: 11m, low: 9m, close: 9m));
        Check.Close(-100m, willr.Value);
    }

    [Fact]
    public void Reset_replays_identically()
    {
        WilliamsPercentR willr = new(5);
        decimal[] first = new decimal[Series.Bars.Length];
        for (int i = 0; i < Series.Bars.Length; i++)
        {
            willr.Update(Make.Bar(Series.Bars[i]));
            first[i] = willr.Value;
        }

        willr.Reset();
        Assert.False(willr.HasInputs);
        Assert.False(willr.IsInitialized);
        Assert.Equal(0m, willr.Value);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            willr.Update(Make.Bar(Series.Bars[i]));
            Assert.Equal(first[i], willr.Value);
        }
    }

    [Fact]
    public void A_period_below_one_is_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new WilliamsPercentR(0));
    }
}
