using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Chaikin money flow: each bar's volume signed by the close's position in the range,
// multiplier = (2*close - high - low) / (high - low), summed over the window and divided
// by the window's total volume. Every expectation below is worked from that definition in
// the comment above it, or recomputed by the naive reference at the bottom of this file,
// which shares no code with the indicator.
public class ChaikinMoneyFlowTests
{
    // Period 2. Bar 1: (12, 8, 11) -> multiplier (22 - 12 - 8) / 4 = 0.5, signed volume 0.5 * 3 = 1.5.
    // Bar 2: (12, 8, 8) -> multiplier (16 - 12 - 8) / 4 = -1, signed volume -1 * 1 = -1.
    // CMF = (1.5 - 1) / (3 + 1) = 0.5 / 4 = 0.125.
    [Fact]
    public void It_is_signed_volume_over_total_volume()
    {
        ChaikinMoneyFlow cmf = new(2);

        cmf.Update(Make.Bar(12m, 8m, 11m, volume: 3m));
        Assert.True(cmf.HasInputs);
        Assert.False(cmf.IsInitialized);

        cmf.Update(Make.Bar(12m, 8m, 8m, volume: 1m));

        Assert.True(cmf.IsInitialized);
        Assert.Equal(0.125m, cmf.Value);
    }

    // Continuing the case above, bar 3 is (12, 8, 12) with volume 2: multiplier +1, signed volume +2.
    // Bar 1 leaves the window, so CMF = (-1 + 2) / (1 + 2) = 1/3.
    [Fact]
    public void The_window_rolls_and_the_oldest_bar_leaves()
    {
        ChaikinMoneyFlow cmf = new(2);
        cmf.Update(Make.Bar(12m, 8m, 11m, volume: 3m));
        cmf.Update(Make.Bar(12m, 8m, 8m, volume: 1m));

        cmf.Update(Make.Bar(12m, 8m, 12m, volume: 2m));

        Check.Close(1m / 3m, cmf.Value, 0.0000000001m);
    }

    [Fact]
    public void Closes_on_the_high_read_one_and_closes_on_the_low_read_minus_one()
    {
        ChaikinMoneyFlow buying = new(3);
        ChaikinMoneyFlow selling = new(3);
        for (int i = 0; i < 3; i++)
        {
            buying.Update(Make.Bar(12m, 8m, 12m, volume: 2m));
            selling.Update(Make.Bar(12m, 8m, 8m, volume: 2m));
        }

        Assert.Equal(1m, buying.Value);
        Assert.Equal(-1m, selling.Value);
    }

    // A close in the middle of the range signs nothing, however much volume it carries.
    [Fact]
    public void A_mid_range_close_signs_nothing()
    {
        ChaikinMoneyFlow cmf = new(2);
        cmf.Update(Make.Bar(12m, 8m, 10m, volume: 100m));
        cmf.Update(Make.Bar(12m, 8m, 10m, volume: 1m));

        Assert.Equal(0m, cmf.Value);
    }

    // A zero-range bar contributes zero signed volume, but its volume still counts in the
    // denominator: signed 0 + 5 over total 5 + 5 is 0.5, not 1.
    [Fact]
    public void A_zero_range_bar_dilutes_rather_than_vanishes()
    {
        ChaikinMoneyFlow cmf = new(2);
        cmf.Update(Make.Bar(10m, 10m, 10m, volume: 5m));
        cmf.Update(Make.Bar(12m, 8m, 12m, volume: 5m));

        Assert.Equal(0.5m, cmf.Value);
    }

