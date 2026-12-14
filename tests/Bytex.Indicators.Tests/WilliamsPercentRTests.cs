using Bytex.Core.Model.Primitives;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Williams %R: %R = (HH - C) / (HH - LL) * -100 over the period, where HH and LL are the highest high and the lowest
// low of the window. It reads -100 with the close at the period low and 0 with the close at the period high, so it is
// the stochastic %K measured downwards. A flat window has no position to report and reads as the -50 midpoint.
public class WilliamsPercentRTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // period 4
        // bar   H    L    C     HH   LL   %R = (HH - C) / (HH - LL) * -100
        // 1     10   8    9     -    -    not enough bars
        // 2     12   9    11    -    -    not enough bars
        // 3     11   7    8     -    -    not enough bars
        // 4     13   10   13    13   7    (13 - 13) / 6 =  0
        // 5     12   9    9     13   7    (13 - 9)  / 6 = -66.666...
        // 6     14   11   11    14   7    (14 - 11) / 7 = -42.857...
        WilliamsPercentR willr = new(4);

        willr.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        willr.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        willr.Update(Make.Bar(high: 11m, low: 7m, close: 8m));
        Assert.False(willr.IsInitialized);

        willr.Update(Make.Bar(high: 13m, low: 10m, close: 13m));
        Assert.True(willr.IsInitialized);
        Check.Close(0m, willr.Value);

        willr.Update(Make.Bar(high: 12m, low: 9m, close: 9m));
        Check.Close(-66.66666666666666666666666667m, willr.Value);

        willr.Update(Make.Bar(high: 14m, low: 11m, close: 11m));
        Check.Close(-42.85714285714285714285714286m, willr.Value);
    }

    [Fact]
    public void The_close_at_the_window_low_reads_minus_one_hundred()
    {
        WilliamsPercentR willr = new(2);
        willr.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        willr.Update(Make.Bar(high: 12m, low: 8m, close: 8m));

        Check.Close(-100m, willr.Value);
    }

    [Fact]
    public void A_flat_window_reads_the_midpoint_rather_than_dividing_by_zero()
    {
        WilliamsPercentR willr = new(3);
        for (int i = 0; i < 3; i++)
        {
            willr.Update(Make.Bar(high: 5m, low: 5m, close: 5m));
        }

        Assert.True(willr.IsInitialized);
        Check.Close(-50m, willr.Value);
    }

    [Fact]
    public void A_single_value_input_is_a_flat_window()
    {
        // Nothing about one price says where it sits in a range, so the reading is the midpoint, not a zero.
        WilliamsPercentR willr = new(2);
        willr.UpdateRaw(100m);
        willr.UpdateRaw(100m);

        Check.Close(-50m, willr.Value);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(14)]
    [InlineData(3)]
    public void From_the_first_textbook_value_on_it_matches_the_naive_reference(int period)
    {
        decimal?[] expected = Reference.WilliamsPercentR(Series.Bars, period);
        WilliamsPercentR willr = new(period);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            willr.Update(Make.Bar(Series.Bars[i]));
            Assert.Equal(expected[i] is not null, willr.IsInitialized);
            if (expected[i] is { } value)
            {
                Check.Close(value, willr.Value, because: $"index {i} of {period}");
            }
        }
    }

    [Fact]
    public void Reset_makes_a_replay_reproduce_the_first_run()
    {
        WilliamsPercentR willr = new(6);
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
    public void The_period_is_in_the_name_the_factory_gives_it()
    {
        WilliamsPercentR willr = new(WilliamsPercentR.DefaultPeriod);

        Assert.Equal("WILLR(14)", willr.Name);
        Assert.Equal("WILLR(9)", new BuiltinIndicatorFactory().Create("WILLR", new Dictionary<string, string> { ["period"] = "9" }).Name);
    }
}
