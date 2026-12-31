using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Vortex Indicator (Botes & Siepman, 2010):
// +VM = |H_t - L_{t-1}|, -VM = |L_t - H_{t-1}|, TR = max(H_t - L_t, |H_t - C_{t-1}|, |L_t - C_{t-1}|).
// +VI = sum_N(+VM) / sum_N(TR), -VI = sum_N(-VM) / sum_N(TR).
// Since each move needs the prior bar, a window of N transitions completes on bar N + 1.
public class VortexIndicatorTests
{
    [Fact]
    public void Matches_hand_computed_ratios_across_warmup_and_rolling_eviction()
    {
        VortexIndicator vortex = new(2);

        // Bar 1: (10, 8, 9) -> reference bar only
        vortex.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        Assert.True(vortex.HasInputs);
        Assert.False(vortex.IsInitialized);
        Assert.Equal(0m, vortex.PlusVi);
        Assert.Equal(0m, vortex.MinusVi);

        // Bar 2: (12, 9, 11) -> +VM = |12-8|=4, -VM = |9-10|=1, TR = max(3, 3, 0)=3 (1 of 2 transitions)
        vortex.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        Assert.False(vortex.IsInitialized);

        // Bar 3: (13, 10, 12) -> +VM = |13-9|=4, -VM = |10-12|=2, TR = max(3, 2, 1)=3 -> sums: +VM=8, -VM=3, TR=6
        vortex.Update(Make.Bar(high: 13m, low: 10m, close: 12m));
        Assert.True(vortex.IsInitialized);
        Check.Close(8m / 6m, vortex.PlusVi);
        Check.Close(3m / 6m, vortex.MinusVi);

        // Bar 4: (11, 8, 9) -> evicts bar 2 (+VM=4,-VM=1,TR=3), adds +VM=|11-10|=1, -VM=|8-13|=5, TR=max(3,1,4)=4
        // Rolling window sums (bars 3 & 4): +VM = 4+1 = 5, -VM = 2+5 = 7, TR = 3+4 = 7
        vortex.Update(Make.Bar(high: 11m, low: 8m, close: 9m));
        Assert.True(vortex.IsInitialized);
        Check.Close(5m / 7m, vortex.PlusVi);
        Check.Close(1m, vortex.MinusVi);
    }

    [Fact]
    public void Flat_zero_true_range_window_reports_zero_without_dividing_by_zero()
    {
        VortexIndicator vortex = new(2);
        for (int i = 0; i < 4; i++)
        {
            vortex.Update(Make.Bar(high: 100m, low: 100m, close: 100m));
        }

        Assert.True(vortex.IsInitialized);
        Assert.Equal(0m, vortex.PlusVi);
        Assert.Equal(0m, vortex.MinusVi);
    }

    [Fact]
    public void Reset_clears_state_and_reproduces_identical_sequence()
    {
        VortexIndicator vortex = new(3);
        (decimal, decimal)[] first = new (decimal, decimal)[8];
        for (int i = 0; i < first.Length; i++)
        {
            vortex.Update(Make.Bar(Series.Bars[i]));
            first[i] = (vortex.PlusVi, vortex.MinusVi);
        }

        vortex.Reset();
        Assert.False(vortex.HasInputs);
        Assert.False(vortex.IsInitialized);
        Assert.Equal(0m, vortex.PlusVi);
        Assert.Equal(0m, vortex.MinusVi);

        for (int i = 0; i < first.Length; i++)
        {
            vortex.Update(Make.Bar(Series.Bars[i]));
            Assert.Equal(first[i], (vortex.PlusVi, vortex.MinusVi));
        }
    }

    [Fact]
    public void Single_value_and_tick_inputs_are_refused()
    {
        VortexIndicator vortex = new(3);

        Assert.Throws<NotSupportedException>(() => vortex.UpdateRaw(100m));
        Assert.Throws<NotSupportedException>(() => vortex.Update(Make.Quote(99m, 101m)));
        Assert.Throws<NotSupportedException>(() => vortex.Update(Make.Trade(100m)));
    }
}
