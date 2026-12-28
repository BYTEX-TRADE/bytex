using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// CHOP = 100 * log10(sum(trueRange) / (highestHigh - lowestLow)) / log10(period),
// true range against the previous close, first bar's true range is its high-low.
public class ChoppinessIndexTests
{
    [Fact]
    public void Clean_directional_move_at_period_two_is_zero()
    {
        // TRs: 1, then max(1, |3-2|, |2-2|) = 1; sum 2, range 3-1 = 2, ratio 1, log10 = 0.
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 2m, low: 1m, close: 2m));
        Assert.False(chop.IsInitialized);
        chop.Update(Make.Bar(high: 3m, low: 2m, close: 3m));
        Assert.True(chop.IsInitialized);
        Check.Close(0m, chop.Value);
    }

    [Fact]
    public void Full_retracement_at_period_two_is_one_hundred()
    {
        // Two repetitions of (2,0,1): TRs 2 and max(2, |2-1|, |0-1|) = 2; sum 4, range 2,
        // ratio 2, so 100 * log10(2) / log10(2) = 100.
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        Check.Close(100m, chop.Value);
    }

    [Fact]
    public void Matches_hand_computed_value_with_a_gap()
    {
        // Period 3. Bars (H,L,C): (10,8,9) TR 2; (11,9,10) TR max(2,2,0)=2;
        // (15,13,14) TR max(2,5,3)=5. Sum 9, range 15-8=7.
        // CHOP = 100 * log10(9/7) / log10(3) = 22.876...
        ChoppinessIndex chop = new(3);
        chop.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        chop.Update(Make.Bar(high: 11m, low: 9m, close: 10m));
        chop.Update(Make.Bar(high: 15m, low: 13m, close: 14m));
        double expected = 100.0 * Math.Log10(9.0 / 7.0) / Math.Log10(3.0);
        Check.Close((decimal)expected, chop.Value);
    }

    [Fact]
    public void Zero_range_window_reports_one_hundred()
    {
        ChoppinessIndex chop = new(3);
        for (int i = 0; i < 3; i++)
        {
            chop.Update(Make.Bar(high: 5m, low: 5m, close: 5m));
        }

        Assert.True(chop.IsInitialized);
        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void Window_slides_and_reset_clears_state()
    {
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        Check.Close(100m, chop.Value);

        // Next bar gaps up cleanly: window is (2,0,1),(4,3,4), TRs 2 and max(1,3,2)=3,
        // sum 5, range 4-0=4, CHOP = 100 * log10(5/4) / log10(2) = 32.19...
        chop.Update(Make.Bar(high: 4m, low: 3m, close: 4m));
        double expected = 100.0 * Math.Log10(5.0 / 4.0) / Math.Log10(2.0);
        Check.Close((decimal)expected, chop.Value);

        chop.Reset();
        Assert.False(chop.HasInputs);
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);
    }

    [Fact]
    public void Period_below_two_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChoppinessIndex(1));
    }

    [Fact]
    public void Factory_creates_it_under_CHOP()
    {
        BuiltinIndicatorFactory factory = new();
        var indicator = factory.Create("CHOP", new Dictionary<string, string> { ["period"] = "14" });
        Assert.IsType<ChoppinessIndex>(indicator);
    }
}
