using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Botes & Siepman Vortex Indicator (2010):
// VM+ = |High_t - Low_{t-1}|, VM- = |Low_t - High_{t-1}|, TR = max(H - L, |H - prevC|, |L - prevC|).
// Over a rolling window of N bar-to-bar transitions (N + 1 bars): VI+ = sum(VM+) / sum(TR), VI- = sum(VM-) / sum(TR).
// When the summed true range over the window is zero, both lines report 0.
public class VortexIndicatorTests
{
    [Fact]
    public void Two_transitions_match_hand_computed_ratios()
    {
        // From the issue specification: (high, low, close) = (10,8,9), (12,9,11), (13,10,12) with period 2.
        // Transition 1: VM+ = |12 - 8| = 4, VM- = |9 - 10| = 1, TR = max(3, |12 - 9|, |9 - 9|) = 3.
        // Transition 2: VM+ = |13 - 9| = 4, VM- = |10 - 12| = 2, TR = max(3, |13 - 11|, |10 - 11|) = 3.
        // Window sums: sum(TR) = 6, sum(VM+) = 8, sum(VM-) = 3 => VI+ = 8/6, VI- = 3/6.
        VortexIndicator vortex = new(2);

        vortex.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        Assert.True(vortex.HasInputs);
        Assert.False(vortex.IsInitialized);
        Assert.Equal((0m, 0m, 0m), (vortex.PlusVi, vortex.MinusVi, vortex.Value));

        vortex.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        Assert.False(vortex.IsInitialized);
        Check.Close(4m / 3m, vortex.PlusVi);
        Check.Close(1m / 3m, vortex.MinusVi);

        vortex.Update(Make.Bar(high: 13m, low: 10m, close: 12m));
        Assert.True(vortex.IsInitialized);
        Check.Close(8m / 6m, vortex.PlusVi);
        Check.Close(3m / 6m, vortex.MinusVi);
        Check.Close(5m / 6m, vortex.Value);
    }

    [Fact]
    public void Gaps_affect_true_range_and_eviction_drops_old_transitions()
    {
        // Period 2 across 4 bars including an upside gap on bar 4:
        // Bar 1: (10, 8, 9)
        // Bar 2: (12, 9, 11)   -> VM+ = 4, VM- = 1, TR = 3
        // Bar 3: (13, 10, 12)  -> VM+ = 4, VM- = 2, TR = 3
        // Bar 4: (20, 18, 19)  -> VM+ = |20 - 10| = 10, VM- = |18 - 13| = 5, TR = max(2, |20 - 12|, |18 - 12|) = 8
        // After bar 4, window holds transitions 2 & 3: sum(VM+) = 14, sum(VM-) = 7, sum(TR) = 11.
        VortexIndicator vortex = new(2);
        vortex.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        vortex.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        vortex.Update(Make.Bar(high: 13m, low: 10m, close: 12m));
        vortex.Update(Make.Bar(high: 20m, low: 18m, close: 19m));

        Assert.True(vortex.IsInitialized);
        Check.Close(14m / 11m, vortex.PlusVi);
        Check.Close(7m / 11m, vortex.MinusVi);
        Check.Close(7m / 11m, vortex.Value);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(7)]
    [InlineData(14)]
    public void Values_match_the_naive_reference_on_the_bar_series(int period)
    {
        (decimal?[] wantPlus, decimal?[] wantMinus) = Reference.Vortex(Series.Bars, period);
        VortexIndicator vortex = new(period);
        int compared = 0;

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            vortex.Update(Make.Bar(Series.Bars[i]));
            Assert.Equal(wantPlus[i].HasValue, vortex.IsInitialized);
            if (wantPlus[i] is { } expectedPlus)
            {
                Check.Close(expectedPlus, vortex.PlusVi, because: $"VI+, index {i}");
                Check.Close(wantMinus[i]!.Value, vortex.MinusVi, because: $"VI-, index {i}");
                Check.Close(expectedPlus - wantMinus[i]!.Value, vortex.Value, because: $"Value, index {i}");
                compared++;
            }
        }

        Assert.Equal(Series.Bars.Length - period, compared);
    }

    [Fact]
    public void Steady_uptrend_and_downtrend_are_mirror_images()
    {
        VortexIndicator up = new(5);
        VortexIndicator down = new(5);

        for (int i = 0; i < 15; i++)
        {
            up.Update(Make.Bar(high: 10m + i, low: 9m + i, close: 9.5m + i));
            down.Update(Make.Bar(high: 100m - i, low: 99m - i, close: 99.5m - i));
        }

        Assert.True(up.IsInitialized);
        Assert.True(down.IsInitialized);
        Check.Close(up.PlusVi, down.MinusVi);
        Check.Close(up.MinusVi, down.PlusVi);
        Assert.True(up.PlusVi > up.MinusVi);
        Assert.True(down.MinusVi > down.PlusVi);
    }

    [Fact]
    public void Bars_with_zero_true_range_report_zero_ratios()
    {
        VortexIndicator vortex = new(3);
        for (int i = 0; i < 6; i++)
        {
            vortex.Update(Make.Bar(high: 25m, low: 25m, close: 25m));
        }

        Assert.True(vortex.IsInitialized);
        Assert.Equal((0m, 0m, 0m), (vortex.PlusVi, vortex.MinusVi, vortex.Value));
    }

    [Fact]
    public void Raw_price_updates_produce_unit_vortex_ratios_when_prices_move()
    {
        // When H = L = C = value, VM+ = VM- = TR = |value - prevValue|, so VI+ = VI- = 1 and Value = 0.
        VortexIndicator vortex = new(2);
        vortex.UpdateRaw(10m);
        vortex.UpdateRaw(12m);
        vortex.UpdateRaw(15m);

        Assert.True(vortex.IsInitialized);
        Assert.Equal(1m, vortex.PlusVi);
        Assert.Equal(1m, vortex.MinusVi);
        Assert.Equal(0m, vortex.Value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-14)]
    public void A_period_below_one_is_rejected(int period)
    {
        Assert.Equal("period", Assert.Throws<ArgumentOutOfRangeException>(() => new VortexIndicator(period)).ParamName);
    }

    [Fact]
    public void Reset_forgets_previous_extremes_and_rolling_windows()
    {
        VortexIndicator vortex = new(2);
        vortex.Update(Make.Bar(high: 1000m, low: 900m, close: 950m));
        vortex.Update(Make.Bar(high: 1100m, low: 950m, close: 1050m));
        vortex.Update(Make.Bar(high: 1200m, low: 1000m, close: 1150m));

        vortex.Reset();

        Assert.False(vortex.HasInputs);
        Assert.False(vortex.IsInitialized);
        Assert.Equal((0m, 0m, 0m), (vortex.PlusVi, vortex.MinusVi, vortex.Value));

        vortex.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        vortex.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        vortex.Update(Make.Bar(high: 13m, low: 10m, close: 12m));

        Assert.True(vortex.IsInitialized);
        Check.Close(8m / 6m, vortex.PlusVi);
        Check.Close(3m / 6m, vortex.MinusVi);
    }
}
