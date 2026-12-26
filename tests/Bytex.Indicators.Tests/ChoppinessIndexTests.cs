using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Choppiness Index (CHOP): 100 * log10(sum(TR) / (highestHigh - lowestLow)) / log10(period) for period >= 2,
// using high - low for the first bar's true range and the previous close thereafter.
// When highestHigh == lowestLow over the window, CHOP reports 100 (maximum choppiness / no directional trend).
public class ChoppinessIndexTests
{
    [Fact]
    public void Period_two_worked_examples_give_exact_zero_and_one_hundred()
    {
        // Trending pair: (2,1,2) -> TR=1; (3,2,3) -> TR=1; sum(TR)=2, H-L=3-1=2, ratio=1 -> 100 * log10(1) / log10(2) = 0.
        ChoppinessIndex trending = new(2);
        trending.Update(Make.Bar(high: 2m, low: 1m, close: 2m));
        Assert.False(trending.IsInitialized);
        Assert.Equal(0m, trending.Value);

        trending.Update(Make.Bar(high: 3m, low: 2m, close: 3m));
        Assert.True(trending.IsInitialized);
        Assert.Equal(0m, trending.Value);

        // Repeating range-bound pair: (2,0,1) -> TR=2; (2,0,1) -> TR=2; sum(TR)=4, H-L=2-0=2, ratio=2 -> 100 * log10(2) / log10(2) = 100.
        ChoppinessIndex choppy = new(2);
        choppy.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        Assert.False(choppy.IsInitialized);

        choppy.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        Assert.True(choppy.IsInitialized);
        Assert.Equal(100m, choppy.Value);
    }

    [Fact]
    public void Ratio_equal_to_square_root_of_period_gives_exact_fifty()
    {
        // Period = 4: four bars of TR = 2 across an overall range of [0, 4] give sum(TR) = 8, range = 4, ratio = 2 = sqrt(4).
        // 100 * log10(2) / log10(4) = 100 * (1/2) = 50.
        ChoppinessIndex chop = new(4);
        chop.Update(Make.Bar(high: 2m, low: 0m, close: 2m)); // TR = 2
        chop.Update(Make.Bar(high: 4m, low: 2m, close: 4m)); // TR = 2
        chop.Update(Make.Bar(high: 4m, low: 2m, close: 2m)); // TR = 2
        Assert.False(chop.IsInitialized);

        chop.Update(Make.Bar(high: 2m, low: 0m, close: 0m)); // TR = 2
        Assert.True(chop.IsInitialized);
        Check.Close(50m, chop.Value);
    }

    [Fact]
    public void Values_match_a_hand_computed_table_including_gaps()
    {
        // N = 3
        // H   L   C     TR                                 Window sum(TR)  HH   LL  Range  Ratio
        // 10  8   9     2                                  (warming up)
        // 11  9   10    max(2, |11-9|, |9-9|)     = 2      (warming up)
        // 15  13  14    max(2, |15-10|, |13-10|)  = 5      2 + 2 + 5 = 9   15   8   7      9/7   (gap up)
        // 14  12  13    max(2, |14-14|, |12-14|)  = 2      2 + 5 + 2 = 9   15   9   6      3/2
        // 9   8   8.5   max(1, |9-13|, |8-13|)    = 5      5 + 2 + 5 = 12  15   8   7      12/7  (gap down)
        ChoppinessIndex chop = new(3);
        double log3 = Math.Log10(3d);
        (decimal High, decimal Low, decimal Close, decimal? Expected)[] rows =
        [
            (10m, 8m, 9m, null),
            (11m, 9m, 10m, null),
            (15m, 13m, 14m, (decimal)(100d * Math.Log10(9d / 7d) / log3)),
            (14m, 12m, 13m, (decimal)(100d * Math.Log10(1.5d) / log3)),
            (9m, 8m, 8.5m, (decimal)(100d * Math.Log10(12d / 7d) / log3)),
        ];

        for (int i = 0; i < rows.Length; i++)
        {
            (decimal high, decimal low, decimal close, decimal? expected) = rows[i];
            chop.Update(Make.Bar(high, low, close));
            Assert.Equal(expected.HasValue, chop.IsInitialized);
            if (expected is { } want)
            {
                Check.Close(want, chop.Value, tolerance: 0.000000000001m, because: $"row {i}");
            }
            else
            {
                Assert.Equal(0m, chop.Value);
            }
        }
    }

