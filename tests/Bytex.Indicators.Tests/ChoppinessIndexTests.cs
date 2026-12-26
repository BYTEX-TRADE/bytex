using System.Globalization;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Choppiness Index (Dreiss): 100 * log10(sum(TR) / (highestHigh - lowestLow)) / log10(period),
// for period >= 2, using previous close in true range from bar 2 onward and high - low on bar 1.
public class ChoppinessIndexTests
{
    [Fact]
    public void Worked_example_trending_bars_give_zero()
    {
        // Period 2, (H, L, C) = (2, 1, 2), (3, 2, 3):
        // TR1 = 1, TR2 = max(1, |3-2|, |2-2|) = 1, sum(TR) = 2, range = 3 - 1 = 2 -> ratio = 1 -> CHOP = 0.
        ChoppinessIndex chop = new(2);

        chop.Update(Make.Bar(high: 2m, low: 1m, close: 2m));
        Assert.True(chop.HasInputs);
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        chop.Update(Make.Bar(high: 3m, low: 2m, close: 3m));
        Assert.True(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);
    }

    [Fact]
    public void Worked_example_identical_overlapping_bars_give_one_hundred()
    {
        // Period 2, two repetitions of (2, 0, 1):
        // TR1 = 2, TR2 = max(2, |2-1|, |0-1|) = 2, sum(TR) = 4, range = 2 - 0 = 2 -> ratio = 2 -> CHOP = 100.
        ChoppinessIndex chop = new(2);

        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        Assert.False(chop.IsInitialized);

        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        Assert.True(chop.IsInitialized);
        Assert.Equal(100m, chop.Value);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(14)]
    [InlineData(21)]
    public void Values_match_the_naive_reference_on_the_bar_series(int period)
    {
        decimal?[] want = Reference.ChoppinessIndex(Series.Bars, period);
        ChoppinessIndex chop = new(period);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            chop.Update(Make.Bar(Series.Bars[i]));
            Assert.Equal(want[i].HasValue, chop.IsInitialized);
            if (want[i] is { } expected)
            {
                Check.Close(expected, chop.Value, 0.000000000000000001m, because: $"period={period}, index={i}");
            }
        }
    }

    [Fact]
    public void It_becomes_initialized_on_exactly_the_Nth_bar()
    {
        ChoppinessIndex chop = new(5);
        Assert.False(chop.HasInputs);

        for (int i = 0; i < 4; i++)
        {
            chop.Update(Make.Bar(Series.Bars[i]));
            Assert.True(chop.HasInputs);
            Assert.False(chop.IsInitialized, $"after {i + 1} bars");
            Assert.Equal(0m, chop.Value);
        }

        chop.Update(Make.Bar(Series.Bars[4]));
        Assert.True(chop.IsInitialized);
    }

    [Fact]
    public void Flat_zero_range_bars_report_zero_and_recover_cleanly()
    {
        ChoppinessIndex chop = new(3);
        for (int i = 0; i < 5; i++)
        {
            chop.Update(Make.Bar(high: 50m, low: 50m, close: 50m));
        }

        Assert.True(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        // Once range returns over a full window of overlapping bars, CHOP recovers to 100.
        for (int i = 0; i < 3; i++)
        {
            chop.Update(Make.Bar(high: 52m, low: 50m, close: 51m));
        }

        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void Inter_bar_gap_uses_previous_close_and_produces_exact_unclamped_formula_value()
    {
        // Bar 1: (10, 10, 10) -> TR1 = 0
        // Bar 2: (20, 19, 20) -> TR2 = max(1, |20-10|, |19-10|) = 10
        // Bar 3: (20, 19, 20) -> TR3 = max(1, |20-20|, |19-20|) = 1
        // Window (bars 2..3, period 2): sum(TR) = 11, highestHigh = 20, lowestLow = 19, range = 1 -> ratio = 11
        // Expected: 100 * log10(11) / log10(2) = 345.94316186372972561993630467...
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 10m, low: 10m, close: 10m));
        chop.Update(Make.Bar(high: 20m, low: 19m, close: 20m));
        chop.Update(Make.Bar(high: 20m, low: 19m, close: 20m));

        decimal expected = 100m * Reference.LnByBisection(11m) / Reference.LnByBisection(2m);
        Check.Close(expected, chop.Value, 0.000000000000000001m);
        Assert.True(chop.Value > 100m);

        // Next bar (20, 19, 20) evicts the gap TR=10: sum(TR) = 1 + 1 = 2, range = 1, ratio = 2 -> 100.
        chop.Update(Make.Bar(high: 20m, low: 19m, close: 20m));
        Assert.Equal(100m, chop.Value);
    }

    [Theory]
    [InlineData("0.001")]
    [InlineData("17.5")]
    [InlineData("100000")]
    public void Property_positive_multiplicative_scale_invariance(string factorText)
    {
        decimal factor = Series.Parse(factorText)[0];
        ChoppinessIndex baseline = new(14);
        ChoppinessIndex scaled = new(14);

        foreach (Ohlcv bar in Series.Bars)
        {
            baseline.Update(bar.High, bar.Low, bar.Close);
            scaled.Update(bar.High * factor, bar.Low * factor, bar.Close * factor);

            Assert.Equal(baseline.IsInitialized, scaled.IsInitialized);
            if (baseline.IsInitialized)
            {
                Check.Close(baseline.Value, scaled.Value, 0.000000000000000001m);
            }
        }
    }

    [Theory]
    [InlineData("500")]
    [InlineData("1000000")]
    public void Property_additive_price_shift_invariance(string shiftText)
    {
        decimal shift = Series.Parse(shiftText)[0];
        ChoppinessIndex baseline = new(10);
        ChoppinessIndex shifted = new(10);

        foreach (Ohlcv bar in Series.Bars)
        {
            baseline.Update(Make.Bar(bar.High, bar.Low, bar.Close));
            shifted.Update(Make.Bar(bar.High + shift, bar.Low + shift, bar.Close + shift));

            if (baseline.IsInitialized)
            {
                Check.Close(baseline.Value, shifted.Value, 0.000000000000000001m);
            }
        }
    }

    [Fact]
    public void Property_gapless_bars_remain_bounded_between_zero_and_one_hundred()
    {
        ChoppinessIndex chop = new(14);
        foreach (Ohlcv bar in Series.Bars)
        {
            chop.Update(Make.Bar(bar));
            if (chop.IsInitialized)
            {
                Assert.InRange(chop.Value, 0m, 100m);
            }
        }
    }

    [Fact]
    public void Property_trending_staircase_is_strictly_less_choppy_than_oscillating_range()
    {
        ChoppinessIndex trending = new(10);
        ChoppinessIndex choppy = new(10);

        for (int i = 0; i < 15; i++)
        {
            trending.Update(high: 100m + i + 1m, low: 100m + i, close: 100m + i + 1m);
            decimal close = i % 2 == 0 ? 101m : 100m;
            choppy.Update(high: 101m, low: 100m, close: close);
        }

        Assert.Equal(0m, trending.Value);
        Assert.Equal(100m, choppy.Value);
        Assert.True(trending.Value < choppy.Value);
    }

    [Fact]
    public void Reset_forgets_the_previous_close_and_replays_identically()
    {
        ChoppinessIndex chop = new(2);
        chop.Update(high: 1000m, low: 999m, close: 1000m);
        chop.Update(high: 1001m, low: 1000m, close: 1001m);
        Assert.True(chop.IsInitialized);

        chop.Reset();

        Assert.False(chop.HasInputs);
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        // If prevClose=1001 survived Reset, bar 1's TR would be 999 instead of 1.
        chop.Update(high: 2m, low: 1m, close: 2m);
        chop.Update(high: 3m, low: 2m, close: 3m);
        Assert.Equal(0m, chop.Value);
    }

    [Fact]
    public void Raw_values_update_using_point_to_point_true_range()
    {
        // Monotonic raw prices 10, 12, 15 over period 2:
        // TR1 = 0, TR2 = 2, TR3 = 3 -> window (bars 2..3): sum(TR) = 5, range = 15 - 12 = 3 -> ratio = 5/3.
        ChoppinessIndex chop = new(2);
        chop.UpdateRaw(10m);
        chop.UpdateRaw(12m);
        chop.UpdateRaw(15m);

        decimal expected = 100m * Reference.LnByBisection(5m / 3m) / Reference.LnByBisection(2m);
        Check.Close(expected, chop.Value, 0.000000000000000001m);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-14)]
    public void A_period_below_two_is_rejected(int period)
    {
        ArgumentOutOfRangeException ex = Assert.Throws<ArgumentOutOfRangeException>(() => new ChoppinessIndex(period));
        Assert.Equal("period", ex.ParamName);
    }

    [Fact]
    public void Name_and_factory_formatting_are_culture_invariant()
    {
        CultureInfo previous = CultureInfo.CurrentCulture;
        CultureInfo previousUi = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo hostile = (CultureInfo)CultureInfo.InvariantCulture.Clone();
            hostile.NumberFormat.NumberDecimalSeparator = ",";
            hostile.NumberFormat.NumberGroupSeparator = ".";
            hostile.NumberFormat.NegativeSign = "~";
            CultureInfo.CurrentCulture = hostile;
            CultureInfo.CurrentUICulture = hostile;

            BuiltinIndicatorFactory factory = new();
            ChoppinessIndex chop = Assert.IsType<ChoppinessIndex>(
                factory.Create("CHOP", new Dictionary<string, string> { ["period"] = "14" }));

            Assert.Equal("CHOP(14)", chop.Name);
            Assert.Equal(14, chop.Period);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
            CultureInfo.CurrentUICulture = previousUi;
        }
    }
}
