using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// CHOP = 100 * log10(sum of true ranges / (highest high - lowest low)) / log10(period).
// True range uses the previous close; the first bar's true range is its high-low range.
// A straight trend retraces nothing (ratio 1, CHOP 0); a window that retraces its whole
// range every bar has ratio = period (CHOP 100).
public class ChoppinessIndexTests
{
    // The logarithm is evaluated in decimal; 1e-12 is far tighter than any price can express
    // and far looser than the implementation's own error.
    private const decimal LogTolerance = 0.000000000001m;

    [Fact]
    public void The_starter_worked_examples_give_zero_and_one_hundred()
    {
        // Period 2, bars (2,1,2), (3,2,3): true ranges 1 and max(1, |3-2|, |2-2|) = 1,
        // sum 2 over a range of 3 - 1 = 2, ratio 1, log10(1) = 0.
        ChoppinessIndex trending = new(2);
        trending.Update(Make.Bar(high: 2m, low: 1m, close: 2m));
        trending.Update(Make.Bar(high: 3m, low: 2m, close: 3m));
        Assert.True(trending.IsInitialized);
        Assert.Equal(0m, trending.Value);

        // Two repetitions of (2,0,1): true ranges 2 and 2, sum 4 over a range of 2,
        // ratio 2 = period, so the logarithms cancel and CHOP is 100.
        ChoppinessIndex sideways = new(2);
        sideways.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        sideways.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        Assert.True(sideways.IsInitialized);
        Assert.Equal(100m, sideways.Value);
    }

    [Fact]
    public void A_ratio_of_two_at_period_four_reads_fifty()
    {
        // True ranges 2, 2, 0, 0 sum to 4 over a range of 2: ratio 2, and
        // 100 * log10(2) / log10(4) = 100 / 2 = 50.
        ChoppinessIndex chop = new(4);
        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        chop.Update(Make.Bar(high: 1m, low: 1m, close: 1m));
        chop.Update(Make.Bar(high: 1m, low: 1m, close: 1m));

        Assert.True(chop.IsInitialized);
        Check.Close(50m, chop.Value, LogTolerance);
    }

