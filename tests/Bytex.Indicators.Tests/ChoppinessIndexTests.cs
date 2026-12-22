using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Choppiness index over N bars: 100 * log10(sum(TR) / (highest high - lowest low)) / log10(N).
// TR = max(H - L, |H - prevClose|, |L - prevClose|); the first input's TR is H - L, and the previous close may belong
// to a bar that has already left the window. The value is defined once N bars have arrived.
public class ChoppinessIndexTests
{
    [Fact]
    public void A_ratio_of_one_reads_exactly_zero()
    {
        // N = 2, the first worked example in the starter issue.
        // (2,1,2): TR = 1.  (3,2,3): TR = max(1, |3-2|, |2-2|) = 1.  Sum 2, range 3 - 1 = 2, ratio 1, log 0.
        ChoppinessIndex chop = new(2);

        chop.Update(Make.Bar(high: 2m, low: 1m, close: 2m));
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        chop.Update(Make.Bar(high: 3m, low: 2m, close: 3m));
        Assert.True(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);
    }

    [Fact]
    public void A_ratio_equal_to_the_period_reads_exactly_one_hundred()
    {
        // N = 2, the second worked example: two bars of (2,0,1).
        // TR 2 and max(2, |2-1|, |0-1|) = 2. Sum 4, range 2, ratio 2 = N, so log10(2) / log10(2) = 1.
        ChoppinessIndex chop = new(2);

        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));

        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void Values_match_a_hand_computed_table_with_a_gap_and_an_eviction()
    {
        // N = 3
        // H   L   C    TR                               window TR sum   range           ratio   CHOP
        // 10  8   9    2                                -               -               -       (warming up)
        // 11  9   10   max(2, |11-9|, |9-9|)   = 2      -               -               -       (warming up)
        // 12  10  11   max(2, |12-10|, |10-10|)= 2      6               12 - 8  = 4     3/2     100 * log10(1.5) / log10(3)
        // 16  14  15   max(2, |16-11|, |14-11|)= 5      9               16 - 9  = 7     9/7     100 * log10(9/7) / log10(3)   gap up
        // 15  11  12   max(4, |15-15|, |11-15|)= 4      11              16 - 10 = 6     11/6    100 * log10(11/6) / log10(3)
        //
        // The expected figures are 100 * ln(ratio) / ln(3), worked out to 18 places with exact big-integer arithmetic, independently of the engine:
        // ln 1.5 = 0.405465108108164382, ln(9/7) = 0.251314428280906078, ln(11/6) = 0.606135803570315543,
        // ln 3 = 1.098612288668109691.
        ChoppinessIndex chop = new(3);
        (decimal High, decimal Low, decimal Close, decimal? Expected)[] rows =
        [
            (10m, 8m, 9m, null),
            (11m, 9m, 10m, null),
            (12m, 10m, 11m, 36.907024642854256290m),
            (16m, 14m, 15m, 22.875625083857773993m),
            (15m, 11m, 12m, 55.172858507268064394m),
        ];

        foreach ((decimal high, decimal low, decimal close, decimal? expected) in rows)
        {
            chop.Update(Make.Bar(high, low, close));
            Assert.Equal(expected.HasValue, chop.IsInitialized);
            if (expected is { } value)
            {
                Check.Close(value, chop.Value, 0.000000000000001m);
            }
        }
    }

    [Theory]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(14)]
    public void Values_match_a_from_scratch_evaluation_on_the_bar_series(int period)
    {
        // Recomputes each full window from the raw bars with System.Math logarithms, which share no code with the
        // decimal series the indicator uses. Doubles carry about 15 digits, hence the looser tolerance.
        ChoppinessIndex chop = new(period);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            chop.Update(Make.Bar(Series.Bars[i]));
            Assert.Equal(i >= period - 1, chop.IsInitialized);
            if (i < period - 1)
            {
                continue;
            }

            decimal sum = 0m;
            decimal highest = decimal.MinValue;
            decimal lowest = decimal.MaxValue;
            for (int j = i - period + 1; j <= i; j++)
            {
                Ohlcv bar = Series.Bars[j];
                decimal tr = bar.High - bar.Low;
                if (j > 0)
                {
                    decimal previous = Series.Bars[j - 1].Close;
                    tr = Math.Max(tr, Math.Max(Math.Abs(bar.High - previous), Math.Abs(bar.Low - previous)));
                }

                sum += tr;
                highest = Math.Max(highest, bar.High);
                lowest = Math.Min(lowest, bar.Low);
            }

            double expected = 100d * Math.Log10((double)(sum / (highest - lowest))) / Math.Log10(period);
            Check.Close((decimal)expected, chop.Value, 0.000000001m, because: $"index {i}");
        }
    }

    [Fact]
    public void A_window_with_no_price_range_reads_one_hundred()
    {
        // Flat bars after a move: the window's highest high equals its lowest low, so there is nothing to divide by.
        // The first flat bar still reaches back to the previous close (TR 5), the convention holds regardless.
        ChoppinessIndex chop = new(3);
        chop.Update(Make.Bar(high: 106m, low: 104m, close: 105m));
        for (int i = 0; i < 3; i++)
        {
            chop.Update(Make.Bar(high: 100m, low: 100m, close: 100m));
        }

        Assert.True(chop.IsInitialized);
        Assert.Equal(100m, chop.Value);

        for (int i = 0; i < 3; i++)
        {
            chop.Update(Make.Bar(high: 100m, low: 100m, close: 100m));
        }

        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void A_straight_run_through_the_range_reads_zero()
    {
        // Each bar opens where the last one closed and the window's range is exactly the sum of its true ranges.
        ChoppinessIndex chop = new(4);
        decimal low = 100m;
        for (int i = 0; i < 10; i++)
        {
            chop.Update(Make.Bar(high: low + 1m, low: low, close: low + 1m));
            low += 1m;
        }

        Assert.Equal(0m, chop.Value);
    }

    [Fact]
    public void It_becomes_initialized_on_exactly_the_Nth_bar()
    {
        ChoppinessIndex chop = new(4);
        Assert.False(chop.HasInputs);

        for (int i = 1; i <= 3; i++)
        {
            chop.Update(Make.Bar(high: 11m, low: 9m, close: 10m));
            Assert.True(chop.HasInputs);
            Assert.False(chop.IsInitialized, $"after {i} bars");
            Assert.Equal(0m, chop.Value);
        }

        chop.Update(Make.Bar(high: 11m, low: 9m, close: 10m));
        Assert.True(chop.IsInitialized);
    }

    [Fact]
    public void Raw_values_use_the_change_between_inputs_as_true_range()
    {
        // 100, 104, 101: TR 0, 4, 3. Sum 7, range 4, so 100 * log10(7/4) / log10(3).
        // ln(7/4) = 0.559615787935422686 and ln 3 = 1.098612288668109691.
        ChoppinessIndex chop = new(3);

        chop.UpdateRaw(100m);
        chop.UpdateRaw(104m);
        chop.UpdateRaw(101m);

        Check.Close(50.938424201850738586m, chop.Value, 0.000000000000001m);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    [InlineData(-14)]
    public void A_period_below_two_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChoppinessIndex(period));
    }

    [Fact]
    public void Reset_forgets_the_window_and_the_previous_close()
    {
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 1001m, low: 999m, close: 1000m));
        chop.Update(Make.Bar(high: 1001m, low: 999m, close: 1000m));

        chop.Reset();

        Assert.False(chop.HasInputs);
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        // With the old close (1000) still in memory the first true range would be 991 and the value far above 100.
        chop.Update(Make.Bar(high: 2m, low: 1m, close: 2m));
        chop.Update(Make.Bar(high: 3m, low: 2m, close: 3m));
        Assert.Equal(0m, chop.Value);
    }
}