    [Theory]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(14)]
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
                Check.Close(expected, chop.Value, tolerance: 0.000000000001m, because: $"index {i}");
            }
        }
    }

    [Fact]
    public void It_becomes_initialized_on_exactly_the_Nth_bar()
    {
        ChoppinessIndex chop = new(4);
        Assert.False(chop.HasInputs);
        Assert.False(chop.IsInitialized);
        Assert.Equal(4, chop.Period);

        for (int i = 1; i <= 3; i++)
        {
            chop.Update(Make.Bar(high: 11m, low: 9m, close: 10m));
            Assert.True(chop.HasInputs);
            Assert.False(chop.IsInitialized, $"after {i} bars");
            Assert.Equal(0m, chop.Value);
        }

        chop.Update(Make.Bar(high: 11m, low: 9m, close: 10m));
        Assert.True(chop.IsInitialized);
        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void Bars_with_zero_price_range_report_one_hundred()
    {
        // A completely flat window has no directional trend; reporting 100 matches the continuous limit of repeating
        // range-bound bars and prevents a flat market from reading as a strong trend.
        ChoppinessIndex chop = new(5);
        for (int i = 0; i < 12; i++)
        {
            chop.Update(Make.Bar(high: 50m, low: 50m, close: 50m));
        }

        Assert.True(chop.IsInitialized);
        Assert.Equal(100m, chop.Value);

        // Even after a gap into a flat window (sum(TR) > 0 while highestHigh == lowestLow), division by zero is avoided.
        ChoppinessIndex gappedFlat = new(2);
        gappedFlat.Update(Make.Bar(high: 10m, low: 10m, close: 10m));
        gappedFlat.Update(Make.Bar(high: 50m, low: 50m, close: 50m));
        gappedFlat.Update(Make.Bar(high: 50m, low: 50m, close: 50m));
        Assert.True(gappedFlat.IsInitialized);
        Assert.Equal(100m, gappedFlat.Value);
    }

    [Theory]
    [InlineData("1")]
    [InlineData("0.01")]
    [InlineData("0.0001")]
    [InlineData("0")]
    public void Zero_range_matches_the_limit_of_shrinking_repeating_bars(string halfRangeText)
    {
        decimal halfRange = Series.Parse(halfRangeText)[0];
        ChoppinessIndex chop = new(4);
        for (int i = 0; i < 4; i++)
        {
            chop.Update(Make.Bar(high: 100m + halfRange, low: 100m - halfRange, close: 100m));
        }

        Assert.True(chop.IsInitialized);
        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void Raw_values_measure_close_to_close_true_range()
    {
        ChoppinessIndex chop = new(2);

        chop.UpdateRaw(10m); // TR = 0
        Assert.False(chop.IsInitialized);

        chop.UpdateRaw(12m); // TR = 2; window [10, 12], sum(TR) = 2, range = 2 -> ratio = 1 -> 0
        Assert.True(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        chop.UpdateRaw(10m); // TR = 2; window [12, 10], sum(TR) = 4, range = 2 -> ratio = 2 -> 100
        Assert.Equal(100m, chop.Value);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    [InlineData(-14)]
    public void A_period_below_two_is_rejected(int period)
    {
        ArgumentOutOfRangeException error = Assert.Throws<ArgumentOutOfRangeException>(() => new ChoppinessIndex(period));
        Assert.Equal("period", error.ParamName);
    }

    [Fact]
    public void Reset_forgets_the_previous_close_and_window_state()
    {
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 1001m, low: 999m, close: 1000m));
        chop.Update(Make.Bar(high: 1001m, low: 999m, close: 1000m));
        Assert.True(chop.IsInitialized);

        chop.Reset();

        Assert.False(chop.HasInputs);
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        // If the old close (1000) leaked across Reset, the first bar's TR would be 999 instead of 1.
        chop.Update(Make.Bar(high: 2m, low: 1m, close: 2m));
        Assert.False(chop.IsInitialized);
        chop.Update(Make.Bar(high: 3m, low: 2m, close: 3m));
        Assert.True(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);
    }

    [Fact]
    public void Factory_builds_choppiness_index_case_insensitively_and_validates_period()
    {
        BuiltinIndicatorFactory factory = new();

        ChoppinessIndex defaultChop = Assert.IsType<ChoppinessIndex>(factory.Create("chop", new Dictionary<string, string>()));
        Assert.Equal(ChoppinessIndex.DefaultPeriod, defaultChop.Period);
        Assert.Equal("CHOP(14)", defaultChop.Name);

        ChoppinessIndex customChop = Assert.IsType<ChoppinessIndex>(factory.Create("CHOP", new Dictionary<string, string> { ["period"] = "7" }));
        Assert.Equal(7, customChop.Period);
        Assert.Equal("CHOP(7)", customChop.Name);

        Assert.Throws<ArgumentOutOfRangeException>(() => factory.Create("CHOP", new Dictionary<string, string> { ["period"] = "1" }));
        Assert.Throws<ArgumentException>(() => factory.Create("CHOP", new Dictionary<string, string> { ["period"] = "abc" }));
    }

    [Fact]
    public void A_gap_into_the_window_reads_above_one_hundred_unclamped()
    {
        // Previous close 13 gapping into a 10-11 window at period 2:
        // bar 2 TR = max(1, |11-13|, |10-13|) = 3; bar 3 TR = 1 -> sum(TR) = 4, range = 1, ratio = 4.
        // 100 * log10(4) / log10(2) = 200 (unclamped).
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 13m, low: 13m, close: 13m));
        chop.Update(Make.Bar(high: 11m, low: 10m, close: 10.5m));
        chop.Update(Make.Bar(high: 11m, low: 10m, close: 10.5m));

        Assert.True(chop.IsInitialized);
        Check.Close(200m, chop.Value, tolerance: 0.000000000000000000000001m);
    }

    [Fact]
    public void Pure_decimal_precision_exceeds_double_precision()
    {
        // Period = 3, sum(TR) = 4, range = 2 -> ratio = 2.
        // 100 * ln(2) / ln(3) = 63.092975357145743709952711434276...
        ChoppinessIndex chop = new(3);
        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m)); // TR = 2
        chop.Update(Make.Bar(high: 2m, low: 1m, close: 1m)); // TR = 1
        chop.Update(Make.Bar(high: 1m, low: 0m, close: 1m)); // TR = 1; sum(TR) = 4, HH-LL = 2, ratio = 2

        Assert.True(chop.IsInitialized);
        Check.Close(63.09297535714574370995271143m, chop.Value, tolerance: 0.000000000000000000000001m);
    }

    [Theory]
    [InlineData(-15)]
    [InlineData(15)]
    [InlineData(0)]
    public void Choppiness_is_translation_and_scale_stable(int exponent)
    {
        decimal offset = exponent == 0 ? 100000000000000m + 1m / 3m : 0m;
        decimal scale = exponent == 0 ? 1m : (decimal)Math.Pow(10d, exponent);

        ChoppinessIndex chop = new(4);
        chop.Update(offset + 2m * scale, offset + 0m * scale, offset + 2m * scale);
        chop.Update(offset + 4m * scale, offset + 2m * scale, offset + 4m * scale);
        chop.Update(offset + 4m * scale, offset + 2m * scale, offset + 2m * scale);
        chop.Update(offset + 2m * scale, offset + 0m * scale, offset + 0m * scale);

        Assert.True(chop.IsInitialized);
        Check.Close(50m, chop.Value, tolerance: 0.000000000000000000000001m);
    }

    [Fact]
    public void Extreme_gap_ratio_beyond_decimal_max_avoids_overflow()
    {
        // Previous close 1e20 gapping into a tiny 1e-10 range makes sum(TR)/range ≈ 1e30 (> decimal.MaxValue).
        // Falling back to ln(sumTr) - ln(range) computes the exact unclamped CHOP without OverflowException.
        ChoppinessIndex chop = new(2);
        chop.Update(1e20m, 1e20m, 1e20m);
        chop.Update(2e-10m, 1e-10m, 1e-10m);
        chop.Update(2e-10m, 1e-10m, 1e-10m);

        Assert.True(chop.IsInitialized);
        decimal expected = 100m * (DecimalMath.Ln(1e20m) - DecimalMath.Ln(1e-10m)) / DecimalMath.Ln(2m);
        Check.Close(expected, chop.Value, tolerance: 0.0000000000000000000001m);
    }

    [Fact]
    public void Name_and_factory_are_invariant_under_comma_decimal_culture()
    {
        System.Globalization.CultureInfo previous = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo comma = (System.Globalization.CultureInfo)System.Globalization.CultureInfo.InvariantCulture.Clone();
            comma.NumberFormat.NumberDecimalSeparator = ",";
            System.Globalization.CultureInfo.CurrentCulture = comma;

            BuiltinIndicatorFactory factory = new();
            ChoppinessIndex chop = Assert.IsType<ChoppinessIndex>(factory.Create("CHOP", new Dictionary<string, string> { ["period"] = "14" }));
            Assert.Equal("CHOP(14)", chop.Name);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void Quote_and_trade_ticks_forward_to_raw_updates()
    {
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Quote(bid: 9m, ask: 11m)); // mid = 10 -> TR = 0
        Assert.True(chop.HasInputs);
        Assert.False(chop.IsInitialized);

        chop.Update(Make.Trade(12m)); // TR = 2, range = 2 -> ratio = 1 -> 0
        Assert.True(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        chop.Update(Make.Trade(10m)); // TR = 2, sum(TR) = 4, range = 2 -> ratio = 2 -> 100
        Assert.Equal(100m, chop.Value);
    }
}
