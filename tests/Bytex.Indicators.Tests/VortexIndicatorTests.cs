using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Vortex (Botes and Siepman, 2010). Over a window of N bar-to-bar transitions:
// VM+ = |high - previous low|, VM- = |low - previous high|,
// TR = max(high - low, |high - previous close|, |low - previous close|),
// VI+ = sum(VM+) / sum(TR), VI- = sum(VM-) / sum(TR).
// Expected values below are worked by hand from those definitions, and one
// test recomputes them with a plain reference loop over the raw bars.
public class VortexIndicatorTests
{
    [Fact]
    public void Two_transitions_give_the_hand_worked_ratios()
    {
        // Bars (high, low, close): (10,8,9), (12,9,11), (13,10,12).
        // Transition 1: VM+ = |12-8| = 4, VM- = |9-10| = 1,
        //               TR = max(3, |12-9|, |9-9|) = 3.
        // Transition 2: VM+ = |13-9| = 4, VM- = |10-12| = 2,
        //               TR = max(3, |13-11|, |10-11|) = 3.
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
    }

    [Fact]
    public void A_steady_downtrend_is_the_mirror_image()
    {
        // Reflecting every price (x -> 30 - x) swaps the two lines, so the
        // mirror of the case above reads Plus = 3/6 and Minus = 8/6.
        VortexIndicator vortex = new(2);
        vortex.Update(Make.Bar(high: 22m, low: 20m, close: 21m));
        vortex.Update(Make.Bar(high: 21m, low: 18m, close: 19m));
        vortex.Update(Make.Bar(high: 20m, low: 17m, close: 18m));

        Check.Close(3m / 6m, vortex.Plus);
        Check.Close(8m / 6m, vortex.Minus);
    }

    [Fact]
    public void The_window_rolls_old_transitions_out()
    {
        // Period 1 keeps only the latest transition: after the third bar of
        // the hand-worked case, Plus = 4/3 and Minus = 2/3.
        VortexIndicator vortex = new(1);
        vortex.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        vortex.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        Check.Close(4m / 3m, vortex.Plus);
        Check.Close(1m / 3m, vortex.Minus);

        vortex.Update(Make.Bar(high: 13m, low: 10m, close: 12m));
        Check.Close(4m / 3m, vortex.Plus);
        Check.Close(2m / 3m, vortex.Minus);
    }

    [Fact]
    public void A_flat_market_reads_zero_on_both_lines()
    {
        // Every bar at one price: all movements and true ranges are zero, and
        // the defined result is 0 rather than a division by zero.
        VortexIndicator vortex = new(3);
        for (int i = 0; i < 5; i++)
        {
            vortex.Update(Make.Bar(high: 10m, low: 10m, close: 10m));
        }

        Assert.True(vortex.IsInitialized);
        Assert.Equal(0m, vortex.Plus);
        Assert.Equal(0m, vortex.Minus);
    }

    [Fact]
    public void It_matches_a_plain_reference_loop_over_irregular_bars()
    {
        (decimal High, decimal Low, decimal Close)[] bars =
        [
            (10m, 8m, 9m), (12m, 9m, 11m), (11m, 7m, 8m), (14m, 10m, 13m),
            (13m, 12m, 12.5m), (15m, 11m, 14m), (12m, 9m, 10m), (16m, 13m, 15m),
        ];
        const int period = 4;

        VortexIndicator vortex = new(period);
        foreach ((decimal high, decimal low, decimal close) in bars)
        {
            vortex.Update(Make.Bar(high, low, close));
        }

        // Independent reference: sum the last `period` transitions from scratch.
        decimal plus = 0m, minus = 0m, range = 0m;
        for (int i = bars.Length - period; i < bars.Length; i++)
        {
            plus += Math.Abs(bars[i].High - bars[i - 1].Low);
            minus += Math.Abs(bars[i].Low - bars[i - 1].High);
            range += Math.Max(
                bars[i].High - bars[i].Low,
                Math.Max(Math.Abs(bars[i].High - bars[i - 1].Close), Math.Abs(bars[i].Low - bars[i - 1].Close)));
        }

        Assert.True(vortex.IsInitialized);
        Check.Close(plus / range, vortex.Plus);
        Check.Close(minus / range, vortex.Minus);
    }

    [Fact]
    public void Reset_returns_it_to_a_fresh_state()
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
    }
}
