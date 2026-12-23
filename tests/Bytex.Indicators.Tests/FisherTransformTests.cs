using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Hand-computed: period 3, median prices 10, 12, 14, 14, 12.
// Recursion seeds at prev value = prev fisher = 0 on the first full window.
// Bar 3: position (14-10)/(14-10) = 1, value = 0.66*0.5 = 0.33,
//        fisher = atanh(0.33) = 0.34282825441539385..., trigger = 0.
// Bar 4: window 12,14,14, position 1, value = 0.33 + 0.67*0.33 = 0.5511,
//        fisher = atanh(0.5511) + 0.5*prev = 0.79137387212910627...,
//        trigger = bar 3 fisher.
// Bar 5: window 14,14,12, position 0, value = -0.33 + 0.67*0.5511 = 0.039237,
//        fisher = atanh(0.039237) + 0.5*prev = 0.43494409035688945...,
//        trigger = bar 4 fisher.
// atanh values computed independently to 50 digits; tolerance 1e-12 leaves
// room for decimal series rounding and nothing else.
public class FisherTransformTests
{
    private const decimal Tolerance = 0.000000000001m;

    [Fact]
    public void Values_match_hand_computed_table()
    {
        FisherTransform fisher = new(3);
        fisher.Update(Make.Bar(high: 11m, low: 9m, close: 9m));   // median 10
        fisher.Update(Make.Bar(high: 13m, low: 11m, close: 11m)); // median 12
        Assert.False(fisher.IsInitialized);
        Assert.Equal(0m, fisher.Value);
        Assert.Equal(0m, fisher.Trigger);

        fisher.Update(Make.Bar(high: 15m, low: 13m, close: 13m)); // median 14
        Assert.True(fisher.IsInitialized);
        Check.Close(0.34282825441539385m, fisher.Value, Tolerance);
        Assert.Equal(0m, fisher.Trigger);

        fisher.Update(Make.Bar(high: 15m, low: 13m, close: 13m)); // median 14
        Check.Close(0.79137387212910627m, fisher.Value, Tolerance);
        Check.Close(0.34282825441539385m, fisher.Trigger, Tolerance);

        fisher.Update(Make.Bar(high: 13m, low: 11m, close: 11m)); // median 12
        Check.Close(0.43494409035688945m, fisher.Value, Tolerance);
        Check.Close(0.79137387212910627m, fisher.Trigger, Tolerance);
    }

    [Fact]
    public void Flat_window_reads_zero()
    {
        FisherTransform fisher = new(3);
        for (int i = 0; i < 5; i++)
        {
            fisher.Update(Make.Bar(high: 101m, low: 99m, close: 100m));
        }

        Assert.True(fisher.IsInitialized);
        Assert.Equal(0m, fisher.Value);
        Assert.Equal(0m, fisher.Trigger);
    }

    [Fact]
    public void Sustained_maximum_clamps_and_converges_to_ln_1999()
    {
        // Median strictly rising: position is 1 every bar, so the smoothed
        // value runs into the +0.999 clamp and fisher converges to
        // 2 * atanh(0.999) = ln(1999) = 7.60040233450040006..., trigger with it.
        FisherTransform fisher = new(3);
        for (int i = 0; i < 200; i++)
        {
            fisher.UpdateRaw(100m + i);
        }

        Check.Close(7.6004023345004m, fisher.Value, 0.000001m);
        Check.Close(fisher.Value, fisher.Trigger, 0.000001m);
    }

    [Fact]
    public void Sustained_minimum_is_the_mirror_image()
    {
        FisherTransform fisher = new(3);
        for (int i = 0; i < 200; i++)
        {
            fisher.UpdateRaw(300m - i);
        }

        Check.Close(-7.6004023345004m, fisher.Value, 0.000001m);
    }

    [Fact]
    public void Period_below_one_rejected_and_reset_forgets()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new FisherTransform(0));
        FisherTransform fisher = new(3);
        foreach (decimal median in new[] { 10m, 12m, 14m, 14m })
        {
            fisher.UpdateRaw(median);
        }

        Assert.True(fisher.IsInitialized);
        fisher.Reset();
        Assert.False(fisher.HasInputs);
        Assert.False(fisher.IsInitialized);
        Assert.Equal(0m, fisher.Value);
        Assert.Equal(0m, fisher.Trigger);

        // Replay after reset reproduces the seeded first value exactly.
        foreach (decimal median in new[] { 10m, 12m, 14m })
        {
            fisher.UpdateRaw(median);
        }

        Check.Close(0.34282825441539385m, fisher.Value, Tolerance);
        Assert.Equal(0m, fisher.Trigger);
    }
}
