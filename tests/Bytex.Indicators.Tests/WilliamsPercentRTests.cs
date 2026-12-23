using Bytex.Core.Indicators;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Larry Williams' %R: %R = (HH - close) / (HH - LL) * -100 over `period` bars, so it runs from 0 (close at the
// highest high) to -100 (close at the lowest low). A zero range (HH == LL) is reported as the -50 midpoint, the same
// convention Stochastics uses for its 50 midpoint. The first textbook value needs `period` bars.
public class WilliamsPercentRTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // period = 3. The same bars as the Stochastics table, so each %R below is that table's %K minus 100.
        // bar   H   L   C    HH  LL   %R
        // 1     10  8   9    10  8    (10-9)/2  * -100 = -50       window not full yet
        // 2     12  9   11   12  8    (12-11)/4 * -100 = -25       window not full yet
        // 3     11  7   8    12  7    (12-8)/5  * -100 = -80
        // 4     13  10  13   13  7    (13-13)/6 * -100 = 0
        // 5     12  10  10   13  7    (13-10)/6 * -100 = -50
        // 6     12  11  11   13  10   (13-11)/3 * -100 = -66.67
        WilliamsPercentR willr = new(3);

        willr.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        Check.Close(-50m, willr.Value);
        Assert.False(willr.IsInitialized);

        willr.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        Check.Close(-25m, willr.Value);
        Assert.False(willr.IsInitialized);

        willr.Update(Make.Bar(high: 11m, low: 7m, close: 8m));
        Check.Close(-80m, willr.Value);
        Assert.True(willr.IsInitialized);

        willr.Update(Make.Bar(high: 13m, low: 10m, close: 13m));
        Check.Close(0m, willr.Value);

        willr.Update(Make.Bar(high: 12m, low: 10m, close: 10m));
        Check.Close(-50m, willr.Value);

        willr.Update(Make.Bar(high: 12m, low: 11m, close: 11m));
        Check.Close(-200m / 3m, willr.Value);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(14)]
    [InlineData(30)]
    public void From_the_first_textbook_value_it_matches_the_naive_reference(int period)
    {
        decimal?[] expected = Reference.WilliamsR(Series.Bars, period);
        WilliamsPercentR willr = new(period);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            willr.Update(Make.Bar(Series.Bars[i]));
            Assert.Equal(expected[i] is not null, willr.IsInitialized);
            if (expected[i] is { } value)
            {
                Check.Close(value, willr.Value, because: $"index {i}");
            }
        }
    }

    [Theory]
    [InlineData(3)]
    [InlineData(14)]
    public void It_is_the_fast_stochastic_percent_K_minus_100(int period)
    {
        // An independent cross-check against an indicator the suite already verifies: over the same window
        // %R = %K - 100, including the flat-window midpoint (50 - 100 = -50).
        WilliamsPercentR willr = new(period);
        Stochastics stoch = new(period, 1);

        foreach (Ohlcv row in Series.Bars)
        {
            willr.Update(Make.Bar(row));
            stoch.Update(Make.Bar(row));
            Check.Close(stoch.ValueK - 100m, willr.Value);
        }
    }

    [Fact]
    public void Every_value_stays_between_minus_100_and_0()
    {
        WilliamsPercentR willr = new(14);

        foreach (Ohlcv row in Series.Bars)
        {
            willr.Update(Make.Bar(row));
            Assert.InRange(willr.Value, -100m, 0m);
        }
    }

    [Fact]
    public void A_close_at_the_highest_high_reads_0_and_at_the_lowest_low_reads_minus_100()
    {
        WilliamsPercentR willr = new(2);
        willr.Update(Make.Bar(high: 20m, low: 10m, close: 15m));

        // Window: HH = 20, LL = 10. A close of 10 is the lowest low.
        willr.Update(Make.Bar(high: 18m, low: 12m, close: 10m));
        Check.Close(-100m, willr.Value);

        // Window: HH = 25, LL = 10. A close of 25 is the highest high.
        willr.Reset();
        willr.Update(Make.Bar(high: 20m, low: 10m, close: 15m));
        willr.Update(Make.Bar(high: 25m, low: 12m, close: 25m));
        Check.Close(0m, willr.Value);
    }

    [Fact]
    public void A_flat_window_reads_the_minus_50_midpoint_instead_of_dividing_by_zero()
    {
        WilliamsPercentR willr = new(3);

        willr.UpdateRaw(100m);
        willr.UpdateRaw(100m);
        willr.UpdateRaw(100m);

        Assert.True(willr.IsInitialized);
        Assert.Equal(-50m, willr.Value);
    }

    [Fact]
    public void A_bar_and_its_high_low_close_give_the_same_value()
    {
        WilliamsPercentR fromBars = new(5);
        WilliamsPercentR fromParts = new(5);

        foreach (Ohlcv row in Series.Bars)
        {
            fromBars.Update(Make.Bar(row));
            fromParts.Update(row.High, row.Low, row.Close);
            Assert.Equal(fromParts.Value, fromBars.Value);
            Assert.Equal(fromParts.IsInitialized, fromBars.IsInitialized);
        }
    }

    [Fact]
    public void Reset_forgets_the_window_and_replays_identically()
    {
        WilliamsPercentR willr = new(5);
        List<decimal> first = [];
        foreach (Ohlcv row in Series.Bars)
        {
            willr.Update(Make.Bar(row));
            first.Add(willr.Value);
        }

        willr.Reset();
        Assert.False(willr.IsInitialized);
        Assert.False(willr.HasInputs);
        Assert.Equal(0m, willr.Value);

        List<decimal> second = [];
        foreach (Ohlcv row in Series.Bars)
        {
            willr.Update(Make.Bar(row));
            second.Add(willr.Value);
        }

        Assert.Equal(first, second);
    }

    [Fact]
    public void The_factory_creates_it_by_name_with_its_period()
    {
        IIndicator created = new BuiltinIndicatorFactory().Create("WILLR", new Dictionary<string, string> { ["period"] = "10" });

        WilliamsPercentR willr = Assert.IsType<WilliamsPercentR>(created);
        Assert.Equal(10, willr.Period);
        Assert.Equal("WILLR(10)", willr.Name);
    }

    [Fact]
    public void The_default_period_is_14()
    {
        Assert.Equal(14, new WilliamsPercentR().Period);
    }
}
