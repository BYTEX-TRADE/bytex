using Bytex.Core.Indicators;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Choppiness index (CHOP): CHOP = 100 * log10(sum(TR, n) / (highest high - lowest low over n)) / log10(n), where the
// first bar's true range is its high-low range because there is no previous close yet.
// The reference below is written from that formula in double precision and shares nothing with the indicator.
public class ChoppinessIndexTests
{
    private const decimal LogTolerance = 0.000000001m;

    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // n = 3
        // bar   H   L   C   TR                                sum   range  ratio   CHOP
        // 1     11  10  10  1 (high - low, first bar)         -     -      -       -
        // 2     12  11  11  max(1, |12-10|, |11-10|) = 2       -     -      -       -
        // 3     13  12  12  max(1, |13-11|, |12-11|) = 2       5     13-10=3  5/3   100*log10(5/3)/log10(3) = 46.497352072
        // 4     12  10  10  max(2, |12-12|, |10-12|) = 2       6     13-10=3  2     100*log10(2)/log10(3)   = 63.092975357
        //    (bar 1's TR = 1 leaves the window)
        ChoppinessIndex chop = new(3);
        chop.Update(Make.Bar(high: 11m, low: 10m, close: 10m));
        Assert.False(chop.IsInitialized);
        chop.Update(Make.Bar(high: 12m, low: 11m, close: 11m));
        Assert.False(chop.IsInitialized);

        chop.Update(Make.Bar(high: 13m, low: 12m, close: 12m));
        Assert.True(chop.IsInitialized);
        Check.Close(46.49735207179271m, chop.Value, LogTolerance);

