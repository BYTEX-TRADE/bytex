using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Chaikin money flow: each bar's volume signed by where the close sat in the range,
// ((close - low) - (high - close)) / (high - low), summed over the period and divided
// by the period's total volume. Every expectation below is worked out from that
// definition in the comment above it, not from a run of the code.
public class ChaikinMoneyFlowTests
{
    // (high, low, close, volume) = (12, 8, 11, 3): multiplier ((11-8) - (12-11)) / 4 = 0.5,
    // signed volume 1.5. Then (12, 8, 8, 1): multiplier ((8-8) - (12-8)) / 4 = -1,
    // signed volume -1. CMF = (1.5 - 1) / (3 + 1) = 0.125.
    [Fact]
    public void It_weighs_closing_pressure_by_volume()
    {
        ChaikinMoneyFlow cmf = new(2);

        cmf.Update(Make.Bar(12m, 8m, 11m, volume: 3m));
        Assert.True(cmf.HasInputs);
        Assert.False(cmf.IsInitialized);

        cmf.Update(Make.Bar(12m, 8m, 8m, volume: 1m));

        Assert.True(cmf.IsInitialized);
        Assert.Equal(0.125m, cmf.Value);

        // The window slides: (12, 8, 12, 2) closes on its high, multiplier 1, signed
        // volume 2. Window is now -1 and 2 over volume 1 + 2, so CMF = 1/3.
        cmf.Update(Make.Bar(12m, 8m, 12m, volume: 2m));
        Check.Close(1m / 3m, cmf.Value, 0.0000000001m);
    }

    [Fact]
    public void A_close_on_the_high_reads_one_and_on_the_low_minus_one()
    {
        ChaikinMoneyFlow cmf = new(1);

        cmf.Update(Make.Bar(12m, 8m, 12m, volume: 5m));
        Assert.Equal(1m, cmf.Value);

        cmf.Update(Make.Bar(12m, 8m, 8m, volume: 5m));
        Assert.Equal(-1m, cmf.Value);

        // The midpoint is neither buying nor selling pressure.
        cmf.Update(Make.Bar(12m, 8m, 10m, volume: 5m));
        Assert.Equal(0m, cmf.Value);
    }

    [Fact]
    public void A_zero_range_bar_contributes_no_signed_volume_but_still_counts_its_volume()
    {
        // First bar: multiplier 1 on volume 1. Second bar has no range, so no signed
        // volume, but its 3 units of volume are in the total: CMF = 1 / (1 + 3).
        ChaikinMoneyFlow cmf = new(2);

        cmf.Update(Make.Bar(12m, 8m, 12m, volume: 1m));
        cmf.Update(Make.Bar(10m, 10m, 10m, volume: 3m));

        Assert.Equal(0.25m, cmf.Value);
    }

    [Fact]
    public void A_window_with_no_volume_reads_zero_once_it_is_full()
    {
        ChaikinMoneyFlow cmf = new(2);

        cmf.Update(Make.Bar(12m, 8m, 12m, volume: 0m));
        Assert.False(cmf.IsInitialized);

        cmf.Update(Make.Bar(12m, 8m, 12m, volume: 0m));

        Assert.True(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);
    }

    [Fact]
    public void It_refuses_what_carries_no_range_or_volume()
    {
        ChaikinMoneyFlow cmf = new(2);

        Assert.Throws<NotSupportedException>(() => cmf.Update(Make.Quote(10m, 11m)));
        Assert.Throws<NotSupportedException>(() => cmf.Update(Make.Trade(10m)));
        Assert.Throws<NotSupportedException>(() => cmf.UpdateRaw(10m));
    }

    [Fact]
    public void Reset_returns_it_to_uninitialised()
    {
        ChaikinMoneyFlow cmf = new(2);
        cmf.Update(Make.Bar(12m, 8m, 11m, volume: 3m));
        cmf.Update(Make.Bar(12m, 8m, 8m, volume: 1m));
        Assert.True(cmf.IsInitialized);

        cmf.Reset();

        Assert.False(cmf.HasInputs);
        Assert.False(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        // And it warms up again from nothing rather than from the old window.
        cmf.Update(Make.Bar(12m, 8m, 12m, volume: 1m));
        Assert.False(cmf.IsInitialized);
    }

    [Fact]
    public void A_period_below_one_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChaikinMoneyFlow(0));
    }
}
