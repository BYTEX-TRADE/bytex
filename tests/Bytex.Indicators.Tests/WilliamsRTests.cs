using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Williams %R = -100 * (highest high - close) / (highest high - lowest low) over the last N bars.
// It is the mirror image of %K: 0 with the close at the window high, -100 with the close at the window low.
public class WilliamsRTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // N = 4
        // H   L    C      highest  lowest  close   %R
        // 10  8    9
        // 11  9    10
        // 12  10   11
        // 11  9    10.5   12       8       10.5    -100 * 1.5 / 4  = -37.5
        // 13  11   12     13       9       12      -100 * 1 / 4    = -25
        // 12  8    8.5    13       8       8.5     -100 * 4.5 / 5  = -90
        WilliamsR williams = new(4);
        williams.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        williams.Update(Make.Bar(high: 11m, low: 9m, close: 10m));
        williams.Update(Make.Bar(high: 12m, low: 10m, close: 11m));
        Assert.False(williams.IsInitialized);
        Assert.True(williams.HasInputs);

        williams.Update(Make.Bar(high: 11m, low: 9m, close: 10.5m));
        Assert.True(williams.IsInitialized);
        Assert.Equal(-37.5m, williams.Value);

        williams.Update(Make.Bar(high: 13m, low: 11m, close: 12m));
        Assert.Equal(-25m, williams.Value);

        williams.Update(Make.Bar(high: 12m, low: 8m, close: 8.5m));
        Assert.Equal(-90m, williams.Value);
    }

    [Fact]
    public void A_close_at_the_window_extremes_reads_zero_and_minus_one_hundred()
    {
        WilliamsR williams = new(3);
        williams.Update(Make.Bar(high: 10m, low: 9m, close: 10m));
        williams.Update(Make.Bar(high: 11m, low: 10m, close: 10.5m));
        williams.Update(Make.Bar(high: 12m, low: 10m, close: 12m));
        Assert.Equal(0m, williams.Value);

        williams.Update(Make.Bar(high: 11m, low: 8m, close: 8m));
        Assert.Equal(-100m, williams.Value);
    }

    [Fact]
    public void A_flat_window_reads_the_neutral_middle()
    {
        WilliamsR williams = new(3);
        for (int i = 0; i < 3; i++)
        {
            williams.Update(Make.Bar(high: 50m, low: 50m, close: 50m));
        }

        Assert.True(williams.IsInitialized);
        Assert.Equal(-50m, williams.Value);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(14)]
    public void Values_match_the_naive_reference_on_the_bar_series(int period)
    {
        WilliamsR williams = new(period);
        for (int i = 0; i < Series.Bars.Length; i++)
        {
            williams.Update(Make.Bar(Series.Bars[i]));

            decimal highest = decimal.MinValue;
            decimal lowest = decimal.MaxValue;
            for (int j = Math.Max(0, i - period + 1); j <= i; j++)
            {
                highest = Math.Max(highest, Series.Bars[j].High);
                lowest = Math.Min(lowest, Series.Bars[j].Low);
            }

            decimal range = highest - lowest;
            decimal expected = range == 0m ? -50m : -100m * (highest - Series.Bars[i].Close) / range;
            Assert.True(Math.Abs(expected - williams.Value) <= 0.000001m, $"bar {i}: expected {expected}, got {williams.Value}");
        }
    }

    [Fact]
    public void Raw_updates_treat_the_value_as_high_low_and_close_of_its_own_bar()
    {
        // A single raw value is a flat bar, so its own window has no range and reads neutral.
        WilliamsR williams = new(2);
        williams.UpdateRaw(10m);
        Assert.True(williams.HasInputs);
        Assert.False(williams.IsInitialized);
        Assert.Equal(-50m, williams.Value);

        // Two raw values are two flat bars: the newer one is the window high, so the close sits at the top.
        williams.UpdateRaw(11m);
        Assert.True(williams.IsInitialized);
        Assert.Equal(0m, williams.Value);
    }

    [Fact]
    public void Reset_clears_the_window()
    {
        WilliamsR williams = new(2);
        williams.Update(Make.Bar(high: 10m, low: 9m, close: 10m));
        williams.Update(Make.Bar(high: 11m, low: 10m, close: 10m));
        Assert.True(williams.IsInitialized);

        williams.Reset();
        Assert.False(williams.IsInitialized);
        Assert.False(williams.HasInputs);
        Assert.Equal(0m, williams.Value);

        williams.Update(Make.Bar(high: 5m, low: 4m, close: 4.5m));
        Assert.False(williams.IsInitialized);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_period_below_one_is_refused(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new WilliamsR(period));
    }

    [Fact]
    public void The_name_carries_the_period()
    {
        Assert.Equal("WILLR(7)", new WilliamsR(7).Name);
        Assert.Equal("WILLR(14)", new WilliamsR().Name);
    }

    [Fact]
    public void The_factory_builds_it_by_name()
    {
        BuiltinIndicatorFactory factory = new();
        WilliamsR williams = Assert.IsType<WilliamsR>(factory.Create("WILLR", new Dictionary<string, string> { ["period"] = "21" }));
        Assert.Equal("WILLR(21)", williams.Name);
    }
}
