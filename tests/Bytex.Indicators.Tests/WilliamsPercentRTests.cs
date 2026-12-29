using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Williams %R = -100 * (HH - close) / (HH - LL) over the last `period` bars, current bar included.
// 0 at the highest high, -100 at the lowest low. A flat window (HH == LL) reads -50.
public class WilliamsPercentRTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // period = 3
        // bar   H   L   C    HH  LL   %R
        // 1     10  8   9    -   -    warm-up, not initialized
        // 2     12  9   10   -   -    warm-up, not initialized
        // 3     11  8   9    12  8    -100 * (12 - 9) / 4 = -75
        // 4     13  10  13   13  8    close at HH         = 0
        // 5     12  10  10   13  8    -100 * (13 - 10) / 5 = -60
        // 6     11  9   9    13  9    close at LL         = -100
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

        willr.Update(Make.Bar(high: 11m, low: 9m, close: 9m));
        Check.Close(-100m, willr.Value);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(14)]
    [InlineData(28)]
    public void From_the_first_full_window_on_it_matches_the_naive_reference(int period)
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

            // Independent reference: plain max/min over the window, no shared code with the indicator.
            decimal highest = decimal.MinValue;
            decimal lowest = decimal.MaxValue;
            for (int j = i - period + 1; j <= i; j++)
            {
                highest = Math.Max(highest, Series.Bars[j].High);
                lowest = Math.Min(lowest, Series.Bars[j].Low);
            }

            decimal range = highest - lowest;
            decimal expected = range == 0m ? -50m : -100m * (highest - Series.Bars[i].Close) / range;
            Assert.True(willr.IsInitialized);
            Check.Close(expected, willr.Value, because: $"index {i}");
            Assert.InRange(willr.Value, -100m, 0m);
        }
    }

    [Fact]
    public void A_flat_window_reads_the_middle()
    {
        WilliamsPercentR willr = new(3);
        willr.Update(Make.Bar(high: 10m, low: 10m, close: 10m));
        willr.Update(Make.Bar(high: 10m, low: 10m, close: 10m));
        willr.Update(Make.Bar(high: 10m, low: 10m, close: 10m));
        Assert.True(willr.IsInitialized);
        Check.Close(-50m, willr.Value);
    }

    [Fact]
    public void Reset_clears_the_window()
    {
        WilliamsPercentR willr = new(2);
        willr.Update(Make.Bar(high: 12m, low: 8m, close: 9m));
        willr.Update(Make.Bar(high: 12m, low: 8m, close: 9m));
        Assert.True(willr.IsInitialized);

        willr.Reset();
        Assert.False(willr.HasInputs);
        Assert.False(willr.IsInitialized);
        Check.Close(0m, willr.Value);

        willr.Update(Make.Bar(high: 10m, low: 10m, close: 10m));
        Assert.False(willr.IsInitialized);
    }

    [Fact]
    public void The_factory_creates_it_as_WILLR()
    {
        BuiltinIndicatorFactory factory = new();
        Assert.Contains("WILLR", factory.Names);
        WilliamsPercentR willr = Assert.IsType<WilliamsPercentR>(
            factory.Create("WILLR", new Dictionary<string, string> { ["period"] = "3" }));
        willr.Update(10m, 8m, 9m);
        willr.Update(12m, 9m, 10m);
        willr.Update(11m, 8m, 9m);
        Check.Close(-75m, willr.Value);
    }

    [Fact]
    public void A_period_below_one_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new WilliamsPercentR(0));
    }
}
