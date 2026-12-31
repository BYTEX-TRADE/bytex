using Bytex.Core.Indicators;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Williams %R = (HH - close) / (HH - LL) * -100 over the last `period` bars, so it
// runs from -100 (close on the period low) to 0 (close on the period high).
// A zero range (HH == LL) is reported as the -50 midpoint, mirroring Stochastics' 50.
public class WilliamsPercentRTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // period = 3
        // bar   H   L   C    HH  LL   %R
        // 1     10  8   9
        // 2     12  9   11
        // 3     11  7   8    12  7    (12 - 8)  / 5 * -100 = -80
        // 4     13  10  13   13  7    (13 - 13) / 6 * -100 = 0
        // 5     12  10  10   13  7    (13 - 10) / 6 * -100 = -50
        // 6     12  9   9    13  9    (13 - 9)  / 4 * -100 = -100
        WilliamsPercentR willr = new(3);
        willr.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        Assert.False(willr.IsInitialized);
        willr.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        Assert.False(willr.IsInitialized);

        willr.Update(Make.Bar(high: 11m, low: 7m, close: 8m));
        Assert.True(willr.IsInitialized);
        Assert.Equal(-80m, willr.Value);

        willr.Update(Make.Bar(high: 13m, low: 10m, close: 13m));
        Assert.Equal(0m, willr.Value);

        willr.Update(Make.Bar(high: 12m, low: 10m, close: 10m));
        Assert.Equal(-50m, willr.Value);

        willr.Update(Make.Bar(high: 12m, low: 9m, close: 9m));
        Assert.Equal(-100m, willr.Value);
    }

    [Fact]
    public void The_starter_issue_example_gives_minus_75()
    {
        // Period 3, (high, low, close) = (10, 8, 9), (12, 9, 10), (11, 8, 9):
        // the range is 8-12 and the close is 9, so -100 * (12 - 9) / (12 - 8) = -75.
        // The current bar is in the window, but here it sets neither extreme.
        WilliamsPercentR willr = new(3);
        willr.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        Assert.True(willr.HasInputs);
        Assert.False(willr.IsInitialized);
        willr.Update(Make.Bar(high: 12m, low: 9m, close: 10m));
        Assert.False(willr.IsInitialized);

        willr.Update(Make.Bar(high: 11m, low: 8m, close: 9m));

        Assert.True(willr.IsInitialized);
        Assert.Equal(-75m, willr.Value);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(14)]
    public void Every_value_matches_the_naive_reference_and_initializes_on_the_periodth_bar(int period)
    {
        decimal?[] expected = Reference.WilliamsPercentR(Series.Bars, period);
        WilliamsPercentR willr = new(period);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            willr.Update(Make.Bar(Series.Bars[i]));

            Assert.True(willr.HasInputs, $"index {i}");
            Assert.Equal(i >= period - 1, willr.IsInitialized);
            if (expected[i] is { } value)
            {
                Check.Close(value, willr.Value, because: $"index {i}");
                Assert.InRange(willr.Value, -100m, 0m);
            }
        }
    }

    [Fact]
    public void A_period_of_one_measures_only_the_current_bar()
    {
        // The smallest accepted period: the window is the current bar alone, so it
        // initializes at once and each new bar evicts the previous range entirely.
        // (12 - 11) / (12 - 8) * -100 = -25, then the close on the low gives -100
        // even though the previous bar's range was the same 8-12.
        WilliamsPercentR willr = new(1);

        willr.Update(Make.Bar(high: 12m, low: 8m, close: 11m));
        Assert.True(willr.IsInitialized);
        Assert.Equal(-25m, willr.Value);

        willr.Update(Make.Bar(high: 12m, low: 8m, close: 8m));
        Assert.Equal(-100m, willr.Value);
    }

    [Fact]
    public void A_fractional_value_matches_the_hand_derived_fraction()
    {
        // HH = 10, LL = 1, close = 7: (10 - 7) / (10 - 1) * -100 = -100/3 = -33.333...
        WilliamsPercentR willr = new(2);
        willr.Update(Make.Bar(high: 10m, low: 4m, close: 6m));
        willr.Update(Make.Bar(high: 8m, low: 1m, close: 7m));

        Check.Close(-100m / 3m, willr.Value);
    }

    [Fact]
    public void Old_extremes_leave_the_window()
    {
        // After the first bar (H 100, L 0) rolls out of a 2-bar window, only
        // H 12 / L 10 and H 11 / L 9 remain: (12 - 9) / (12 - 9) * -100 = -100.
        // If the old extremes survived it would read (100 - 9) / 100 * -100 = -91.
        WilliamsPercentR willr = new(2);
        willr.Update(Make.Bar(high: 100m, low: 0m, close: 50m));
        willr.Update(Make.Bar(high: 12m, low: 10m, close: 11m));
        willr.Update(Make.Bar(high: 11m, low: 9m, close: 9m));

        Assert.Equal(-100m, willr.Value);
    }

    [Fact]
    public void A_zero_range_gives_the_midpoint_instead_of_dividing_by_zero()
    {
        WilliamsPercentR willr = new(3);
        for (int i = 0; i < 3; i++)
        {
            willr.Update(Make.Bar(high: 100m, low: 100m, close: 100m));
        }

        Assert.True(willr.IsInitialized);
        Assert.Equal(-50m, willr.Value);

        // Once the market moves the convention no longer applies: the window is
        // now highs 100, 100, 110 and lows 100, 100, 100, and the close is on
        // the highest high, so the reading is 0 rather than stuck at -50.
        willr.Update(Make.Bar(high: 110m, low: 100m, close: 110m));
        Assert.Equal(0m, willr.Value);
    }

    [Fact]
    public void Raw_values_are_treated_as_bars_with_high_low_and_close_equal()
    {
        // Values 10, 20, 15: HH = 20, LL = 10, close = 15, so (20 - 15) / 10 * -100 = -50.
        WilliamsPercentR willr = new(3);
        foreach (decimal v in new[] { 10m, 20m, 15m })
        {
            willr.UpdateRaw(v);
        }

        Assert.Equal(-50m, willr.Value);

        willr.UpdateRaw(20m); // window 20, 15, 20: close on the high
        Assert.Equal(0m, willr.Value);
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

        // (20 - 20) / (20 - 10) * -100 = 0; the old 1..1000 range would give about -98.
        willr.Update(Make.Bar(high: 20m, low: 10m, close: 20m));
        Assert.True(willr.HasInputs);
        Assert.Equal(0m, willr.Value);
        Assert.False(willr.IsInitialized);

        // A full window after the reset initializes again on the new bars alone:
        // HH 20, LL 10, close 10, so the close is on the lowest low.
        willr.Update(Make.Bar(high: 20m, low: 10m, close: 10m));
        Assert.True(willr.IsInitialized);
        Assert.Equal(-100m, willr.Value);
    }

    [Fact]
    public void The_factory_builds_it_by_name_with_the_conventional_default()
    {
        BuiltinIndicatorFactory factory = new();

        IIndicator indicator = factory.Create("WILLR", new Dictionary<string, string>());
        WilliamsPercentR willr = Assert.IsType<WilliamsPercentR>(indicator);
        Assert.Equal("WILLR(14)", willr.Name);
        Assert.Equal(14, willr.Period);

        IIndicator custom = factory.Create("willr", new Dictionary<string, string> { ["period"] = "5" });
        WilliamsPercentR customWillr = Assert.IsType<WilliamsPercentR>(custom);
        Assert.Equal("WILLR(5)", customWillr.Name);
        Assert.Equal(5, customWillr.Period);

        // The parameter is the warm-up length, not just a label: four bars of
        // high 10 / low 0 / close 5 leave it uninitialized, the fifth fills the
        // window and reads (10 - 5) / (10 - 0) * -100 = -50.
        for (int i = 0; i < 4; i++)
        {
            customWillr.Update(Make.Bar(high: 10m, low: 0m, close: 5m));
        }

        Assert.False(customWillr.IsInitialized);
        customWillr.Update(Make.Bar(high: 10m, low: 0m, close: 5m));
        Assert.True(customWillr.IsInitialized);
        Assert.Equal(-50m, customWillr.Value);
    }
}
