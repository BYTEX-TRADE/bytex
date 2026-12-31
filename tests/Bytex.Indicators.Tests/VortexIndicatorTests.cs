using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Vortex Indicator (Botes and Siepman, 2010). For each bar after the first:
//   VM+ = |high - previous low|, VM- = |low - previous high|,
//   TR  = max(high - low, |high - previous close|, |low - previous close|).
// Plus = sum(VM+) / sum(TR) and Minus = sum(VM-) / sum(TR) over the last
// `period` transitions, so the first value needs period + 1 bars.
// Every expected value below is derived by hand from that definition, and the
// long-series test compares against a from-scratch reference written directly
// from the definition, not against the indicator's own arithmetic.
public class VortexIndicatorTests
{
    [Fact]
    public void The_starter_vector_gives_eight_sixths_and_three_sixths()
    {
        // Bars (high, low, close): (10,8,9), (12,9,11), (13,10,12), period 2.
        // Transition 1: VM+ = |12-8| = 4, VM- = |9-10| = 1, TR = max(3, 3, 0) = 3.
        // Transition 2: VM+ = |13-9| = 4, VM- = |10-12| = 2, TR = max(3, 2, 1) = 3.
        // Plus = (4+4)/6 = 8/6, Minus = (1+2)/6 = 3/6.
        VortexIndicator vortex = new(2);
        vortex.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        vortex.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        vortex.Update(Make.Bar(high: 13m, low: 10m, close: 12m));

        Assert.True(vortex.IsInitialized);
        Check.Close(8m / 6m, vortex.Plus);
        Check.Close(3m / 6m, vortex.Minus);
    }

    [Fact]
    public void The_mirror_downtrend_swaps_the_two_lines()
    {
        // (13,10,12), (12,9,11), (10,8,9), period 2.
        // Transition 1: VM+ = |12-10| = 2, VM- = |9-13| = 4, TR = max(3, 0, 3) = 3.
        // Transition 2: VM+ = |10-9| = 1, VM- = |8-12| = 4, TR = max(2, 2, 3) = 3.
        // Plus = 3/6, Minus = 8/6.
        VortexIndicator vortex = new(2);
        vortex.Update(Make.Bar(high: 13m, low: 10m, close: 12m));
        vortex.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        vortex.Update(Make.Bar(high: 10m, low: 8m, close: 9m));

        Check.Close(3m / 6m, vortex.Plus);
        Check.Close(8m / 6m, vortex.Minus);
    }

    [Fact]
    public void The_oldest_transition_leaves_the_window()
    {
        // Starter bars plus a fourth bar (11,9,10), period 2. The window now
        // holds transitions 2 and 3 only:
        // Transition 2: VM+ = 4, VM- = 2, TR = 3 (as above).
        // Transition 3: VM+ = |11-10| = 1, VM- = |9-13| = 4,
        //               TR = max(2, |11-12|, |9-12|) = 3.
        // Plus = (4+1)/6 = 5/6, Minus = (2+4)/6 = 1.
        VortexIndicator vortex = new(2);
        vortex.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        vortex.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        vortex.Update(Make.Bar(high: 13m, low: 10m, close: 12m));
        vortex.Update(Make.Bar(high: 11m, low: 9m, close: 10m));

        Check.Close(5m / 6m, vortex.Plus);
        Check.Close(1m, vortex.Minus);
    }

    [Fact]
    public void True_range_includes_the_gap_against_the_previous_close()
    {
        // Period 1, bars (10,8,9) then (20,18,19): the bar itself spans 2, but
        // TR = max(2, |20-9|, |18-9|) = 11. VM+ = |20-8| = 12, VM- = |18-10| = 8.
        VortexIndicator vortex = new(1);
        vortex.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        vortex.Update(Make.Bar(high: 20m, low: 18m, close: 19m));

        Check.Close(12m / 11m, vortex.Plus);
        Check.Close(8m / 11m, vortex.Minus);
    }

