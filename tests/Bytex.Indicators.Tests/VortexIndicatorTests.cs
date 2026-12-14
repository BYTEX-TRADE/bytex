using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Botes & Siepman's Vortex Indicator (2010):
//   +VM = |high - previousLow|, -VM = |low - previousHigh|
//   VI+ = sum(+VM, N) / sum(TR, N), VI- = sum(-VM, N) / sum(TR, N) over N bar-to-bar transitions.
//   The first bar provides only the reference high/low/close, so N transitions require N + 1 bars.
public class VortexIndicatorTests
{
    [Fact]
    public void Two_transitions_match_hand_computed_ratios()
    {
        // (10,8,9) -> reference bar
        // (12,9,11) -> TR = max(3, |12-9|, |9-9|) = 3, +VM = |12-8| = 4, -VM = |9-10| = 1
        // (13,10,12) -> TR = max(3, |13-11|, |10-11|) = 3, +VM = |13-9| = 4, -VM = |10-12| = 2
        // Summed over 2 transitions: TR = 6, +VM = 8, -VM = 3 -> VI+ = 8/6, VI- = 3/6.
        VortexIndicator vortex = new(period: 2);

        vortex.Update(10m, 8m, 9m);
        Assert.True(vortex.HasInputs);
        Assert.False(vortex.IsInitialized);
        Assert.Equal(0m, vortex.ViPlus);
        Assert.Equal(0m, vortex.ViMinus);

        vortex.Update(12m, 9m, 11m);
        Assert.False(vortex.IsInitialized);
        Assert.Equal(0m, vortex.ViPlus);
        Assert.Equal(0m, vortex.ViMinus);

        vortex.Update(13m, 10m, 12m);
        Assert.True(vortex.IsInitialized);
        Check.Close(8m / 6m, vortex.ViPlus);
        Check.Close(3m / 6m, vortex.ViMinus);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(14)]
    public void Matches_independent_reference_across_shared_series(int period)
    {
        (decimal?[] wantPlus, decimal?[] wantMinus) = Reference.Vortex(Series.Bars, period);
        VortexIndicator vortex = new(period);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            vortex.Update(Make.Bar(Series.Bars[i]));
            if (wantPlus[i] is { } expectedPlus)
            {
                Assert.True(vortex.IsInitialized, $"expected initialized at index {i}");
                Check.Close(expectedPlus, vortex.ViPlus, because: $"VI+, period={period}, index={i}");
                Check.Close(wantMinus[i]!.Value, vortex.ViMinus, because: $"VI-, period={period}, index={i}");
            }
            else
            {
                Assert.False(vortex.IsInitialized, $"expected uninitialized at index {i}");
            }
        }
    }

    [Fact]
    public void Zero_true_range_window_reports_zero_for_both_lines()
    {
        VortexIndicator vortex = new(period: 2);

        vortex.Update(10m, 10m, 10m);
        vortex.Update(10m, 10m, 10m);
        vortex.Update(10m, 10m, 10m);

        Assert.True(vortex.IsInitialized);
        Assert.Equal(0m, vortex.ViPlus);
        Assert.Equal(0m, vortex.ViMinus);
    }

    [Fact]
    public void Steady_uptrend_and_downtrend_separate_the_two_lines()
    {
        VortexIndicator up = new(period: 3);
        VortexIndicator down = new(period: 3);

        for (int i = 0; i < 10; i++)
        {
            decimal pUp = 100m + i;
            up.Update(pUp + 1m, pUp - 1m, pUp);

            decimal pDown = 200m - i;
            down.Update(pDown + 1m, pDown - 1m, pDown);
        }

        Assert.True(up.IsInitialized);
        Assert.True(up.ViPlus > up.ViMinus);
        Assert.True(down.IsInitialized);
        Assert.True(down.ViMinus > down.ViPlus);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public void Period_below_one_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new VortexIndicator(period));
    }

    [Fact]
    public void Reset_clears_previous_bar_and_rolling_sums()
    {
        VortexIndicator vortex = new(period: 2);
        vortex.Update(10m, 8m, 9m);
        vortex.Update(12m, 9m, 11m);
        vortex.Update(13m, 10m, 12m);
        Assert.True(vortex.IsInitialized);

        vortex.Reset();

        Assert.False(vortex.HasInputs);
        Assert.False(vortex.IsInitialized);
        Assert.Equal(0m, vortex.ViPlus);
        Assert.Equal(0m, vortex.ViMinus);

        vortex.Update(10m, 8m, 9m);
        Assert.False(vortex.IsInitialized);
    }
}
