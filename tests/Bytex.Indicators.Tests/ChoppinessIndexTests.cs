using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// CHOP(period) = 100 * log10(sum(trueRange) / (highestHigh - lowestLow)) / log10(period)
// over the last `period` bars. First bar TR = high - low; later TR uses the previous close.
// Expectations below are derived by hand from that formula, not from the implementation.
public class ChoppinessIndexTests
{
    [Fact]
    public void A_clean_trend_at_period_two_reads_zero()
    {
        // Bars (H,L,C) = (2,1,2), (3,2,3): TR = 1, then max(1, |3-2|, |2-2|) = 1.
        // sum(TR) = 2, range = 3 - 1 = 2, ratio = 1, log10(1) = 0, so CHOP = 0.
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(2m, 1m, 2m));
        Assert.False(chop.IsInitialized);
        chop.Update(Make.Bar(3m, 2m, 3m));
        Assert.True(chop.IsInitialized);
        Check.Close(0m, chop.Value);
    }

    [Fact]
    public void Pure_chop_at_period_two_reads_one_hundred()
    {
        // Two repetitions of (2,0,1): TR = 2, then max(2, |2-1|, |0-1|) = 2.
        // sum(TR) = 4, range = 2 - 0 = 2, ratio = 2, log10(2)/log10(2) = 1, CHOP = 100.
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(2m, 0m, 1m));
        chop.Update(Make.Bar(2m, 0m, 1m));
        Check.Close(100m, chop.Value);
    }

    [Fact]
    public void A_zero_range_window_reads_one_hundred_and_is_documented_as_sideways()
    {
        // Every high equals every low: range = 0 and sum(TR) = 0, ratio undefined.
        // Convention: report 100 (perfectly sideways) instead of refusing the input.
        ChoppinessIndex chop = new(3);
        for (int i = 0; i < 3; i++)
        {
            chop.Update(Make.Bar(5m, 5m, 5m));
        }

        Assert.True(chop.IsInitialized);
        Check.Close(100m, chop.Value);
    }

    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // Period 2, bars (H,L,C):
        // (10,8,9):  TR=2; warm-up, not initialized.
        // (11,9,10): TR=max(2,|11-9|,|9-9|)=2; sum=4, range=11-8=3,
        //            CHOP=100*log10(4/3)/log10(2)=41.5037...
        // (10,8,9):  TR=max(2,|10-10|,|8-10|)=2; window sum=4, range=11-8=3, same 41.5037...
        // (20,18,19): TR=max(2,|20-9|,|18-9|)=11; window sum=2+11=13, range=20-8=12,
        //            CHOP=100*log10(13/12)/log10(2)=11.5477...
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(10m, 8m, 9m));
        Assert.False(chop.IsInitialized);
        chop.Update(Make.Bar(11m, 9m, 10m));
        Check.Close(41.5037499278844m, chop.Value, tolerance: 0.000000001m);
        chop.Update(Make.Bar(10m, 8m, 9m));
        Check.Close(41.5037499278844m, chop.Value, tolerance: 0.000000001m);
        chop.Update(Make.Bar(20m, 18m, 19m));
        Check.Close(11.5477217419936m, chop.Value, tolerance: 0.000000001m);
    }

    [Fact]
    public void Reset_clears_state_and_the_next_run_repeats()
    {
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(2m, 1m, 2m));
        chop.Update(Make.Bar(3m, 2m, 3m));
        Check.Close(0m, chop.Value);

        chop.Reset();
        Assert.False(chop.HasInputs);
        Assert.False(chop.IsInitialized);
        Check.Close(0m, chop.Value);

        // After reset the first bar's TR is again high-low, so the same pair reads 0 again.
        chop.Update(Make.Bar(2m, 1m, 2m));
        chop.Update(Make.Bar(3m, 2m, 3m));
        Check.Close(0m, chop.Value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(-3)]
    public void Period_below_two_is_rejected(int period) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChoppinessIndex(period));
}
