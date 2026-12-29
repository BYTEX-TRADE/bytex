using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Choppiness Index: 100 * log10(sum(trueRange) / (highestHigh - lowestLow)) / log10(period)
// over the last `period` bars. The first bar's true range is high - low; later bars
// measure against the previous close. A completely flat window reports 0.
// The logarithm runs in double precision, so expectations use a 1e-12 tolerance.
public class ChoppinessIndexTests
{
    private const decimal Tolerance = 0.000000000001m;

    [Fact]
    public void A_clean_march_reads_zero()
    {
        // Period 2, bars (2,1,2) then (3,2,3): true ranges 1 and max(1, |3-2|, |2-2|) = 1,
        // sum 2; highest high - lowest low = 3 - 1 = 2; ratio 1, log10(1) = 0.
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(2m, 1m, 2m));
        Assert.False(chop.IsInitialized);
        chop.Update(Make.Bar(3m, 2m, 3m));
        Assert.True(chop.IsInitialized);
        Check.Close(0m, chop.Value, Tolerance);
    }

    [Fact]
    public void Full_retracement_reads_one_hundred()
    {
        // Two repetitions of (2,0,1): true ranges 2 and max(2, |2-1|, |0-1|) = 2, sum 4;
        // range 2 - 0 = 2; ratio 2, and log10(2) / log10(2) = 1.
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(2m, 0m, 1m));
        chop.Update(Make.Bar(2m, 0m, 1m));
        Check.Close(100m, chop.Value, Tolerance);
    }

    [Fact]
    public void Values_match_a_hand_computed_window()
    {
        // Period 3, bars (10,8,9), (11,9,10), (12,10,11): every true range is 2, sum 6;
        // highest high - lowest low = 12 - 8 = 4; ratio 1.5;
        // 100 * log10(1.5) / log10(3) = 36.90702464285425...
        ChoppinessIndex chop = new(3);
        chop.Update(Make.Bar(10m, 8m, 9m));
        chop.Update(Make.Bar(11m, 9m, 10m));
        Assert.False(chop.IsInitialized);
        chop.Update(Make.Bar(12m, 10m, 11m));
        Assert.True(chop.IsInitialized);
        Check.Close(36.90702464285425m, chop.Value, Tolerance);
    }

    [Fact]
    public void The_window_rolls_old_bars_out()
    {
        // Period 2: after (2,0,1), (2,0,1) the value is 100. A third bar (4,3,4) evicts
        // the first: true ranges max(2, |2-1|, |0-1|) = 2 and max(1, |4-1|, |3-1|) = 3,
        // sum 5; range 4 - 0 = 4; ratio 1.25; 100 * log10(1.25) / log10(2) = 32.19280948873625...
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(2m, 0m, 1m));
        chop.Update(Make.Bar(2m, 0m, 1m));
        chop.Update(Make.Bar(4m, 3m, 4m));
        Check.Close(32.19280948873625m, chop.Value, Tolerance);
    }

    [Fact]
    public void A_completely_flat_window_reports_zero()
    {
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(5m, 5m, 5m));
        chop.Update(Make.Bar(5m, 5m, 5m));
        Assert.True(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    [InlineData(-3)]
    public void Period_below_two_is_refused(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChoppinessIndex(period));
    }

    [Fact]
    public void Reset_clears_state_and_the_first_bar_starts_fresh()
    {
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(2m, 0m, 1m));
        chop.Update(Make.Bar(2m, 0m, 1m));
        chop.Reset();
        Assert.False(chop.HasInputs);
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        // After reset the next bar is a first bar again: its true range is high - low,
        // not measured against the pre-reset close.
        chop.Update(Make.Bar(2m, 1m, 2m));
        chop.Update(Make.Bar(3m, 2m, 3m));
        Check.Close(0m, chop.Value, Tolerance);
    }

    [Fact]
    public void The_factory_creates_it_by_key()
    {
        BuiltinIndicatorFactory factory = new();
        Assert.Equal("CHOP(14)", factory.Create("CHOP", new Dictionary<string, string>()).Name);
        Assert.Equal("CHOP(5)", factory.Create("chop", new Dictionary<string, string> { ["period"] = "5" }).Name);
    }
}