    // No volume in the window is a reading of zero, and the indicator stays initialized:
    // the window is full, there is simply nothing to weight.
    [Fact]
    public void A_zero_volume_window_reads_zero_and_stays_initialized()
    {
        ChaikinMoneyFlow cmf = new(2);
        cmf.Update(Make.Bar(12m, 8m, 12m, volume: 0m));
        cmf.Update(Make.Bar(12m, 8m, 8m, volume: 0m));

        Assert.True(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        // Volume returning to the window is measured from that bar alone:
        // signed 0 + 4 over total 0 + 4 is 1.
        cmf.Update(Make.Bar(12m, 8m, 12m, volume: 4m));
        Assert.True(cmf.IsInitialized);
        Assert.Equal(1m, cmf.Value);
    }

    // Period 1 is the bar's own multiplier: (22 - 12 - 8) / 4 = 0.5, whatever the volume.
    [Fact]
    public void A_period_of_one_is_the_bars_own_multiplier()
    {
        ChaikinMoneyFlow cmf = new(1);
        cmf.Update(Make.Bar(12m, 8m, 11m, volume: 7m));

        Assert.True(cmf.IsInitialized);
        Assert.Equal(0.5m, cmf.Value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public void A_period_below_one_is_refused(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChaikinMoneyFlow(period));
    }

    [Fact]
    public void It_refuses_what_carries_no_volume()
    {
        ChaikinMoneyFlow cmf = new(2);

        Assert.Throws<NotSupportedException>(() => cmf.Update(Make.Quote(10m, 11m)));
        Assert.Throws<NotSupportedException>(() => cmf.Update(Make.Trade(10m)));
        Assert.Throws<NotSupportedException>(() => cmf.UpdateRaw(10m));
        Assert.False(cmf.HasInputs);
    }

    [Fact]
    public void After_Reset_a_replay_reproduces_the_first_run()
    {
        (decimal High, decimal Low, decimal Close, decimal Volume)[] bars =
            [(12m, 8m, 11m, 3m), (12m, 8m, 8m, 1m), (13m, 9m, 12m, 2m), (13m, 9m, 9m, 4m)];
        ChaikinMoneyFlow cmf = new(3);

        List<decimal> first = [];
        foreach ((decimal high, decimal low, decimal close, decimal volume) in bars)
        {
            cmf.Update(Make.Bar(high, low, close, volume));
            first.Add(cmf.Value);
        }

        cmf.Reset();
        Assert.False(cmf.HasInputs);
        Assert.False(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        for (int i = 0; i < bars.Length; i++)
        {
            cmf.Update(Make.Bar(bars[i].High, bars[i].Low, bars[i].Close, bars[i].Volume));
            Assert.Equal(first[i], cmf.Value);
        }
    }

    // Bar-for-bar against a naive recomputation over the raw inputs, including a zero-range
    // bar and a zero-volume bar inside the window. The reference is written from the formula
    // at the top of this file and re-sums the whole window for every bar.
    [Fact]
    public void It_matches_a_naive_recomputation_bar_for_bar()
    {
        (decimal High, decimal Low, decimal Close, decimal Volume)[] bars =
        [
            (12m, 8m, 11m, 3m), (12m, 8m, 8m, 1m), (10m, 10m, 10m, 5m), (14m, 10m, 13m, 0m),
            (14m, 10m, 10m, 2m), (15m, 11m, 14m, 6m), (15m, 11m, 11m, 6m), (16m, 12m, 15m, 1m),
        ];
        const int period = 4;
        ChaikinMoneyFlow cmf = new(period);

        for (int i = 0; i < bars.Length; i++)
        {
            cmf.Update(Make.Bar(bars[i].High, bars[i].Low, bars[i].Close, bars[i].Volume));
            Assert.Equal(i + 1 >= period, cmf.IsInitialized);
            if (cmf.IsInitialized)
            {
                Check.Close(Reference(bars, i, period), cmf.Value, 0.0000000001m);
            }
        }
    }

    private static decimal Reference(
        (decimal High, decimal Low, decimal Close, decimal Volume)[] bars, int last, int period)
    {
        decimal signed = 0m;
        decimal total = 0m;
        for (int i = last - period + 1; i <= last; i++)
        {
            decimal range = bars[i].High - bars[i].Low;
            if (range != 0m)
            {
                signed += (2m * bars[i].Close - bars[i].High - bars[i].Low) / range * bars[i].Volume;
            }

            total += bars[i].Volume;
        }

        return total == 0m ? 0m : signed / total;
    }
}
