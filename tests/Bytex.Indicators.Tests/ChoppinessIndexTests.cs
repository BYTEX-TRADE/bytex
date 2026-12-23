using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Choppiness = 100 * log10(sum of true ranges / (highest high - lowest low)) / log10(period), over the last `period` bars.
// The first input's true range is high - low; every later one also reaches to the previous close, even a close that
// belongs to a bar that has left the window. A window with no range reads 50. Nothing is reported before `period` bars.
//
// Where the expected figures come from:
// - the ratios inside the logarithm are worked out by hand in the comments;
// - figures quoted to 28 digits come from exact rational ratios and 60-digit logarithms (Python's fractions and
//   decimal modules), which share no code with the indicator's decimal logarithm;
// - Reference.Choppiness recomputes every window from scratch with the framework's double logarithm.
public class ChoppinessIndexTests
{
    /// <summary>
    /// Agreement with the 60-digit reference. The indicator divides and takes logarithms at decimal's 28 significant
    /// digits, so for a reading below 1000 only the last few of its 24 or more decimal places are rounding.
    /// </summary>
    private const decimal Digits = 0.000000000000000000000001m;

    /// <summary>Agreement with a double-precision evaluation, which carries about 15 significant digits.</summary>
    private const decimal DoublePrecision = 0.000000001m;