        chop.Update(Make.Bar(high: 12m, low: 10m, close: 10m));
        Check.Close(63.09297535714574m, chop.Value, LogTolerance);
    }

    [Fact]
    public void A_ratio_of_one_is_zero_exactly()
    {
        // TR: 0 on the flat first bar, then the whole 1-point gap; range 11-10 = 1. log10(1) = 0 exactly.
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 10m, low: 10m, close: 10m));
        chop.Update(Make.Bar(high: 11m, low: 11m, close: 11m));

        Assert.True(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);
    }

    [Fact]
    public void The_starter_issue_examples_at_period_two()
    {
        // (2,1,2), (3,2,3): TR 1 and max(1, |3-2|, |2-2|) = 1, sum 2 over the range 3 - 1 = 2; the ratio is 1 and log10(1) = 0.
        ChoppinessIndex trending = new(2);
        trending.Update(Make.Bar(high: 2m, low: 1m, close: 2m));
        trending.Update(Make.Bar(high: 3m, low: 2m, close: 3m));
        Assert.True(trending.IsInitialized);
        Assert.Equal(0m, trending.Value);

        // (2,0,1) twice: TR 2 and max(2, |2-1|, |0-1|) = 2, sum 4 over the range 2 - 0 = 2; the ratio is 2 and equals the period.
        ChoppinessIndex choppy = new(2);
        choppy.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        choppy.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        Assert.True(choppy.IsInitialized);
        Check.Close(100m, choppy.Value, LogTolerance);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(14)]
    public void From_the_first_textbook_value_on_it_matches_the_naive_reference(int period)
    {
        decimal?[] expected = ReferenceChop(Series.Bars, period);
        ChoppinessIndex chop = new(period);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            chop.Update(Make.Bar(Series.Bars[i]));
            Assert.Equal(expected[i].HasValue, chop.IsInitialized);
            if (expected[i] is { } value)
            {
                Check.Close(value, chop.Value, LogTolerance, because: $"index {i}, period {period}");
            }
        }
    }

    [Fact]
    public void It_is_initialized_exactly_when_the_nth_bar_arrives()
    {
        ChoppinessIndex chop = new(5);
        for (int i = 0; i < 4; i++)
        {
            chop.Update(Make.Bar(Series.Bars[i]));
            Assert.False(chop.IsInitialized, $"{i + 1} bars is one short of the five the window needs");
            Assert.Equal(0m, chop.Value);
        }

        chop.Update(Make.Bar(Series.Bars[4]));
        Assert.True(chop.IsInitialized);
    }

    [Fact]
    public void A_flat_window_reports_the_neutral_midpoint()
    {
        // Bars 0..2 warm it up to a number; then three identical bars give the window no range at all (0/0).
        ChoppinessIndex chop = new(3);
        chop.Update(Make.Bar(high: 10m, low: 10m, close: 10m));
        chop.Update(Make.Bar(high: 12m, low: 12m, close: 12m));
        chop.Update(Make.Bar(high: 11m, low: 11m, close: 11m));
        Check.Close(36.90702464285425m, chop.Value, LogTolerance);

        chop.Update(Make.Bar(high: 11m, low: 11m, close: 11m));
        Check.Close(100m, chop.Value, LogTolerance);

        chop.Update(Make.Bar(high: 11m, low: 11m, close: 11m));
        Assert.True(chop.IsInitialized);
        Assert.Equal(50m, chop.Value);

        // The window keeps rolling: a bar with a range moves it off the neutral value again.
        chop.Update(Make.Bar(high: 12m, low: 11m, close: 12m));
        Assert.True(chop.IsInitialized);
        Assert.NotEqual(50m, chop.Value);
    }

    [Fact]
    public void A_gap_from_before_the_window_can_read_above_one_hundred()
    {
        // Bar 1 closes at 1000; bar 2 is 10, so its true range is 990 while the window's own range is 1.
        // The value is reported unclipped: 100 * log10(992) / log10(3) = 628.039862511.
        ChoppinessIndex chop = new(3);
        chop.Update(Make.Bar(high: 1000m, low: 1000m, close: 1000m));
        chop.Update(Make.Bar(high: 10m, low: 10m, close: 10m));
        chop.Update(Make.Bar(high: 11m, low: 10m, close: 11m));
        Assert.True(chop.Value < 100m, "at bar 3 the 990 gap is outside the window");

        chop.Update(Make.Bar(high: 11m, low: 10m, close: 11m));
        Check.Close(628.039862511m, chop.Value, 0.000001m);
    }

    [Fact]
    public void Raw_values_behave_as_bars_without_range()
    {
        // UpdateRaw feeds high = low = close, so each true range is the absolute change in the value.
        ChoppinessIndex chop = new(3);
        chop.UpdateRaw(10m);
        chop.UpdateRaw(12m);
        chop.UpdateRaw(11m);

        Assert.True(chop.IsInitialized);
        Check.Close(36.90702464285425m, chop.Value, LogTolerance);

        ChoppinessIndex bars = new(3);
        bars.Update(Make.Bar(high: 10m, low: 10m, close: 10m));
        bars.Update(Make.Bar(high: 12m, low: 12m, close: 12m));
        bars.Update(Make.Bar(high: 11m, low: 11m, close: 11m));
        Assert.Equal(bars.Value, chop.Value);
    }

    [Fact]
    public void The_period_must_be_at_least_two()
    {
        // log10(1) is zero; a period of one would divide by it.
        Assert.Equal("period", Assert.Throws<ArgumentOutOfRangeException>(() => new ChoppinessIndex(1)).ParamName);
        Assert.Equal("period", Assert.Throws<ArgumentOutOfRangeException>(() => new ChoppinessIndex(0)).ParamName);
        Assert.Equal("period", Assert.Throws<ArgumentOutOfRangeException>(() => new ChoppinessIndex(-4)).ParamName);
    }

    [Fact]
    public void Reset_returns_it_to_a_replay_that_reproduces_every_bar()
    {
        ChoppinessIndex chop = new(5);
        decimal[] first = Run(chop);
        chop.Reset();

        Assert.False(chop.HasInputs);
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        Assert.Equal(first, Run(chop));
    }

    [Fact]
    public void The_factory_builds_it_under_its_documented_name()
    {
        BuiltinIndicatorFactory factory = new();
        IIndicator indicator = factory.Create("CHOP", new Dictionary<string, string> { ["period"] = "20" });

        ChoppinessIndex chop = Assert.IsType<ChoppinessIndex>(indicator);
        Assert.Equal(20, chop.Period);
        Assert.Equal("CHOP(20)", chop.Name);
        Assert.Equal("CHOP(14)", factory.Create("CHOP", new Dictionary<string, string>()).Name);
        Assert.Contains("CHOP", factory.Names);
    }

    private static decimal[] Run(ChoppinessIndex chop)
    {
        decimal[] values = new decimal[Series.Bars.Length];
        for (int i = 0; i < Series.Bars.Length; i++)
        {
            chop.Update(Make.Bar(Series.Bars[i]));
            values[i] = chop.IsInitialized ? chop.Value : -1m;
        }

        return values;
    }

    /// <summary>
    /// The textbook formula recomputed from scratch for every index, in double precision, sharing no code with the
    /// indicator: true ranges from the bars, then one log10 ratio over each full window.
    /// </summary>
    private static decimal?[] ReferenceChop(IReadOnlyList<Ohlcv> bars, int period)
    {
        double[] trueRanges = new double[bars.Count];
        for (int i = 0; i < bars.Count; i++)
        {
            double tr = (double)(bars[i].High - bars[i].Low);
            if (i > 0)
            {
                double high = (double)bars[i].High;
                double low = (double)bars[i].Low;
                double previousClose = (double)bars[i - 1].Close;
                tr = Math.Max(tr, Math.Max(Math.Abs(high - previousClose), Math.Abs(low - previousClose)));
            }

            trueRanges[i] = tr;
        }

        decimal?[] result = new decimal?[bars.Count];
        for (int i = period - 1; i < bars.Count; i++)
        {
            double sum = 0d;
            decimal highest = decimal.MinValue;
            decimal lowest = decimal.MaxValue;
            for (int j = i - period + 1; j <= i; j++)
            {
                sum += trueRanges[j];
                highest = Math.Max(highest, bars[j].High);
                lowest = Math.Min(lowest, bars[j].Low);
            }

            decimal range = highest - lowest;
            if (range == 0m)
            {
                result[i] = 50m;
                continue;
            }

            double ratio = sum / (double)range;
            result[i] = (decimal)(100d * Math.Log10(ratio) / Math.Log10(period));
        }

        return result;
    }
}
