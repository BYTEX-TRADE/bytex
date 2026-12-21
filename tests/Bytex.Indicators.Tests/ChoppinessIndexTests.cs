using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Choppiness = 100 * log10(sum of true range / (highest high - lowest low)) / log10(period).
// True range uses the previous close after the first bar.
// A zero range (highest high == lowest low) is reported as the 50 midpoint.
public class ChoppinessIndexTests
{
    [Fact]
    public void Two_bars_that_fill_the_range_exactly_read_zero()
    {
        // period = 2
        // bar 1 (2,1,2): true range 1. bar 2 (3,2,3): true range max(1, |3-2|, |2-2|) = 1.
        // sum = 2, range = 3 - 1 = 2, ratio = 1, log10(1) = 0.
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 2m, low: 1m, close: 2m));
        Assert.False(chop.IsInitialized);

        chop.Update(Make.Bar(high: 3m, low: 2m, close: 3m));
        Assert.True(chop.IsInitialized);
        Check.Close(0m, chop.Value);
    }

    [Fact]
    public void Two_repeated_bars_with_sum_twice_the_range_read_100()
    {
        // period = 2, bars (2,0,1) twice.
        // true range 2, then max(2, |2-1|, |0-1|) = 2, sum = 4, range = 2 - 0 = 2, ratio = 2.
        // 100 * log10(2) / log10(2) = 100.
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        Check.Close(100m, chop.Value);
    }

    [Fact]
    public void True_range_uses_the_previous_close_across_a_gap()
    {
        // period = 3
        // bar  H   L   C    true range
        // 1    10  8   9    2  (high - low, no previous close)
        // 2    12  9   11   3
        // 3    11  7   8    4  -> sum 9,  range 12 - 7 = 5,  100 * log10(9 / 5) / log10(3)
        // 4    20  18  19   12 (gap: 20 - 8) -> sum 19, range 20 - 7 = 13, 100 * log10(19 / 13) / log10(3)
        ChoppinessIndex chop = new(3);
        chop.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        chop.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        chop.Update(Make.Bar(high: 11m, low: 7m, close: 8m));
        Check.Close(53.502647928207m, chop.Value, 0.000000001m);

        chop.Update(Make.Bar(high: 20m, low: 18m, close: 19m));
        Check.Close(34.542633977358m, chop.Value, 0.000000001m);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(14)]
    public void It_agrees_with_a_from_scratch_calculation_over_a_long_series(int period)
    {
        List<(decimal High, decimal Low, decimal Close)> bars = [];
        ChoppinessIndex chop = new(period);
        decimal close = 100m;
        for (int i = 0; i < 200; i++)
        {
            // Deterministic walk with drifts, reversals and gaps.
            decimal open = close + (i * 7 % 11) - 5;
            decimal high = open + 1 + (i * 3 % 5);
            decimal low = open - 1 - (i * 5 % 7);
            close = low + ((high - low) * (i % 4) / 4m);
            bars.Add((high, low, close));
            chop.Update(Make.Bar(high: high, low: low, close: close));

            if (i < period - 1)
            {
                continue;
            }

            // Bar 0 has no previous close; comparing it with its own low leaves high - low.
            decimal sum = 0m;
            for (int j = i - period + 1; j <= i; j++)
            {
                decimal previous = j == 0 ? bars[0].Low : bars[j - 1].Close;
                sum += Math.Max(bars[j].High, previous) - Math.Min(bars[j].Low, previous);
            }

            List<(decimal High, decimal Low, decimal Close)> window = bars.GetRange(i - period + 1, period);
            decimal range = window.Max(b => b.High) - window.Min(b => b.Low);
            decimal expected = (decimal)(100 * Math.Log((double)(sum / range)) / Math.Log(period));
            Check.Close(expected, chop.Value, 0.000000001m, $"bar {i}");
        }
    }

    [Fact]
    public void A_flat_range_reads_as_the_midpoint()
    {
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 5m, low: 5m, close: 5m));
        chop.Update(Make.Bar(high: 5m, low: 5m, close: 5m));
        Check.Close(50m, chop.Value);
    }

    [Fact]
    public void It_reports_zero_and_is_not_initialized_before_period_bars()
    {
        ChoppinessIndex chop = new(4);
        for (int i = 1; i <= 3; i++)
        {
            chop.Update(Make.Bar(high: 10m + i, low: 5m, close: 7m));
            Assert.False(chop.IsInitialized, $"bar {i}");
            Check.Close(0m, chop.Value);
        }
    }

    [Fact]
    public void Reset_clears_the_window_so_a_replay_matches_the_first_run()
    {
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        chop.Reset();

        Assert.False(chop.IsInitialized);
        Check.Close(0m, chop.Value);

        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        Check.Close(100m, chop.Value);
    }

    [Fact]
    public void A_period_below_two_is_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChoppinessIndex(1));
    }
}
