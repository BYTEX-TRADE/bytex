using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Stochastic RSI: the stochastic calculation applied to initialized Wilder RSI readings, unsmoothed, on 0-100.
// Only RSI readings after IsInitialized enter the rolling window; a flat RSI range reads 50.
public class StochasticRsiTests
{
    [Fact]
    public void Values_match_the_hand_computed_example_in_the_issue()
    {
        // Wilder RSI period 2 over closes 10, 12, 10, 14, 12, 13 (alpha = 1/2):
        // close 10: seed only
        // close 12: gain 2, loss 0 -> avgGain 1, avgLoss 0       -> RSI 100 (not initialized yet)
        // close 10: gain 0, loss 2 -> avgGain 1, avgLoss 1       -> RSI 50
        // close 14: gain 4, loss 0 -> avgGain 2.5, avgLoss 0.5   -> RSI 250/3
        // close 12: gain 0, loss 2 -> avgGain 1.25, avgLoss 1.25 -> RSI 50
        // close 13: gain 1, loss 0 -> avgGain 1.125, avgLoss 0.625 -> RSI 450/7
        // Lookback 3 over initialized RSI readings:
        // bar 5: [50, 250/3, 50] -> (50 - 50) / (250/3 - 50) * 100 = 0
        // bar 6: [250/3, 50, 450/7] -> (450/7 - 50) / (250/3 - 50) * 100 = 300/7
        decimal[] closes = [10m, 12m, 10m, 14m, 12m, 13m];
        StochasticRsi stochRsi = new(rsiPeriod: 2, lookbackPeriod: 3);

        foreach (decimal close in closes[..4])
        {
            stochRsi.UpdateRaw(close);
            Assert.True(stochRsi.HasInputs);
            Assert.False(stochRsi.IsInitialized);
        }

        stochRsi.UpdateRaw(closes[4]);
        Assert.True(stochRsi.IsInitialized);
        Assert.Equal(0m, stochRsi.Value);

        stochRsi.UpdateRaw(closes[5]);
        Assert.True(stochRsi.IsInitialized);
        Check.Close(300m / 7m, stochRsi.Value);
    }

    [Theory]
    [InlineData(2, 3)]
    [InlineData(5, 5)]
    [InlineData(14, 14)]
    public void Values_match_the_naive_reference_on_a_long_series(int rsiPeriod, int lookbackPeriod)
    {
        decimal[] closes = Series.Closes;
        decimal?[] want = Reference.StochRsi(closes, rsiPeriod, lookbackPeriod);
        StochasticRsi stochRsi = new(rsiPeriod, lookbackPeriod);

        for (int i = 0; i < closes.Length; i++)
        {
            stochRsi.UpdateRaw(closes[i]);
            if (want[i] is null)
            {
                Assert.False(stochRsi.IsInitialized, $"index {i}");
            }
            else
            {
                Assert.True(stochRsi.IsInitialized, $"index {i}");
                Check.Close(want[i]!.Value, stochRsi.Value, because: $"index {i}");
            }
        }
    }

    [Fact]
    public void A_flat_rsi_range_reads_fifty()
    {
        // Every close rises, so the Wilder RSI is 100 at every initialized reading: the range is zero.
        StochasticRsi stochRsi = new(rsiPeriod: 2, lookbackPeriod: 2);

        foreach (decimal close in new[] { 1m, 2m, 3m, 4m, 5m })
        {
            stochRsi.UpdateRaw(close);
        }

        Assert.True(stochRsi.IsInitialized);
        Assert.Equal(50m, stochRsi.Value);
    }

    [Fact]
    public void It_becomes_initialized_on_exactly_rsiPeriod_plus_lookback_bars()
    {
        StochasticRsi stochRsi = new(rsiPeriod: 3, lookbackPeriod: 4);

        for (int i = 1; i <= 6; i++)
        {
            stochRsi.UpdateRaw(Series.Closes[i - 1]);
            Assert.True(stochRsi.HasInputs);
            Assert.False(stochRsi.IsInitialized, $"after {i} bars");
        }

        stochRsi.UpdateRaw(Series.Closes[6]);
        Assert.True(stochRsi.IsInitialized);
    }

    [Theory]
    [InlineData(0, 3)]
    [InlineData(-1, 3)]
    [InlineData(3, 0)]
    [InlineData(3, -1)]
    public void A_period_below_one_is_rejected(int rsiPeriod, int lookbackPeriod)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new StochasticRsi(rsiPeriod, lookbackPeriod));
    }

    [Fact]
    public void Reset_clears_the_rsi_and_the_window()
    {
        decimal[] closes = [10m, 12m, 10m, 14m, 12m, 13m];
        StochasticRsi stochRsi = new(rsiPeriod: 2, lookbackPeriod: 3);
        foreach (decimal close in closes)
        {
            stochRsi.UpdateRaw(close);
        }

        stochRsi.Reset();

        Assert.False(stochRsi.HasInputs);
        Assert.False(stochRsi.IsInitialized);
        Assert.Equal(0m, stochRsi.Value);

        // If the inner RSI or the rolling window had kept state, the replay would not reproduce 0 and 300/7.
        foreach (decimal close in closes[..4])
        {
            stochRsi.UpdateRaw(close);
            Assert.False(stochRsi.IsInitialized);
        }

        stochRsi.UpdateRaw(closes[4]);
        Assert.Equal(0m, stochRsi.Value);
        stochRsi.UpdateRaw(closes[5]);
        Check.Close(300m / 7m, stochRsi.Value);
    }
}