    [Fact]
    public void It_is_not_initialized_until_period_plus_one_bars()
    {
        VortexIndicator vortex = new(3);
        Assert.False(vortex.HasInputs);
        Assert.False(vortex.IsInitialized);

        for (int i = 0; i < 3; i++)
        {
            vortex.Update(Make.Bar(Series.Bars[i]));
            Assert.True(vortex.HasInputs);
            Assert.False(vortex.IsInitialized, $"after {i + 1} bars");
            Assert.Equal((0m, 0m), (vortex.Plus, vortex.Minus));
        }

        vortex.Update(Make.Bar(Series.Bars[3]));
        Assert.True(vortex.IsInitialized);
    }

    [Fact]
    public void Flat_bars_read_zero_instead_of_dividing_by_zero()
    {
        VortexIndicator vortex = new(2);
        for (int i = 0; i < 3; i++)
        {
            vortex.Update(Make.Bar(high: 5m, low: 5m, close: 5m));
        }

        Assert.True(vortex.IsInitialized);
        Assert.Equal((0m, 0m), (vortex.Plus, vortex.Minus));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(14)]
    public void Both_lines_match_a_from_scratch_reference(int period)
    {
        VortexIndicator vortex = new(period);
        int compared = 0;

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            vortex.Update(Make.Bar(Series.Bars[i]));
            if (i >= period)
            {
                (decimal plus, decimal minus) = Reference(Series.Bars, i, period);
                Check.Close(plus, vortex.Plus, because: $"Plus, index {i}");
                Check.Close(minus, vortex.Minus, because: $"Minus, index {i}");
                compared++;
            }
        }

        Assert.Equal(Series.Bars.Length - period, compared);
    }

    [Fact]
    public void The_factory_creates_it_by_name()
    {
        BuiltinIndicatorFactory factory = new();

        VortexIndicator byDefault = Assert.IsType<VortexIndicator>(
            factory.Create("VORTEX", new Dictionary<string, string>()));
        Assert.Equal("VORTEX(14)", byDefault.Name);
        Assert.Equal(VortexIndicator.DefaultPeriod, byDefault.Period);

        VortexIndicator custom = Assert.IsType<VortexIndicator>(
            factory.Create("VORTEX", new Dictionary<string, string> { ["period"] = "7" }));
        Assert.Equal("VORTEX(7)", custom.Name);
        Assert.Equal(7, custom.Period);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-14)]
    public void A_period_below_one_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new VortexIndicator(period));
    }

    [Fact]
    public void Reset_forgets_the_previous_bar_and_the_window()
    {
        VortexIndicator vortex = new(2);
        for (int i = 0; i < 8; i++)
        {
            vortex.Update(Make.Bar(high: 1000m - 10m * i, low: 990m - 10m * i, close: 995m - 10m * i));
        }

        vortex.Reset();

        Assert.False(vortex.HasInputs);
        Assert.False(vortex.IsInitialized);
        Assert.Equal((0m, 0m), (vortex.Plus, vortex.Minus));

        // The starter vector again: any leftover state from the downtrend
        // above would move these values.
        vortex.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        vortex.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        vortex.Update(Make.Bar(high: 13m, low: 10m, close: 12m));

        Check.Close(8m / 6m, vortex.Plus);
        Check.Close(3m / 6m, vortex.Minus);
    }

    // From-scratch evaluation of the definition over the `period` transitions
    // ending at bar `end`, written independently of the indicator.
    private static (decimal Plus, decimal Minus) Reference(Ohlcv[] bars, int end, int period)
    {
        decimal plus = 0m;
        decimal minus = 0m;
        decimal range = 0m;
        for (int i = end - period + 1; i <= end; i++)
        {
            plus += Math.Abs(bars[i].High - bars[i - 1].Low);
            minus += Math.Abs(bars[i].Low - bars[i - 1].High);
            range += Math.Max(
                bars[i].High - bars[i].Low,
                Math.Max(Math.Abs(bars[i].High - bars[i - 1].Close), Math.Abs(bars[i].Low - bars[i - 1].Close)));
        }

        return range == 0m ? (0m, 0m) : (plus / range, minus / range);
    }
}
