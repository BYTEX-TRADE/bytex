using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Chaikin money flow: sum over the window of volume * (2*close - high - low) / (high - low),
// divided by sum of volume. A zero-range bar contributes zero signed volume but its volume
// still counts in the denominator; a full zero-volume window reads 0. Every expected value
// below is derived by hand from that definition, or by the naive reference at the bottom,
// which recomputes from the raw bars without sharing code with the indicator.
public class ChaikinMoneyFlowTests
{
    [Fact]
    public void Starter_vector_period_two_gives_one_eighth()
    {
        // (12,8,11,3): multiplier (22-12-8)/4 = 0.5, signed volume 1.5
        // (12,8,8,1):  multiplier (16-12-8)/4 = -1,  signed volume -1
        // CMF = (1.5 - 1) / (3 + 1) = 0.125
        ChaikinMoneyFlow cmf = new(2);
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 11m, volume: 3m));
        Assert.False(cmf.IsInitialized);

        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 8m, volume: 1m));
        Assert.True(cmf.IsInitialized);
        Check.Close(0.125m, cmf.Value);
    }

    [Fact]
    public void Values_match_a_hand_computed_table_as_the_window_slides()
    {
        // period 3; signed = volume * (2C-H-L)/(H-L)
        // bar  H   L   C   V   signed
        // 1    10  8   10  2   2 * (20-18)/2  =  2
        // 2    11  9   9   1   1 * (18-20)/2  = -1
        // 3    12  10  11  4   4 * (22-22)/2  =  0   window: (2-1+0)/(2+1+4) = 1/7
        // 4    13  11  13  3   3 * (26-24)/2  =  3   window: (-1+0+3)/(1+4+3) = 2/8 = 0.25
        // 5    12  10  10  2   2 * (20-22)/2  = -2   window: (0+3-2)/(4+3+2) = 1/9
        ChaikinMoneyFlow cmf = new(3);
        cmf.Update(Make.Bar(high: 10m, low: 8m, close: 10m, volume: 2m));
        cmf.Update(Make.Bar(high: 11m, low: 9m, close: 9m, volume: 1m));
        Assert.False(cmf.IsInitialized);
        Check.Close(0m, cmf.Value);

        cmf.Update(Make.Bar(high: 12m, low: 10m, close: 11m, volume: 4m));
        Assert.True(cmf.IsInitialized);
        Check.Close(1m / 7m, cmf.Value);

        cmf.Update(Make.Bar(high: 13m, low: 11m, close: 13m, volume: 3m));
        Check.Close(0.25m, cmf.Value);

        cmf.Update(Make.Bar(high: 12m, low: 10m, close: 10m, volume: 2m));
        Check.Close(1m / 9m, cmf.Value);
    }

    [Fact]
    public void Closes_on_the_high_give_one_and_closes_on_the_low_give_minus_one()
    {
        ChaikinMoneyFlow up = new(2);
        up.Update(Make.Bar(high: 10m, low: 5m, close: 10m, volume: 7m));
        up.Update(Make.Bar(high: 20m, low: 10m, close: 20m, volume: 3m));
        Check.Close(1m, up.Value);

        ChaikinMoneyFlow down = new(2);
        down.Update(Make.Bar(high: 10m, low: 5m, close: 5m, volume: 7m));
        down.Update(Make.Bar(high: 20m, low: 10m, close: 10m, volume: 3m));
        Check.Close(-1m, down.Value);
    }

    [Fact]
    public void A_zero_range_bar_adds_volume_but_no_signed_volume()
    {
        // (12,8,12,2): signed 2. Flat bar (10,10,10,6): signed 0, volume 6.
        // CMF = 2 / (2 + 6) = 0.25. If the flat bar's volume were dropped too,
        // the value would read 1, which would overstate the buying pressure.
        ChaikinMoneyFlow cmf = new(2);
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 12m, volume: 2m));
        cmf.Update(Make.Bar(high: 10m, low: 10m, close: 10m, volume: 6m));
        Assert.True(cmf.IsInitialized);
        Check.Close(0.25m, cmf.Value);
    }

    [Fact]
    public void A_full_zero_volume_window_reads_zero_and_is_initialized()
    {
        ChaikinMoneyFlow cmf = new(3);
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 12m, volume: 0m));
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 8m, volume: 0m));
        Assert.False(cmf.IsInitialized);

        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 10m, volume: 0m));
        Assert.True(cmf.IsInitialized);
        Check.Close(0m, cmf.Value);
    }

    [Fact]
    public void Period_one_is_the_single_bar_multiplier()
    {
        // (2*11 - 12 - 8) / 4 = 0.5, volume cancels.
        ChaikinMoneyFlow cmf = new(1);
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 11m, volume: 5m));
        Assert.True(cmf.IsInitialized);
        Check.Close(0.5m, cmf.Value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_period_below_one_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChaikinMoneyFlow(period));
    }

    [Fact]
    public void Raw_quote_and_trade_updates_are_refused()
    {
        ChaikinMoneyFlow cmf = new(2);
        Assert.Throws<NotSupportedException>(() => cmf.UpdateRaw(10m));
        Assert.Throws<NotSupportedException>(() => cmf.Update(Make.Quote(bid: 9m, ask: 11m)));
        Assert.Throws<NotSupportedException>(() => cmf.Update(Make.Trade(price: 10m)));
        Assert.False(cmf.HasInputs);
    }

    [Fact]
    public void Reset_forgets_the_window()
    {
        ChaikinMoneyFlow cmf = new(2);
        cmf.Update(Make.Bar(high: 100m, low: 0m, close: 100m, volume: 100m));
        cmf.Update(Make.Bar(high: 100m, low: 0m, close: 100m, volume: 100m));
        Check.Close(1m, cmf.Value);

        cmf.Reset();
        Assert.False(cmf.HasInputs);
        Assert.False(cmf.IsInitialized);
        Check.Close(0m, cmf.Value);

        // The starter vector again: would not read 0.125 if the old window survived.
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 11m, volume: 3m));
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 8m, volume: 1m));
        Check.Close(0.125m, cmf.Value);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(20)]
    public void Every_initialized_value_matches_the_naive_reference(int period)
    {
        (decimal High, decimal Low, decimal Close, decimal Volume)[] bars = SampleBars();
        ChaikinMoneyFlow cmf = new(period);

        for (int i = 0; i < bars.Length; i++)
        {
            cmf.Update(Make.Bar(bars[i].High, bars[i].Low, bars[i].Close, bars[i].Volume));
            if (i + 1 < period)
            {
                Assert.False(cmf.IsInitialized, $"initialized at bar {i + 1} of period {period}");
                continue;
            }

            Assert.True(cmf.IsInitialized);
            Check.Close(Naive(bars, i, period), cmf.Value, because: $"period {period}, bar {i + 1}");
            Assert.InRange(cmf.Value, -1m, 1m);
        }
    }

    [Fact]
    public void Scaling_every_price_and_volume_leaves_the_value_unchanged()
    {
        // CMF is a ratio of volumes weighted by a price ratio, so a change of
        // price scale (e.g. quoting in cents) or volume unit must not move it.
        ChaikinMoneyFlow plain = new(2);
        plain.Update(Make.Bar(high: 12m, low: 8m, close: 11m, volume: 3m));
        plain.Update(Make.Bar(high: 12m, low: 8m, close: 8m, volume: 1m));

        ChaikinMoneyFlow scaled = new(2);
        scaled.Update(Make.Bar(high: 1200m, low: 800m, close: 1100m, volume: 3000m));
        scaled.Update(Make.Bar(high: 1200m, low: 800m, close: 800m, volume: 1000m));

        Check.Close(plain.Value, scaled.Value);
        Check.Close(0.125m, scaled.Value);
    }

    // Deterministic sample with flat bars and zero-volume bars mixed in, so the
    // reference comparison covers the special cases, not only the smooth path.
    private static (decimal High, decimal Low, decimal Close, decimal Volume)[] SampleBars()
    {
        var bars = new (decimal, decimal, decimal, decimal)[60];
        decimal price = 100m;
        for (int i = 0; i < bars.Length; i++)
        {
            decimal drift = ((i * 37) % 11) - 5;          // -5..5, no RNG state
            decimal range = 1m + (i % 4);                  // 1..4
            decimal close = price + drift;
            decimal high = Math.Max(price, close) + range / 2m;
            decimal low = Math.Min(price, close) - range / 2m;
            decimal volume = i % 13 == 0 ? 0m : 1m + (i % 7);
            if (i % 17 == 0)
            {
                high = low = close;                        // zero-range bar
            }

            bars[i] = (high, low, close, volume);
            price = close;
        }

        return bars;
    }

    private static decimal Naive(
        (decimal High, decimal Low, decimal Close, decimal Volume)[] bars, int last, int period)
    {
        decimal signed = 0m;
        decimal volume = 0m;
        for (int i = last - period + 1; i <= last; i++)
        {
            (decimal high, decimal low, decimal close, decimal vol) = bars[i];
            volume += vol;
            if (high != low)
            {
                signed += vol * (2m * close - high - low) / (high - low);
            }
        }

        return volume == 0m ? 0m : signed / volume;
    }
}
