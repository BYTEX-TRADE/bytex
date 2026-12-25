using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Chaikin money flow: sum of money-flow volume over the window divided by the window's volume, where one bar's
// money-flow volume is its volume times (2 * close - high - low) / (high - low). Every expectation below is worked
// out from that definition by hand or by a from-scratch sum over the window, never by re-running the indicator.
public class ChaikinMoneyFlowTests
{
    [Fact]
    public void The_worked_example_from_the_issue()
    {
        // (high, low, close, volume) = (12, 8, 11, 3): multiplier (22 - 12 - 8) / 4 = 0.5, signed volume 1.5.
        //                              (12, 8, 8, 1):  multiplier (16 - 12 - 8) / 4 = -1,  signed volume -1.
        // CMF = (1.5 - 1) / (3 + 1) = 0.125.
        ChaikinMoneyFlow cmf = new(2);

        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 11m, volume: 3m));
        Assert.True(cmf.HasInputs);
        Assert.False(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 8m, volume: 1m));
        Assert.True(cmf.IsInitialized);
        Assert.Equal(0.125m, cmf.Value);
    }

    [Theory]
    [InlineData(12, 1)]   // close on the high: the whole volume is accumulation
    [InlineData(8, -1)]   // close on the low: the whole volume is distribution
    [InlineData(10, 0)]   // close mid-range: neither
    public void A_single_bar_reads_its_closing_position(int close, int want)
    {
        ChaikinMoneyFlow cmf = new(1);

        cmf.Update(high: 12m, low: 8m, close: close, volume: 7m);

        Assert.True(cmf.IsInitialized);
        Assert.Equal(want, cmf.Value);
    }

    [Fact]
    public void An_evicted_bar_leaves_the_window_entirely()
    {
        ChaikinMoneyFlow cmf = new(2);
        cmf.Update(high: 12m, low: 8m, close: 11m, volume: 3m); // signed 1.5 of 3
        cmf.Update(high: 12m, low: 8m, close: 8m, volume: 1m);  // signed -1 of 1
        Assert.Equal(0.125m, cmf.Value);

        // The first bar leaves; the window is now (-1 + 2) / (1 + 2) = 1/3.
        cmf.Update(high: 10m, low: 0m, close: 10m, volume: 2m);
        Check.Close(1m / 3m, cmf.Value);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(6)]
    [InlineData(20)]
    public void Values_match_a_from_scratch_window_sum_on_a_long_series(int period)
    {
        ChaikinMoneyFlow cmf = new(period);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            cmf.Update(Make.Bar(Series.Bars[i]));
            Assert.Equal(i + 1 >= period, cmf.IsInitialized);
            if (i + 1 < period)
            {
                continue;
            }

            // The definition, summed over exactly the bars in the window and nothing else.
            decimal signed = 0m;
            decimal total = 0m;
            for (int j = i + 1 - period; j <= i; j++)
            {
                Ohlcv bar = Series.Bars[j];
                decimal multiplier = (2m * bar.Close - bar.High - bar.Low) / (bar.High - bar.Low);
                signed += multiplier * bar.Volume;
                total += bar.Volume;
            }

            Check.Close(signed / total, cmf.Value, because: $"index {i}");
            Assert.InRange(cmf.Value, -1m, 1m);
        }
    }

    [Fact]
    public void A_zero_range_bar_adds_volume_but_no_signed_flow()
    {
        ChaikinMoneyFlow cmf = new(2);

        cmf.Update(high: 10m, low: 10m, close: 10m, volume: 100m); // no range: signed 0, but 100 traded
        cmf.Update(high: 12m, low: 8m, close: 12m, volume: 1m);    // signed 1 of 1

        // 1 / 101, not 1: the flat bar's volume dilutes the reading even though it says nothing itself.
        Check.Close(1m / 101m, cmf.Value);
    }

    [Fact]
    public void A_window_with_no_volume_reads_zero_and_stays_initialized()
    {
        ChaikinMoneyFlow cmf = new(2);

        cmf.Update(high: 12m, low: 8m, close: 12m, volume: 0m);
        cmf.Update(high: 12m, low: 8m, close: 8m, volume: 0m);

        // The period has been seen; nothing traded, so there is no pressure to report either way.
        Assert.True(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        // Volume returning is measured against the window as it stands, zero-volume bar included.
        cmf.Update(high: 12m, low: 8m, close: 12m, volume: 5m);
        Assert.True(cmf.IsInitialized);
        Assert.Equal(1m, cmf.Value);
    }

    [Fact]
    public void Enormous_volumes_still_measure_instead_of_overflowing()
    {
        // Summing signed volumes directly would overflow decimal here; the ratio itself is a third.
        ChaikinMoneyFlow cmf = new(2);

        cmf.Update(high: 12m, low: 8m, close: 12m, volume: decimal.MaxValue);
        cmf.Update(high: 12m, low: 8m, close: 8m, volume: decimal.MaxValue / 2m);

        Check.Close(1m / 3m, cmf.Value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_period_below_one_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChaikinMoneyFlow(period));
    }

    [Fact]
    public void A_bar_it_cannot_measure_is_refused_without_touching_the_state()
    {
        ChaikinMoneyFlow cmf = new(2);

        Assert.Throws<ArgumentOutOfRangeException>(() => cmf.Update(high: 12m, low: 8m, close: 10m, volume: -1m));
        Assert.Throws<ArgumentException>(() => cmf.Update(high: 8m, low: 12m, close: 10m, volume: 1m));
        Assert.False(cmf.HasInputs);
        Assert.False(cmf.IsInitialized);
    }

    [Fact]
    public void It_refuses_inputs_that_carry_no_range_or_volume()
    {
        ChaikinMoneyFlow cmf = new(2);

        Assert.Throws<NotSupportedException>(() => cmf.UpdateRaw(10m));
        Assert.Throws<NotSupportedException>(() => cmf.Update(Make.Quote(bid: 99m, ask: 101m)));
        Assert.Throws<NotSupportedException>(() => cmf.Update(Make.Trade(100m)));
        Assert.False(cmf.HasInputs);
    }

    [Fact]
    public void Reset_returns_it_to_new_and_a_replay_reproduces_the_first_run()
    {
        ChaikinMoneyFlow cmf = new(3);
        List<decimal> first = [];
        foreach (Ohlcv bar in Series.Bars)
        {
            cmf.Update(Make.Bar(bar));
            first.Add(cmf.Value);
        }

        cmf.Reset();

        Assert.False(cmf.HasInputs);
        Assert.False(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            cmf.Update(Make.Bar(Series.Bars[i]));
            Assert.Equal(first[i], cmf.Value);
        }
    }
}
