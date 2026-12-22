using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Stochastic RSI: stochastic position of the current Wilder RSI inside its last
// `rangeLookback` initialized readings, unsmoothed, 0-100. A flat RSI range reads 50.
public class StochasticRsiTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // RSI period 2, range lookback 3, closes 10, 12, 10, 14, 12, 13.
        // Changes: +2, -2, +4, -2, +1. Wilder averages (gain, loss), seeded as
        // the mean of the first two changes, then avg = (avg + current) / 2:
        //   close 10: (1, 1)       -> RSI 50
        //   close 14: (2.5, 0.5)   -> RSI 250/3 = 83.333...
        //   close 12: (1.25, 1.25) -> RSI 50
        //   close 13: (1.125, 0.625) -> RSI 450/7 = 64.2857...
        // At the fifth close the range is {50, 250/3, 50} and the current RSI
        // is the low, so the value is 0. At the sixth the range is
        // {250/3, 50, 450/7}, so (450/7 - 50) / (250/3 - 50) = 3/7 -> 300/7.
        StochasticRsi stochRsi = new(2, 3);
        decimal[] closes = [10m, 12m, 10m, 14m, 12m, 13m];

        for (int i = 0; i < 4; i++)
        {
            stochRsi.UpdateRaw(closes[i]);
            Assert.False(stochRsi.IsInitialized);
        }

        stochRsi.UpdateRaw(closes[4]);
        Assert.True(stochRsi.IsInitialized);
        Check.Close(50m, stochRsi.RsiValue);
        Check.Close(0m, stochRsi.Value);

        stochRsi.UpdateRaw(closes[5]);
        Check.Close(450m / 7m, stochRsi.RsiValue);
        Check.Close(300m / 7m, stochRsi.Value);
    }

    [Fact]
    public void A_flat_rsi_range_reads_the_midpoint()
    {
        // Constant closes never move the RSI: with no losses it reads 100 from
        // its first reading, the range span is zero, and the value is the
        // flat-range midpoint rather than either extreme.
        StochasticRsi stochRsi = new(2, 3);

        foreach (decimal close in new[] { 10m, 10m, 10m, 10m, 10m, 10m })
        {
            stochRsi.UpdateRaw(close);
        }

        Assert.True(stochRsi.IsInitialized);
        Check.Close(100m, stochRsi.RsiValue);
        Check.Close(50m, stochRsi.Value);
    }

    [Fact]
    public void A_drop_from_a_flat_top_reads_the_bottom_of_the_range()
    {
        // Steady +1 closes: RSI is 100 from its first reading. A single -1
        // close then halves the Wilder gain average against a fresh loss
        // average of the same size, so RSI falls to 50, the bottom of the
        // {100, 100, 50} range, and the value reads 0.
        StochasticRsi stochRsi = new(2, 3);

        foreach (decimal close in new[] { 10m, 11m, 12m, 13m, 14m })
        {
            stochRsi.UpdateRaw(close);
        }

        Assert.True(stochRsi.IsInitialized);
        Check.Close(100m, stochRsi.RsiValue);

        stochRsi.UpdateRaw(13m);
        Check.Close(50m, stochRsi.RsiValue);
        Check.Close(0m, stochRsi.Value);
    }

    [Theory]
    [InlineData(2, 3)]
    [InlineData(5, 5)]
    [InlineData(14, 14)]
    public void Values_match_the_naive_reference_on_a_long_series(int rsiPeriod, int rangeLookback)
    {
        // Independent expectation: Wilder RSI from the reference implementation,
        // then the stochastic position over its trailing initialized readings.
        decimal[] closes = Series.Closes;
        decimal?[] rsi = Reference.RsiWilder(closes, rsiPeriod);
        StochasticRsi stochRsi = new(rsiPeriod, rangeLookback);
        List<decimal> readings = [];

        for (int i = 0; i < closes.Length; i++)
        {
            stochRsi.UpdateRaw(closes[i]);
            if (rsi[i] is { } reading)
            {
                readings.Add(reading);
            }

            bool wantInitialized = readings.Count >= rangeLookback;
            Assert.Equal(wantInitialized, stochRsi.IsInitialized);
            if (wantInitialized)
            {
                decimal[] window = readings.TakeLast(rangeLookback).ToArray();
                decimal span = window.Max() - window.Min();
                decimal want = span == 0m ? 50m : (readings[^1] - window.Min()) / span * 100m;
                Check.Close(want, stochRsi.Value, because: $"index {i}");
                Check.Close(readings[^1], stochRsi.RsiValue, because: $"index {i}");
            }
        }
    }

    [Fact]
    public void Reset_returns_it_to_a_fresh_state()
    {
        StochasticRsi stochRsi = new(2, 3);
        foreach (decimal close in new[] { 10m, 12m, 10m, 14m, 12m })
        {
            stochRsi.UpdateRaw(close);
        }

        Assert.True(stochRsi.IsInitialized);
        stochRsi.Reset();
        Assert.False(stochRsi.HasInputs);
        Assert.False(stochRsi.IsInitialized);
        Assert.Equal(0m, stochRsi.Value);
        Assert.Equal(0m, stochRsi.RsiValue);

        foreach (decimal close in new[] { 10m, 12m, 10m, 14m, 12m, 13m })
        {
            stochRsi.UpdateRaw(close);
        }

        Check.Close(300m / 7m, stochRsi.Value);
    }

    [Theory]
    [InlineData(0, 3)]
    [InlineData(2, 0)]
    [InlineData(-1, 3)]
    [InlineData(2, -1)]
    public void Periods_below_one_are_refused(int rsiPeriod, int rangeLookback)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new StochasticRsi(rsiPeriod, rangeLookback));
    }
}