    [Fact]
    public void Starter_case_one_two_bars_that_cover_their_range_exactly_read_zero()
    {
        // period 2: (2,1,2) has true range 1; (3,2,3) has max(1, |3-2|, |2-2|) = 1.
        // Sum 2 over a range of 3 - 1 = 2: the ratio is 1, and log10(1) = 0.
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 2m, low: 1m, close: 2m));
        Assert.False(chop.IsInitialized);

        chop.Update(Make.Bar(high: 3m, low: 2m, close: 3m));

        Assert.True(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);
    }

    [Fact]
    public void Starter_case_two_two_repetitions_of_the_same_bar_read_100()
    {
        // period 2: (2,0,1) has true range 2, and again max(2, |2-1|, |0-1|) = 2.
        // Sum 4 over a range of 2 - 0 = 2: the ratio is 2, which is the period, and log10(2) / log10(2) = 1.
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));

        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void A_ratio_of_two_at_period_four_reads_50()
    {
        // log10(2) / log10(4) = 1/2, because log10(4) = 2 log10(2).
        // (6,4,5) (6,4,5) (6,4,6) (8,6,8): true ranges 2, max(2, |6-5|, |4-5|) = 2, max(2, |6-5|, |4-5|) = 2,
        // max(2, |8-6|, |6-6|) = 2. Sum 8 over a range of 8 - 4 = 4.
        ChoppinessIndex chop = new(4);
        chop.Update(6m, 4m, 5m);
        chop.Update(6m, 4m, 5m);
        chop.Update(6m, 4m, 6m);
        chop.Update(8m, 6m, 8m);

        Check.Close(50m, chop.Value, Digits);
    }

    [Fact]
    public void Values_match_a_hand_computed_table_with_gaps_and_evictions()
    {
        // period 3
        // bar  H   L   C     true range                       window sum   window range     ratio
        // 1    10  8   9     2  (first input: high - low)
        // 2    12  9   11    max(3, |12-9|, |9-9|)    = 3
        // 3    11  7   8     max(4, |11-11|, |7-11|)  = 4     2+3+4  = 9   12 - 7  = 5      9/5
        // 4    20  18  19    max(2, |20-8|, |18-8|)   = 12    3+4+12 = 19  20 - 7  = 13     19/13   gap up
        // 5    19  15  16    max(4, |19-19|, |15-19|) = 4     4+12+4 = 20  20 - 7  = 13     20/13
        // 6    17  16  16.5  max(1, |17-16|, |16-16|) = 1     12+4+1 = 17  20 - 15 = 5      17/5    bar 3's low gone
        //
        // On bar 6 the oldest bar in the window is bar 4, whose true range of 12 reaches back to bar 3's close of 8,
        // outside the window's range. The ratio, 3.4, is larger than the period, and the index is above 100.
        (decimal High, decimal Low, decimal Close, decimal? Expected)[] rows =
        [
            (10m, 8m, 9m, null),
            (12m, 9m, 11m, null),
            (11m, 7m, 8m, 53.502647928207283280295959232136m),
            (20m, 18m, 19m, 34.542633977358265147096421297467m),
            (19m, 15m, 16m, 39.211550838804934801649222911963m),
            (17m, 16m, 16.5m, 111.392840244463872631933383696154m),
        ];

        ChoppinessIndex chop = new(3);
        foreach ((decimal high, decimal low, decimal close, decimal? expected) in rows)
        {
            chop.Update(Make.Bar(high: high, low: low, close: close));
            Assert.Equal(expected is not null, chop.IsInitialized);
            Check.Close(expected ?? 0m, chop.Value, Digits);
        }
    }

    [Fact]
    public void A_gap_into_the_window_is_not_clamped_at_100()
    {
        // period 2: (100,100,100), then two bars of (10,9,9.5).
        // True ranges 0, max(1, |10-100|, |9-100|) = 91, then 1. The last window holds 91 + 1 = 92 of travel over a
        // range of 10 - 9 = 1, so the formula gives 100 * log10(92) / log10(2), about 652. Clamping would hide the gap.
        ChoppinessIndex chop = new(2);
        chop.Update(100m, 100m, 100m);
        chop.Update(10m, 9m, 9.5m);
        chop.Update(10m, 9m, 9.5m);

        // Three digits before the point leave 25 after it.
        Check.Close(652.356195605701287229414824416266884m, chop.Value, 10m * Digits);
    }

    [Fact]
    public void A_window_with_no_range_reads_50_and_the_next_range_is_measured_again()
    {
        // Nothing moved at all: every true range and the range are zero, 0/0.
        ChoppinessIndex still = new(3);
        for (int i = 0; i < 3; i++)
        {
            still.Update(Make.Bar(high: 5m, low: 5m, close: 5m));
        }

        Assert.True(still.IsInitialized);
        Assert.Equal(50m, still.Value);

        // period 2, a gap into a flat window: (12,10,12), (5,5,5), (5,5,5), (6,5,6).
        // bar 2: true ranges 2 and max(0, |5-12|, |5-12|) = 7, range 12 - 5 = 7, ratio 9/7.
        // bar 3: true ranges 7 and 0 over a range of 5 - 5 = 0. The ratio is unbounded, not 0/0; it still reads 50.
        // bar 4: true ranges 0 and max(1, |6-5|, |5-5|) = 1 over a range of 6 - 5 = 1, ratio 1, back to the formula.
        ChoppinessIndex gapped = new(2);
        gapped.Update(Make.Bar(high: 12m, low: 10m, close: 12m));
        gapped.Update(Make.Bar(high: 5m, low: 5m, close: 5m));
        Check.Close(36.257007938470825546550857066380m, gapped.Value, Digits);

        gapped.Update(Make.Bar(high: 5m, low: 5m, close: 5m));
        Assert.True(gapped.IsInitialized);
        Assert.Equal(50m, gapped.Value);

        gapped.Update(Make.Bar(high: 6m, low: 5m, close: 6m));
        Assert.Equal(0m, gapped.Value);
    }

    [Fact]
    public void It_reports_zero_and_is_not_initialized_until_the_window_is_full()
    {
        ChoppinessIndex chop = new(4);
        Assert.False(chop.HasInputs);

        for (int i = 1; i <= 3; i++)
        {
            chop.Update(Make.Bar(high: 10m + i, low: 5m, close: 7m));
            Assert.True(chop.HasInputs);
            Assert.False(chop.IsInitialized, $"bar {i}");
            Assert.Equal(0m, chop.Value);
        }

        chop.Update(Make.Bar(high: 14m, low: 5m, close: 7m));
        Assert.True(chop.IsInitialized);
        Assert.NotEqual(0m, chop.Value);
    }

    [Fact]
    public void Values_match_a_60_digit_reference_over_the_shared_bar_series()
    {
        // Series.Bars at period 14, from exact rational ratios (bar 14: 997/319, bar 38: 9/2, bar 40: 591/158).
        decimal[] expected =
        [
            43.180557481224829401703217444532m, 51.536450072652027583868540792929m, 52.188839734743714151746613240466m,
            53.485437460240258283976433368637m, 54.153275089802821097393834059415m, 49.040371403147026346602559507979m,
            45.324750640116148426401522957297m, 38.949391221431573045055853831179m, 32.525421151540738137423123412684m,
            28.725968731627502367751265457991m, 27.754694973778478882026992844077m, 25.201436064417915415193295132066m,
            24.333631933134773698859325657588m, 23.796924065028395545304339511544m, 26.278964344392569422506846142149m,
            30.150348514207785377078964502486m, 32.868320969784692538353065759397m, 32.879123738977840943971399462567m,
            33.926145952097257688791530141290m, 33.819538225990858960769040404352m, 38.899667012374730418700689323088m,
            45.379519691237042163905301355494m, 52.871849031137041108471719538106m, 56.895394054112557701681820709679m,
            56.992979269440488109417451612002m, 51.093815712047598490760297041297m, 49.988341275308984340429893562019m,
        ];

        ChoppinessIndex chop = new(14);
        for (int i = 0; i < Series.Bars.Length; i++)
        {
            chop.Update(Make.Bar(Series.Bars[i]));
            Assert.Equal(i >= 13, chop.IsInitialized);
            if (i >= 13)
            {
                Check.Close(expected[i - 13], chop.Value, Digits, $"bar {i + 1}");
            }
        }
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(14)]
    [InlineData(40)]
    public void Values_match_a_from_scratch_evaluation_on_the_shared_bar_series(int period)
    {
        decimal?[] expected = Reference.Choppiness(Series.Bars, period);

        ChoppinessIndex chop = new(period);
        for (int i = 0; i < Series.Bars.Length; i++)
        {
            chop.Update(Make.Bar(Series.Bars[i]));
            Assert.Equal(expected[i] is not null, chop.IsInitialized);
            Check.Close(expected[i] ?? 0m, chop.Value, DoublePrecision, $"bar {i + 1}");
        }
    }

    [Theory]
    [InlineData(2)]
    [InlineData(7)]
    [InlineData(14)]
    public void Values_match_a_from_scratch_evaluation_over_a_long_walk_with_gaps(int period)
    {
        // 500 bars of a deterministic walk that drifts, reverses and gaps away from the previous close.
        List<Ohlcv> bars = [];
        decimal close = 100m;
        for (int i = 0; i < 500; i++)
        {
            decimal open = close + (i * 7 % 11) - 5;
            decimal high = open + 1 + (i * 3 % 5);
            decimal low = open - 1 - (i * 5 % 7);
            close = low + ((high - low) * (i % 4) / 4m);
            bars.Add(new Ohlcv(open, high, low, close, 1m));
        }

        decimal?[] expected = Reference.Choppiness(bars, period);
        ChoppinessIndex chop = new(period);
        for (int i = 0; i < bars.Count; i++)
        {
            chop.Update(Make.Bar(bars[i]));
            Assert.Equal(expected[i] is not null, chop.IsInitialized);
            Check.Close(expected[i] ?? 0m, chop.Value, DoublePrecision, $"bar {i + 1}");
        }
    }

    [Fact]
    public void A_large_range_leaving_the_window_leaves_the_small_ones_exact()
    {
        // period 2: (1e27, 0, 0), (0.0003, 0.0001, 0.0002), (0.0004, 0.0002, 0.0003).
        // True ranges 1e27, max(0.0002, |0.0003-0|, |0.0001-0|) = 0.0003, max(0.0002, |0.0004-0.0002|, 0) = 0.0002.
        // While 1e27 is in the window the sum needs more digits than a decimal has. Once it leaves, the window holds
        // 0.0003 + 0.0002 = 0.0005 over a range of 0.0004 - 0.0001 = 0.0003: ratio 5/3.
        ChoppinessIndex chop = new(2);
        chop.Update(1e27m, 0m, 0m);
        chop.Update(0.0003m, 0.0001m, 0.0002m);
        chop.Update(0.0004m, 0.0002m, 0.0003m);

        Check.Close(73.696559416620616641658048554157m, chop.Value, Digits);
    }

    [Fact]
    public void A_raw_value_is_a_bar_whose_true_range_is_the_move_from_the_previous_input()
    {
        // period 3: 10, 12, 11, 13 have true ranges 0, 2, 1, 2.
        // bar 3: sum 3 over 12 - 10 = 2, ratio 3/2. bar 4: sum 5 over 13 - 11 = 2, ratio 5/2.
        ChoppinessIndex chop = new(3);
        chop.UpdateRaw(10m);
        chop.UpdateRaw(12m);
        chop.UpdateRaw(11m);
        Check.Close(36.907024642854256290047288565724m, chop.Value, Digits);

        chop.UpdateRaw(13m);
        Check.Close(83.404376714646973009751329333588m, chop.Value, Digits);
    }

    [Fact]
    public void Trades_quotes_raw_values_and_flat_bars_are_the_same_input()
    {
        decimal[] prices = [10m, 12m, 11m, 13m, 12.5m];
        ChoppinessIndex raw = new(3);
        ChoppinessIndex trades = new(3);
        ChoppinessIndex quotes = new(3);
        ChoppinessIndex bars = new(3);

        foreach (decimal price in prices)
        {
            raw.UpdateRaw(price);
            trades.Update(Make.Trade(price));
            quotes.Update(Make.Quote(bid: price - 0.5m, ask: price + 0.5m));
            bars.Update(Make.Bar(high: price, low: price, close: price));

            Assert.Equal(raw.Value, trades.Value);
            Assert.Equal(raw.Value, quotes.Value);
            Assert.Equal(raw.Value, bars.Value);
        }
    }

    [Fact]
    public void A_bar_and_its_high_low_close_give_identical_results()
    {
        ChoppinessIndex fromBars = new(5);
        ChoppinessIndex fromFields = new(5);

        foreach (Ohlcv bar in Series.Bars)
        {
            fromBars.Update(Make.Bar(bar));
            fromFields.Update(bar.High, bar.Low, bar.Close);

            Assert.Equal(fromFields.IsInitialized, fromBars.IsInitialized);
            Assert.Equal(fromFields.Value, fromBars.Value);
        }
    }

    [Fact]
    public void Reset_forgets_the_window_and_the_previous_close()
    {
        // A previous close of 1000 left behind would give starter case one a first true range of about 998 and a
        // reading far above 100. After Reset it must read exactly 0 again.
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 1001m, low: 999m, close: 1000m));
        chop.Update(Make.Bar(high: 1001m, low: 999m, close: 1000m));
        Assert.True(chop.IsInitialized);

        chop.Reset();

        Assert.False(chop.HasInputs);
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        chop.Update(Make.Bar(high: 2m, low: 1m, close: 2m));
        Assert.False(chop.IsInitialized);
        chop.Update(Make.Bar(high: 3m, low: 2m, close: 3m));
        Assert.Equal(0m, chop.Value);
    }

    [Fact]
    public void An_inverted_bar_is_refused_and_leaves_the_window_as_it_was()
    {
        ChoppinessIndex chop = new(2);
        chop.Update(2m, 1m, 2m);

        Assert.Equal("high", Assert.Throws<ArgumentOutOfRangeException>(() => chop.Update(1m, 2m, 1.5m)).ParamName);

        // Still starter case one: the refused bar changed neither the window nor the previous close.
        chop.Update(3m, 2m, 3m);
        Assert.Equal(0m, chop.Value);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    [InlineData(-14)]
    public void A_period_below_two_is_refused(int period)
    {
        // log10(1) is 0, so a one-bar window would have nothing to normalise by.
        Assert.Equal("period", Assert.Throws<ArgumentOutOfRangeException>(() => new ChoppinessIndex(period)).ParamName);
    }

    [Fact]
    public void The_name_carries_the_period()
    {
        Assert.Equal("CHOP(14)", new ChoppinessIndex().Name);
        Assert.Equal(14, new ChoppinessIndex().Period);
        Assert.Equal("CHOP(9)", new ChoppinessIndex(9).Name);
    }

    [Fact]
    public void The_factory_builds_it_under_CHOP_and_passes_the_period()
    {
        BuiltinIndicatorFactory factory = new();

        ChoppinessIndex chop = Assert.IsType<ChoppinessIndex>(factory.Create("CHOP", new Dictionary<string, string> { ["period"] = "2" }));
        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));

        Assert.Equal("CHOP(2)", chop.Name);
        Assert.Equal(100m, chop.Value);
        Assert.Throws<ArgumentOutOfRangeException>(() => factory.Create("chop", new Dictionary<string, string> { ["period"] = "1" }));
    }
}
