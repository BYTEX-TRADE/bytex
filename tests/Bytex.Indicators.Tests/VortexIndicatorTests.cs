using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Vortex (Botes & Siepman, 2010): over the last `period` transitions,
// Plus = sum|high - previousLow| / sum(trueRange),
// Minus = sum|low - previousHigh| / sum(trueRange),
// trueRange = max(high - low, |high - previousClose|, |low - previousClose|).
// Every expectation below is worked from that definition by hand or by the plain
// reference at the bottom of this file, never read back from the indicator.
public class VortexIndicatorTests
{
    [Fact]
    public void The_starter_vector_gives_eight_sixths_and_three_sixths()
    {
        // Transitions: (12,9,11) after (10,8,9): VM+ = |12-8| = 4, VM- = |9-10| = 1,
        // TR = max(3, |12-9|, |9-9|) = 3. (13,10,12) after (12,9,11): VM+ = |13-9| = 4,
        // VM- = |10-12| = 2, TR = max(3, |13-11|, |10-11|) = 3.
        // Sums: VM+ 8, VM- 3, TR 6, so Plus = 8/6 and Minus = 3/6.
        VortexIndicator vortex = new(2);
        vortex.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        Assert.False(vortex.IsInitialized);

        vortex.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        Assert.False(vortex.IsInitialized);

        vortex.Update(Make.Bar(high: 13m, low: 10m, close: 12m));
        Assert.True(vortex.IsInitialized);
        Check.Close(8m / 6m, vortex.Plus);
        Check.Close(3m / 6m, vortex.Minus);
        Check.Close(8m / 6m - 3m / 6m, vortex.Value);
    }

    [Fact]
    public void A_steady_uptrend_reads_plus_above_minus_and_the_downtrend_mirrors_it()
    {
        // Each bar rises 1 with range 1 and closes at its high: VM+ = |H - prevL| = 2,
        // VM- = |L - prevH| = 0, TR = max(1, |H - prevC| = 1, |L - prevC| = 0) = 1.
        VortexIndicator up = new(4);
        for (int i = 0; i < 10; i++)
        {
            up.Update(Make.Bar(high: 11m + i, low: 10m + i, close: 11m + i));
        }

        Check.Close(2m, up.Plus);
        Assert.Equal(0m, up.Minus);

        VortexIndicator down = new(4);
        for (int i = 0; i < 10; i++)
        {
            down.Update(Make.Bar(high: 100m - i, low: 99m - i, close: 99m - i));
        }

        Assert.Equal(0m, down.Plus);
        Check.Close(2m, down.Minus);
    }

    [Fact]
    public void A_gap_counts_in_true_range_and_in_the_movement_it_travelled()
    {
        // Period 1: (10,8,9) then a gap up to (20,18,19). VM+ = |20-8| = 12,
        // VM- = |18-10| = 8, TR = max(2, |20-9| = 11, |18-9| = 9) = 11.
        VortexIndicator vortex = new(1);
        vortex.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        vortex.Update(Make.Bar(high: 20m, low: 18m, close: 19m));

        Check.Close(12m / 11m, vortex.Plus);
        Check.Close(8m / 11m, vortex.Minus);
    }

    [Fact]
    public void A_flat_window_reads_zero_on_both_lines_once_full()
    {
        VortexIndicator vortex = new(3);
        for (int i = 0; i < 4; i++)
        {
            vortex.Update(Make.Bar(high: 10m, low: 10m, close: 10m));
        }

        Assert.True(vortex.IsInitialized);
        Assert.Equal(0m, vortex.Plus);
        Assert.Equal(0m, vortex.Minus);
        Assert.Equal(0m, vortex.Value);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(14)]
    public void Every_reading_matches_a_plain_reference_over_the_shared_series(int period)
    {
        VortexIndicator vortex = new(period);
        int compared = 0;
        for (int i = 0; i < Series.Bars.Length; i++)
        {
            vortex.Update(Make.Bar(Series.Bars[i]));
            if (Reference(Series.Bars, i, period) is { } expected)
            {
                Check.Close(expected.Plus, vortex.Plus, because: $"Plus, index {i}");
                Check.Close(expected.Minus, vortex.Minus, because: $"Minus, index {i}");
                compared++;
            }
            else
            {
                Assert.False(vortex.IsInitialized, $"index {i} should still be warming up");
            }
        }

        Assert.True(compared > 0);
    }

    [Fact]
    public void Reset_clears_the_window_and_the_previous_bar()
    {
        VortexIndicator vortex = new(2);
        vortex.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        vortex.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        vortex.Update(Make.Bar(high: 13m, low: 10m, close: 12m));
        Assert.True(vortex.IsInitialized);

        vortex.Reset();
        Assert.False(vortex.HasInputs);
        Assert.False(vortex.IsInitialized);
        Assert.Equal(0m, vortex.Plus);
        Assert.Equal(0m, vortex.Minus);

        // The same three bars after a reset reproduce the starter vector exactly,
        // which only holds if no previous bar survived the reset.
        vortex.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        vortex.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        vortex.Update(Make.Bar(high: 13m, low: 10m, close: 12m));
        Check.Close(8m / 6m, vortex.Plus);
        Check.Close(3m / 6m, vortex.Minus);
    }

    [Fact]
    public void A_period_below_one_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new VortexIndicator(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new VortexIndicator(-3));
    }

    [Fact]
    public void Single_values_cannot_feed_a_range_indicator()
    {
        VortexIndicator vortex = new(2);
        Assert.Throws<NotSupportedException>(() => vortex.UpdateRaw(10m));
    }

    [Fact]
    public void The_factory_builds_it_by_name()
    {
        BuiltinIndicatorFactory factory = new();
        VortexIndicator vortex = Assert.IsType<VortexIndicator>(
            factory.Create("VORTEX", new Dictionary<string, string> { ["period"] = "2" }));
        Assert.Equal(2, vortex.Period);
        Assert.Contains("VORTEX", factory.Names);
    }

    // Plain from-scratch evaluation of the definition over bars[0..index]:
    // null while fewer than `period` transitions exist.
    private static (decimal Plus, decimal Minus)? Reference(
        IReadOnlyList<Ohlcv> bars, int index, int period)
    {
        if (index < period)
        {
            return null;
        }

        decimal plus = 0m;
        decimal minus = 0m;
        decimal range = 0m;
        for (int i = index - period + 1; i <= index; i++)
        {
            decimal high = bars[i].High;
            decimal low = bars[i].Low;
            decimal previousHigh = bars[i - 1].High;
            decimal previousLow = bars[i - 1].Low;
            decimal previousClose = bars[i - 1].Close;
            plus += Math.Abs(high - previousLow);
            minus += Math.Abs(low - previousHigh);
            range += Math.Max(high - low,
                Math.Max(Math.Abs(high - previousClose), Math.Abs(low - previousClose)));
        }

        return range == 0m ? (0m, 0m) : (plus / range, minus / range);
    }
}
