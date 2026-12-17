using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Chaikin money flow: volume-weighted closing pressure over a rolling window.
// Signed volume per bar is volume * (2 * close - high - low) / (high - low); zero-range bars contribute zero signed
// volume, and a window with no volume reads zero.
public class ChaikinMoneyFlowTests
{
    [Fact]
    public void Values_match_the_hand_computed_example_in_the_issue()
    {
        // Period 2, (high, low, close, volume):
        // bar 1: (2*11 - 12 - 8) / (12 - 8) * 3 = 0.5 * 3 = 1.5
        // bar 2: (2*8  - 12 - 8) / (12 - 8) * 1 = -1 * 1 = -1
        // sum 0.5 over total volume 4 -> CMF = 0.125
        ChaikinMoneyFlow cmf = new(2);

        cmf.Update(Make.Bar(12m, 8m, 11m, 3m));
        Assert.True(cmf.HasInputs);
        Assert.False(cmf.IsInitialized);

        cmf.Update(Make.Bar(12m, 8m, 8m, 1m));
        Assert.True(cmf.IsInitialized);
        Assert.Equal(0.125m, cmf.Value);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(14)]
    public void Values_match_the_naive_reference_on_a_long_series(int period)
    {
        decimal?[] want = Reference.Cmf(Series.Bars, period);
        ChaikinMoneyFlow cmf = new(period);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            cmf.Update(Make.Bar(Series.Bars[i]));
            if (want[i] is null)
            {
                Assert.False(cmf.IsInitialized, $"index {i}");
            }
            else
            {
                Assert.True(cmf.IsInitialized, $"index {i}");
                Check.Close(want[i]!.Value, cmf.Value, because: $"index {i}");
            }
        }
    }

    [Fact]
    public void A_zero_range_bar_contributes_zero_signed_volume_and_still_counts_volume()
    {
        // Bar 1 has no range, so its signed volume is 0 even though it traded 5.
        // Bar 2 signed volume is 1.5. Total volume is 8, so CMF = 1.5 / 8 = 0.1875.
        ChaikinMoneyFlow cmf = new(2);

        cmf.Update(Make.Bar(10m, 10m, 10m, 5m));
        cmf.Update(Make.Bar(12m, 8m, 11m, 3m));

        Assert.True(cmf.IsInitialized);
        Assert.Equal(0.1875m, cmf.Value);
    }

    [Fact]
    public void A_zero_volume_window_reads_zero()
    {
        ChaikinMoneyFlow cmf = new(2);

        cmf.Update(Make.Bar(12m, 8m, 11m, 0m));
        cmf.Update(Make.Bar(12m, 8m, 8m, 0m));

        Assert.True(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);
    }

    [Fact]
    public void Window_eviction_drops_the_oldest_bars_signed_volume_and_volume()
    {
        // Period 2 over three bars: (12,8,11,3) -> 1.5; (12,8,8,1) -> -1; (10,0,10,2) -> (20-10)/10*2 = 2.
        // Window after bar 3 holds -1 and 2: signed sum 1, volume 3 -> 1/3.
        ChaikinMoneyFlow cmf = new(2);
        cmf.Update(Make.Bar(12m, 8m, 11m, 3m));
        cmf.Update(Make.Bar(12m, 8m, 8m, 1m));
        cmf.Update(Make.Bar(10m, 0m, 10m, 2m));

        Assert.Equal(1m / 3m, cmf.Value);
    }

    [Fact]
    public void It_becomes_initialized_on_exactly_the_Nth_bar()
    {
        ChaikinMoneyFlow cmf = new(4);

        for (int i = 1; i <= 3; i++)
        {
            cmf.Update(Make.Bar(Series.Bars[i - 1]));
            Assert.True(cmf.HasInputs);
            Assert.False(cmf.IsInitialized, $"after {i} bars");
        }

        cmf.Update(Make.Bar(Series.Bars[3]));
        Assert.True(cmf.IsInitialized);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_period_below_one_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChaikinMoneyFlow(period));
    }

    [Fact]
    public void It_refuses_a_single_value_a_quote_and_a_trade()
    {
        ChaikinMoneyFlow cmf = new(2);

        Assert.Throws<NotSupportedException>(() => cmf.UpdateRaw(100m));
        Assert.Throws<NotSupportedException>(() => cmf.Update(Make.Quote(99m, 101m)));
        Assert.Throws<NotSupportedException>(() => cmf.Update(Make.Trade(100m)));
    }

    [Fact]
    public void Reset_clears_the_window()
    {
        ChaikinMoneyFlow cmf = new(2);
        cmf.Update(Make.Bar(900m, 800m, 850m, 10m));
        cmf.Update(Make.Bar(900m, 800m, 850m, 10m));

        cmf.Reset();

        Assert.False(cmf.HasInputs);
        Assert.False(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        cmf.Update(Make.Bar(12m, 8m, 11m, 3m));
        Assert.False(cmf.IsInitialized);
        cmf.Update(Make.Bar(12m, 8m, 8m, 1m));
        Assert.Equal(0.125m, cmf.Value);
    }
}
