using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Botes & Siepman's Vortex Indicator (2010). Over a rolling window of N bar-to-bar transitions:
//   +VM = |high - prevLow|, -VM = |low - prevHigh|, TR = max(high - low, |high - prevClose|, |low - prevClose|)
//   PlusVi = sum(+VM) / sum(TR), MinusVi = sum(-VM) / sum(TR), Value = PlusVi - MinusVi.
// Because the first bar only seeds the previous high, low and close, IsInitialized becomes true after N + 1 bars.
public class VortexIndicatorTests
{
    [Fact]
    public void Two_transitions_match_hand_derived_vortex_ratios()
    {
        // Bars (H, L, C): (10, 8, 9), (12, 9, 11), (13, 10, 12)
        // Transition 1: +VM = |12 - 8| = 4, -VM = |9 - 10| = 1, TR = max(3, 3, 0) = 3
        // Transition 2: +VM = |13 - 9| = 4, -VM = |10 - 12| = 2, TR = max(3, 2, 1) = 3
        // Sums over period 2: sum(+VM) = 8, sum(-VM) = 3, sum(TR) = 6 -> PlusVi = 8/6, MinusVi = 3/6.
        VortexIndicator vortex = new(2);

        vortex.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        Assert.True(vortex.HasInputs);
        Assert.False(vortex.IsInitialized);
        Assert.Equal((0m, 0m, 0m), (vortex.PlusVi, vortex.MinusVi, vortex.Value));

        vortex.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        Assert.False(vortex.IsInitialized);

        vortex.Update(Make.Bar(high: 13m, low: 10m, close: 12m));
        Assert.True(vortex.IsInitialized);
        Check.Close(8m / 6m, vortex.PlusVi);
        Check.Close(3m / 6m, vortex.MinusVi);
        Check.Close(5m / 6m, vortex.Value);
    }

    [Fact]
    public void A_rolling_window_drops_the_oldest_transition_when_a_new_bar_arrives()
    {
        // Continuing from the two-transition case above with a 4th bar (12, 7, 8):
        // Transition 3: +VM = |12 - 10| = 2, -VM = |7 - 13| = 6, TR = max(5, 0, 5) = 5.
        // Active transitions are 2 and 3: sum(+VM) = 4 + 2 = 6, sum(-VM) = 2 + 6 = 8, sum(TR) = 3 + 5 = 8.
        VortexIndicator vortex = new(2);
        vortex.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        vortex.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        vortex.Update(Make.Bar(high: 13m, low: 10m, close: 12m));
        vortex.Update(Make.Bar(high: 12m, low: 7m, close: 8m));

        Check.Close(6m / 8m, vortex.PlusVi);
        Check.Close(8m / 8m, vortex.MinusVi);
        Check.Close(-2m / 8m, vortex.Value);
    }

    [Fact]
    public void Steady_uptrend_and_downtrend_are_mirror_images()
    {
        // Uptrend step +1 per bar with H - L = 1, C = midpoint:
        // +VM = |(10 + i) - (9 + i - 1)| = 2, -VM = |(9 + i) - (10 + i - 1)| = 0, TR = max(1, 1.5, 0.5) = 1.5
        // -> PlusVi = 2 / 1.5 = 4/3, MinusVi = 0.
        VortexIndicator up = new(4);
        VortexIndicator down = new(4);
        for (int i = 0; i < 10; i++)
        {
            up.Update(Make.Bar(high: 10m + i, low: 9m + i, close: 9.5m + i));
            down.Update(Make.Bar(high: 100m - i, low: 99m - i, close: 99.5m - i));
        }

        Check.Close(4m / 3m, up.PlusVi);
        Assert.Equal(0m, up.MinusVi);
        Check.Close(4m / 3m, up.Value);

        Assert.Equal(0m, down.PlusVi);
        Check.Close(4m / 3m, down.MinusVi);
        Check.Close(-4m / 3m, down.Value);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(7)]
    [InlineData(14)]
    public void Every_initialized_bar_matches_the_from_scratch_textbook_formula(int period)
    {
        (decimal?[] wantPlus, decimal?[] wantMinus) = Reference.Vortex(Series.Bars, period);
        VortexIndicator vortex = new(period);
        int compared = 0;

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            vortex.Update(Make.Bar(Series.Bars[i]));
            if (wantPlus[i] is { } expectedPlus)
            {
                Assert.True(vortex.IsInitialized, $"expected initialized at index {i}");
                Check.Close(expectedPlus, vortex.PlusVi, because: $"PlusVi, index {i}");
                Check.Close(wantMinus[i]!.Value, vortex.MinusVi, because: $"MinusVi, index {i}");
                Check.Close(expectedPlus - wantMinus[i]!.Value, vortex.Value, because: $"Value, index {i}");
                compared++;
            }
            else
            {
                Assert.False(vortex.IsInitialized, $"unexpected initialized at index {i}");
            }
        }

        Assert.Equal(Series.Bars.Length - period, compared);
    }

    [Fact]
    public void Zero_range_bars_report_zero_ratios_without_dividing_by_zero()
    {
        VortexIndicator vortex = new(3);
        for (int i = 0; i < 6; i++)
        {
            vortex.Update(Make.Bar(high: 50m, low: 50m, close: 50m));
        }

        Assert.True(vortex.IsInitialized);
        Assert.Equal((0m, 0m, 0m), (vortex.PlusVi, vortex.MinusVi, vortex.Value));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-14)]
    public void A_period_below_one_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new VortexIndicator(period));
    }

    [Fact]
    public void Reset_forgets_previous_bar_and_window_sums()
    {
        VortexIndicator vortex = new(2);
        for (int i = 0; i < 6; i++)
        {
            vortex.Update(Make.Bar(high: 100m - 2m * i, low: 98m - 2m * i, close: 99m - 2m * i));
        }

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
