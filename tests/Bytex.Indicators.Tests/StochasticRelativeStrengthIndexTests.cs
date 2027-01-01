using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Stochastic RSI: (RSI - lowest RSI) / (highest RSI - lowest RSI) * 100 over
// the rolling range of initialized Wilder RSI readings only, unsmoothed.
// A flat RSI range reads 50 by convention.
public class StochasticRelativeStrengthIndexTests
{
    [Fact]
    public void Starter_example_matches_the_hand_computed_wilder_table()
    {
        // RSI period 2, range lookback 3, closes 10 12 10 14 12 13.
        // Changes: +2 -2 +4 -2 +1.
        // Wilder averages, seeded as the simple mean of the first 2 changes:
        //   after +2:        avgGain 1,     avgLoss 0     -> RSI 100 (not initialized, 1 change)
        //   after -2:        avgGain 1,     avgLoss 1     -> RSI 50  (initialized)
        //   after +4:        avgGain 2.5,   avgLoss 0.5   -> RSI 100 - 100/6 = 250/3
        //   after -2:        avgGain 1.25,  avgLoss 1.25  -> RSI 50
        //   after +1:        avgGain 1.125, avgLoss 0.625 -> RSI 100 - 100/2.8 = 450/7
        // Only initialized readings enter the range, so the uninitialized 100
        // never widens it. At the fifth close the range is [50, 250/3, 50]
        // and the current reading is the low: 0.
        // At the sixth close the range is [250/3, 50, 450/7]:
        //   (450/7 - 50) / (250/3 - 50) * 100 = (100/7) / (100/3) * 100 = 300/7.
        StochasticRelativeStrengthIndex stochRsi = new(rsiPeriod: 2, rangePeriod: 3);

        foreach (decimal close in new[] { 10m, 12m, 10m, 14m })
        {
            stochRsi.UpdateRaw(close);
            Assert.False(stochRsi.IsInitialized);
        }

        stochRsi.UpdateRaw(12m);
        Assert.True(stochRsi.IsInitialized);
        Check.Close(0m, stochRsi.Value);

        stochRsi.UpdateRaw(13m);
        Check.Close(300m / 7m, stochRsi.Value);
    }

    [Fact]
    public void A_flat_rsi_range_reads_50()
    {
        // Flat closes give RSI 100 on every initialized reading (no losses),
        // so the rolling range has no height and the convention reads 50.
        StochasticRelativeStrengthIndex stochRsi = new(rsiPeriod: 2, rangePeriod: 3);
        for (int i = 0; i < 10; i++)
        {
            stochRsi.UpdateRaw(77m);
        }

        Assert.True(stochRsi.IsInitialized);
        Check.Close(50m, stochRsi.Value);
    }

    [Fact]
    public void It_waits_for_the_rsi_and_then_for_the_range_to_fill()
    {
        // RSI period 3 needs 4 prices; range 2 then needs one more reading.
        StochasticRelativeStrengthIndex stochRsi = new(rsiPeriod: 3, rangePeriod: 2);
        Assert.False(stochRsi.HasInputs);

        foreach (decimal close in new[] { 10m, 11m, 10m, 12m })
        {
            stochRsi.UpdateRaw(close);
            Assert.True(stochRsi.HasInputs);
            Assert.False(stochRsi.IsInitialized);
        }

        stochRsi.UpdateRaw(11m);
        Assert.True(stochRsi.IsInitialized);
    }

    [Fact]
    public void Every_value_stays_within_0_and_100()
    {
        StochasticRelativeStrengthIndex stochRsi = new(rsiPeriod: 14, rangePeriod: 14);
        foreach (decimal close in Series.Closes)
        {
            stochRsi.UpdateRaw(close);
            if (stochRsi.IsInitialized)
            {
                Assert.InRange(stochRsi.Value, 0m, 100m);
            }
        }

        Assert.True(stochRsi.IsInitialized);
    }

    [Theory]
    [InlineData(0, 14)]
    [InlineData(14, 0)]
    [InlineData(-1, 3)]
    [InlineData(2, -3)]
    public void A_period_below_one_is_rejected(int rsiPeriod, int rangePeriod)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new StochasticRelativeStrengthIndex(rsiPeriod, rangePeriod));
    }

    [Fact]
    public void Reset_forgets_the_rsi_and_the_range()
    {
        StochasticRelativeStrengthIndex stochRsi = new(rsiPeriod: 2, rangePeriod: 3);
        foreach (decimal close in new[] { 10m, 12m, 10m, 14m, 12m, 13m })
        {
            stochRsi.UpdateRaw(close);
        }

        Assert.True(stochRsi.IsInitialized);

        stochRsi.Reset();

        Assert.False(stochRsi.HasInputs);
        Assert.False(stochRsi.IsInitialized);
        Assert.Equal(0m, stochRsi.Value);

        foreach (decimal close in new[] { 10m, 12m, 10m, 14m, 12m })
        {
            stochRsi.UpdateRaw(close);
        }

        Assert.True(stochRsi.IsInitialized);
        Check.Close(0m, stochRsi.Value);
    }
}
