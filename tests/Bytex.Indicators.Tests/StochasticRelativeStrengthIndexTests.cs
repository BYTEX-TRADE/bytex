using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Stochastic RSI: stochastic of the last `lookback` initialized Wilder RSI readings, 0-100, unsmoothed.
// Worked example from the starter issue, RSI period 2, lookback 3, closes 10 12 10 14 12 13.
// Changes: +2 -2 +4 -2 +1. Wilder averages (seed = mean of first 2 changes, then avg = (avg + current) / 2):
//   close 3 (10): avgGain 1,     avgLoss 1     -> RSI 50
//   close 4 (14): avgGain 2.5,   avgLoss 0.5   -> RSI 250/3 = 83.333...
//   close 5 (12): avgGain 1.25,  avgLoss 1.25  -> RSI 50
//   close 6 (13): avgGain 1.125, avgLoss 0.625 -> RSI 450/7 = 64.285714...
// StochRSI at close 5 over RSI {50, 250/3, 50}: (50 - 50) / (250/3 - 50) = 0.
// StochRSI at close 6 over RSI {250/3, 50, 450/7}: (450/7 - 50) / (250/3 - 50) = (100/7) / (100/3) = 3/7 -> 300/7.
public class StochasticRelativeStrengthIndexTests
{
    [Fact]
    public void It_reproduces_the_starter_issue_worked_example()
    {
        StochasticRelativeStrengthIndex stochRsi = new(rsiPeriod: 2, lookback: 3);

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
        Check.Close(450m / 7m, stochRsi.RsiValue);
    }

    [Fact]
    public void It_needs_period_plus_lookback_prices()
    {
        // RSI(2) first initializes on the 3rd price; 3 RSI readings need 5 prices in total.
        StochasticRelativeStrengthIndex stochRsi = new(rsiPeriod: 2, lookback: 3);
        Assert.False(stochRsi.HasInputs);

        stochRsi.UpdateRaw(10m);
        Assert.True(stochRsi.HasInputs);

        foreach (decimal close in new[] { 11m, 10m, 11m })
        {
            stochRsi.UpdateRaw(close);
            Assert.False(stochRsi.IsInitialized);
        }

        stochRsi.UpdateRaw(10m);
        Assert.True(stochRsi.IsInitialized);
    }

    [Fact]
    public void A_flat_rsi_range_reads_50()
    {
        // A strictly rising series pins RSI at 100, so the rolling range is flat.
        StochasticRelativeStrengthIndex stochRsi = new(rsiPeriod: 2, lookback: 3);
        for (int i = 1; i <= 10; i++)
        {
            stochRsi.UpdateRaw(i);
        }

        Assert.True(stochRsi.IsInitialized);
        Assert.Equal(100m, stochRsi.RsiValue);
        Assert.Equal(50m, stochRsi.Value);
    }

    [Fact]
    public void The_newest_rsi_at_the_top_of_its_range_reads_100()
    {
        // RSI readings: 50, 250/3, then a further rise keeps RSI at the window high.
        StochasticRelativeStrengthIndex stochRsi = new(rsiPeriod: 2, lookback: 2);
        foreach (decimal close in new[] { 10m, 12m, 10m, 14m })
        {
            stochRsi.UpdateRaw(close);
        }

        Assert.True(stochRsi.IsInitialized);
        Check.Close(100m, stochRsi.Value);
    }

    [Fact]
    public void Every_value_stays_within_0_and_100()
    {
        StochasticRelativeStrengthIndex stochRsi = new(rsiPeriod: 14, lookback: 14);
        foreach (decimal close in Series.Closes)
        {
            stochRsi.UpdateRaw(close);
            Assert.InRange(stochRsi.Value, 0m, 100m);
        }

        Assert.True(stochRsi.IsInitialized);
    }

    [Theory]
    [InlineData(0, 3)]
    [InlineData(2, 0)]
    [InlineData(-14, 14)]
    public void A_period_or_lookback_below_one_is_rejected(int rsiPeriod, int lookback)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new StochasticRelativeStrengthIndex(rsiPeriod, lookback));
    }

    [Fact]
    public void Reset_forgets_the_rsi_and_the_window()
    {
        StochasticRelativeStrengthIndex stochRsi = new(rsiPeriod: 2, lookback: 3);
        foreach (decimal close in new[] { 10m, 12m, 10m, 14m, 12m, 13m })
        {
            stochRsi.UpdateRaw(close);
        }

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
