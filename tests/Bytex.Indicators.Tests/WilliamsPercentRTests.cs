using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Williams %R = -100 * (highestHigh - close) / (highestHigh - lowestLow)
// over the last `period` bars including the current one. Expected values
// below are worked out by hand from that formula, not read off the code.
public class WilliamsPercentRTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // period = 3
        // bar  H   L   C   HH  LL   %R
        // 3    11  8   9   12  8    -100 * (12 - 9)  / 4 = -75
        // 4    13  10  13  13  8    -100 * (13 - 13) / 5 = 0     (close at highest high)
        // 5    12  10  10  13  8    -100 * (13 - 10) / 5 = -60
        // 6    9   7   7   13  7    -100 * (13 - 7)  / 6 = -100  (close at lowest low)
        WilliamsPercentR willr = new(3);
        willr.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        Assert.False(willr.IsInitialized);
        willr.Update(Make.Bar(high: 12m, low: 9m, close: 10m));
        Assert.False(willr.IsInitialized);

        willr.Update(Make.Bar(high: 11m, low: 8m, close: 9m));
        Assert.True(willr.IsInitialized);
        Check.Close(-75m, willr.Value);

        willr.Update(Make.Bar(high: 13m, low: 10m, close: 13m));
        Check.Close(0m, willr.Value);

        willr.Update(Make.Bar(high: 12m, low: 10m, close: 10m));
        Check.Close(-60m, willr.Value);

        willr.Update(Make.Bar(high: 9m, low: 7m, close: 7m));
        Check.Close(-100m, willr.Value);
    }

    [Fact]
    public void Flat_window_reads_the_middle()
    {
        WilliamsPercentR willr = new(2);
        willr.Update(Make.Bar(high: 10m, low: 10m, close: 10m));
        willr.Update(Make.Bar(high: 10m, low: 10m, close: 10m));
        Assert.True(willr.IsInitialized);
        Check.Close(-50m, willr.Value);
    }

    [Fact]
    public void Period_one_reads_where_the_close_sits_in_its_own_bar()
    {
        WilliamsPercentR willr = new(1);
        willr.Update(Make.Bar(high: 10m, low: 6m, close: 9m));
        Assert.True(willr.IsInitialized);
        Check.Close(-25m, willr.Value);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(14)]
    public void Matches_a_naive_reference_over_the_shared_series(int period)
    {
        WilliamsPercentR willr = new(period);
        for (int i = 0; i < Series.Bars.Length; i++)
        {
            willr.Update(Make.Bar(Series.Bars[i]));
            if (i + 1 < period)
            {
                Assert.False(willr.IsInitialized);
                continue;
            }

            decimal highest = Series.Bars.Skip(i + 1 - period).Take(period).Max(b => b.High);
            decimal lowest = Series.Bars.Skip(i + 1 - period).Take(period).Min(b => b.Low);
            decimal expected = highest == lowest
                ? -50m
                : -100m * (highest - Series.Bars[i].Close) / (highest - lowest);
            Check.Close(expected, willr.Value, because: $"index {i}");
        }
    }

    [Fact]
    public void Reset_clears_the_window()
    {
        WilliamsPercentR willr = new(2);
        willr.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        willr.Update(Make.Bar(high: 12m, low: 9m, close: 12m));
        Check.Close(0m, willr.Value);

        willr.Reset();
        Assert.False(willr.HasInputs);
        Assert.False(willr.IsInitialized);
        Check.Close(0m, willr.Value);

        willr.Update(Make.Bar(high: 5m, low: 5m, close: 5m));
        Assert.False(willr.IsInitialized);
        willr.Update(Make.Bar(high: 5m, low: 5m, close: 5m));
        Check.Close(-50m, willr.Value);
    }

    [Fact]
    public void Period_below_one_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new WilliamsPercentR(0));
    }

    [Fact]
    public void Factory_creates_it_by_name()
    {
        BuiltinIndicatorFactory factory = new();
        WilliamsPercentR willr = Assert.IsType<WilliamsPercentR>(
            factory.Create("WILLR", new Dictionary<string, string> { ["period"] = "3" }));
        Assert.Equal(3, willr.Period);
        Assert.Equal("WILLR(3)", willr.Name);
    }
}