    [Fact]
    public void A_straight_trend_reads_zero()
    {
        // Each bar steps up by its own range: every true range is 1, the sum is the
        // period, and the window range is the period too. Ratio 1.
        ChoppinessIndex chop = new(10);
        for (int i = 0; i < 10; i++)
        {
            chop.Update(Make.Bar(high: i + 1m, low: i, close: i + 1m));
        }

        Assert.True(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(6)]
    [InlineData(14)]
    public void Streaming_matches_a_from_scratch_recomputation_on_the_bar_series(int period)
    {
        // The reference recomputes every reading from the raw bars with a double logarithm,
        // sharing no code with the indicator: window eviction, gaps against the previous
        // close and the warm-up convention are all checked against it bar by bar.
        ChoppinessIndex chop = new(period);
        for (int i = 0; i < Series.Bars.Length; i++)
        {
            chop.Update(Make.Bar(Series.Bars[i]));
            Assert.Equal(i + 1 >= period, chop.IsInitialized);
            Check.Close(ReferenceChop(Series.Bars, i, period), chop.Value, 0.000000001m, because: $"index {i}");
        }
    }

    [Fact]
    public void A_flat_window_reads_one_hundred_not_an_error()
    {
        // Highest high equals lowest low, so the ratio is 0/0. The documented convention
        // is 100: the limit of ever-smaller oscillations inside a shrinking range.
        ChoppinessIndex chop = new(5);
        for (int i = 0; i < 8; i++)
        {
            chop.Update(Make.Bar(high: 50m, low: 50m, close: 50m));
        }

        Assert.True(chop.IsInitialized);
        Assert.Equal(100m, chop.Value);

        // The same market with a whisper of range reads 100 through the formula itself:
        // true ranges of 0.02 sum to 0.10 over a range of 0.02, ratio 5 = period.
        ChoppinessIndex whisper = new(5);
        for (int i = 0; i < 5; i++)
        {
            whisper.Update(Make.Bar(high: 50.01m, low: 49.99m, close: 50m));
        }

        Check.Close(100m, whisper.Value, LogTolerance);
    }

    [Fact]
    public void Warm_up_reports_the_partial_window_and_initializes_on_the_periodth_bar()
    {
        ChoppinessIndex chop = new(5);
        Assert.False(chop.HasInputs);
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        Assert.True(chop.HasInputs);
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        // Two bars retracing their whole range already read 100 over the partial window,
        // with the denominator counting the bars seen; the flag still waits for five.
        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        Assert.False(chop.IsInitialized);
        Assert.Equal(100m, chop.Value);

        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        Assert.False(chop.IsInitialized);

        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        Assert.True(chop.IsInitialized);
        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void A_gap_into_the_window_saturates_at_one_hundred()
    {
        // The second bar gaps from a close of 0 to a 99-100 range, so its true range is
        // 100. Once the first bar leaves the period-2 window the sum (100 + 1) dwarfs the
        // window's own range of 1; the reading saturates at 100 instead of passing it.
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 1m, low: 0m, close: 0m));
        chop.Update(Make.Bar(high: 100m, low: 99m, close: 99m));
        chop.Update(Make.Bar(high: 100m, low: 99m, close: 100m));

        Assert.True(chop.IsInitialized);
        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void Raw_values_measure_the_travel_between_inputs()
    {
        // Inputs 100, 102, 100, 102: true ranges 0, 2, 2, 2 sum to 6 over a range of 2,
        // ratio 3, and 100 * log10(3) / log10(4) = 79.2481250360578...
        ChoppinessIndex chop = new(4);
        chop.UpdateRaw(100m);
        chop.UpdateRaw(102m);
        chop.UpdateRaw(100m);
        chop.UpdateRaw(102m);

        Assert.True(chop.IsInitialized);
        Check.Close(79.2481250360578m, chop.Value, 0.000000001m);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    [InlineData(-14)]
    public void A_period_below_two_is_rejected(int period)
    {
        // log10(1) = 0 would be the denominator.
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

        // With the old close (1000) still in memory the second bar's true range would be
        // measured against it and the reading would saturate at 100, not trend at 0.
        chop.Update(Make.Bar(high: 2m, low: 1m, close: 2m));
        chop.Update(Make.Bar(high: 3m, low: 2m, close: 3m));
        Assert.Equal(0m, chop.Value);
    }

    // From-scratch CHOP at bar `index`: true ranges are derived over the whole series first
    // (each against the previous close, the first from its own range), then the last
    // min(index + 1, period) of them are summed over that window's high-low range.
    private static decimal ReferenceChop(Ohlcv[] bars, int index, int period)
    {
        int count = Math.Min(index + 1, period);
        if (count < 2)
        {
            return 0m;
        }

        decimal sum = 0m;
        decimal highest = decimal.MinValue;
        decimal lowest = decimal.MaxValue;
        for (int i = index - count + 1; i <= index; i++)
        {
            decimal trueRange = bars[i].High - bars[i].Low;
            if (i > 0)
            {
                trueRange = Math.Max(trueRange,
                    Math.Max(Math.Abs(bars[i].High - bars[i - 1].Close), Math.Abs(bars[i].Low - bars[i - 1].Close)));
            }

            sum += trueRange;
            highest = Math.Max(highest, bars[i].High);
            lowest = Math.Min(lowest, bars[i].Low);
        }

        decimal range = highest - lowest;
        if (range == 0m)
        {
            return 100m;
        }

        double ratio = Math.Clamp((double)(sum / range), 1.0, count);
        return (decimal)(100.0 * Math.Log10(ratio) / Math.Log10(count));
    }
}
