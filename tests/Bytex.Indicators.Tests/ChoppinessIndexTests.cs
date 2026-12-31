using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Choppiness index: 100 * log10(sum(trueRange) / (highestHigh - lowestLow)) / log10(period), true range
// against the previous close and the first bar's true range its own high-low. Every expectation below is
// worked from that formula by hand; the one irrational value is a calculator value, checked to 1e-9
// because the logarithm is evaluated in double precision.
public class ChoppinessIndexTests
{
    [Fact]
    public void A_clean_trend_reads_zero()
    {
        // Period 2, bars (high, low, close) = (2, 1, 2), (3, 2, 3):
        // true ranges 2 - 1 = 1 and max(1, |3 - 2|, |2 - 2|) = 1, sum 2; highest high - lowest low = 3 - 1 = 2.
        // The ratio inside the logarithm is 1, so the index is 0.
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 2m, low: 1m, close: 2m));
        chop.Update(Make.Bar(high: 3m, low: 2m, close: 3m));

        Assert.True(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);
    }

    [Fact]
    public void Covering_the_same_ground_twice_reads_one_hundred()
    {
        // Period 2, two repetitions of (2, 0, 1): true ranges 2 and max(2, |2 - 1|, |0 - 1|) = 2, sum 4;
        // highest high - lowest low = 2. The ratio is 2 = the period, so log10(2) / log10(2) gives 100.
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));

        Assert.True(chop.IsInitialized);
        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void A_ratio_of_two_over_four_bars_reads_fifty()
    {
        // Period 4, bars (3, 1, 2), (4, 2, 3), (5, 3, 4), (4, 2, 3): every true range is 2
        // (each bar spans 2 and neither gap term exceeds it), sum 8; highest high - lowest low = 5 - 1 = 4.
        // Ratio 2, and log10(2) / log10(4) is exactly one half, so the index is 50.
        ChoppinessIndex chop = new(4);
        chop.Update(Make.Bar(high: 3m, low: 1m, close: 2m));
        chop.Update(Make.Bar(high: 4m, low: 2m, close: 3m));
        chop.Update(Make.Bar(high: 5m, low: 3m, close: 4m));
        chop.Update(Make.Bar(high: 4m, low: 2m, close: 3m));

        Check.Close(50m, chop.Value, tolerance: 0.000000001m);
    }

    [Fact]
    public void An_intermediate_value_matches_the_formula()
    {
        // Period 2, bars (4, 2, 4), (5, 3, 5): true ranges 2 and max(2, |5 - 4|, |3 - 4|) = 2, sum 4;
        // highest high - lowest low = 5 - 2 = 3. 100 * log10(4/3) / log10(2) = 41.50374992788437...
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 4m, low: 2m, close: 4m));
        chop.Update(Make.Bar(high: 5m, low: 3m, close: 5m));

        Check.Close(41.50374992788437m, chop.Value, tolerance: 0.000000001m);
    }

    [Fact]
    public void The_window_slides_and_forgets_the_oldest_bar()
    {
        // Period 2. (2, 1, 2), (3, 2, 3) is the clean trend above and reads 0. Adding (3, 2, 2) drops the
        // first bar: true ranges 1 and max(1, |3 - 3|, |2 - 3|) = 1, sum 2, over a range of 3 - 2 = 1,
        // ratio 2, so the index is 100.
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 2m, low: 1m, close: 2m));
        chop.Update(Make.Bar(high: 3m, low: 2m, close: 3m));
        Assert.Equal(0m, chop.Value);

        chop.Update(Make.Bar(high: 3m, low: 2m, close: 2m));
        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void It_reports_zero_until_the_window_is_full()
    {
        ChoppinessIndex chop = new(4);
        Assert.False(chop.HasInputs);
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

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
    public void A_completely_flat_window_reads_the_neutral_midpoint()
    {
        // Highest high equals lowest low and every true range is zero, so the ratio is 0/0. The documented
        // convention is the neutral 50, as with a flat stochastic window.
        ChoppinessIndex chop = new(3);
        for (int i = 0; i < 3; i++)
        {
            chop.Update(Make.Bar(high: 50m, low: 50m, close: 50m));
        }

        Assert.True(chop.IsInitialized);
        Assert.Equal(50m, chop.Value);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    [InlineData(-14)]
    public void A_period_below_two_is_rejected(int period)
    {
        // log10(1) is zero, so a one-bar period would divide by zero.
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChoppinessIndex(period));
    }

    [Fact]
    public void Raw_values_measure_the_travel_between_inputs()
    {
        ChoppinessIndex chop = new(2);

        chop.UpdateRaw(1m); // true range 0
        chop.UpdateRaw(2m); // true range |2 - 1| = 1, sum 1 over a range of 1: ratio 1
        Assert.Equal(0m, chop.Value);

        chop.UpdateRaw(1m); // true range 1 again, sum 2 over a range of 1: ratio 2
        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void Reset_forgets_the_previous_close_and_the_window()
    {
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 1001m, low: 999m, close: 1000m));
        chop.Update(Make.Bar(high: 1001m, low: 999m, close: 1000m));
        Assert.True(chop.IsInitialized);

        chop.Reset();

        Assert.False(chop.HasInputs);
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        // With the old close (1000) still in memory the first true range would be 991 and the
        // second bar would not reproduce the clean-trend zero.
        chop.Update(Make.Bar(high: 2m, low: 1m, close: 2m));
        chop.Update(Make.Bar(high: 3m, low: 2m, close: 3m));
        Assert.Equal(0m, chop.Value);
    }
}
