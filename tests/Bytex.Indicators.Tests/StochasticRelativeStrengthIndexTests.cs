using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Stochastic RSI: (RSI - lowest RSI) / (highest RSI - lowest RSI) * 100 over a rolling range of
// initialized Wilder RSI readings, unsmoothed. A flat RSI range reads 50, the same neutral
// convention Stochastics uses for a flat price window.
public class StochasticRelativeStrengthIndexTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // RSI period 2, range lookback 3, closes 10 12 10 14 12 13.
        // Wilder RSI(2) is initialized from the third close: changes +2 -2 give avgGain 1, avgLoss 1,
        // so RSI 50. Then +4: avgGain 2.5, avgLoss 0.5, RSI 250/3. Then -2: avgGain 1.25,
        // avgLoss 1.25, RSI 50. The range window is now [50, 250/3, 50] and the current reading
        // sits on its low, so the fifth close gives 0.
        // Sixth close +1: avgGain 1.125, avgLoss 0.625, RSI 450/7. The window is [250/3, 50, 450/7],
        // giving (450/7 - 50) / (250/3 - 50) * 100 = 300/7.
        StochasticRelativeStrengthIndex stochRsi = new(rsiPeriod: 2, rangePeriod: 3);
        decimal[] closes = [10m, 12m, 10m, 14m, 12m, 13m];

        for (int i = 0; i < closes.Length; i++)
        {
            stochRsi.UpdateRaw(closes[i]);
            Assert.Equal(i >= 4, stochRsi.IsInitialized);
        }

        Check.Close(300m / 7m, stochRsi.Value);
    }

    [Fact]
    public void The_fifth_close_of_the_hand_computed_table_reads_zero()
    {
        StochasticRelativeStrengthIndex stochRsi = new(rsiPeriod: 2, rangePeriod: 3);
        foreach (decimal close in new[] { 10m, 12m, 10m, 14m, 12m })
        {
            stochRsi.UpdateRaw(close);
        }

        Assert.True(stochRsi.IsInitialized);
        Check.Close(0m, stochRsi.Value);
    }

    [Fact]
    public void A_flat_rsi_range_reads_fifty()
    {
        // A flat price series pins Wilder RSI at 100 in this engine, so every reading in the
        // range window is the same and the stochastic position is the neutral middle.
        StochasticRelativeStrengthIndex stochRsi = new(rsiPeriod: 2, rangePeriod: 3);
        foreach (decimal close in new[] { 10m, 10m, 10m, 10m, 10m, 10m })
        {
            stochRsi.UpdateRaw(close);
        }

        Assert.True(stochRsi.IsInitialized);
        Check.Close(50m, stochRsi.Value);
    }

    [Theory]
    [InlineData(2, 3)]
    [InlineData(14, 14)]
    [InlineData(5, 9)]
    public void Values_match_a_from_scratch_reference_on_a_long_series(int rsiPeriod, int rangePeriod)
    {
        decimal[] closes = Series.Closes;
        decimal?[] want = ReferenceStochRsi(closes, rsiPeriod, rangePeriod);
        StochasticRelativeStrengthIndex stochRsi = new(rsiPeriod, rangePeriod);

        for (int i = 0; i < closes.Length; i++)
        {
            stochRsi.UpdateRaw(closes[i]);
            Assert.Equal(want[i].HasValue, stochRsi.IsInitialized);
            if (want[i] is decimal expected)
            {
                Check.Close(expected, stochRsi.Value, because: $"index {i}");
            }
        }
    }

    [Fact]
    public void Reset_returns_it_to_a_fresh_state()
    {
        StochasticRelativeStrengthIndex stochRsi = new(rsiPeriod: 2, rangePeriod: 3);
        foreach (decimal close in new[] { 10m, 12m, 10m, 14m, 12m, 13m })
        {
            stochRsi.UpdateRaw(close);
        }

        stochRsi.Reset();

        Assert.False(stochRsi.HasInputs);
        Assert.False(stochRsi.IsInitialized);
        Check.Close(0m, stochRsi.Value);

        foreach (decimal close in new[] { 10m, 12m, 10m, 14m, 12m, 13m })
        {
            stochRsi.UpdateRaw(close);
        }

        Check.Close(300m / 7m, stochRsi.Value);
    }

    [Theory]
    [InlineData(0, 14)]
    [InlineData(14, 0)]
    [InlineData(-1, 3)]
    [InlineData(2, -3)]
    public void A_period_below_one_is_refused(int rsiPeriod, int rangePeriod)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new StochasticRelativeStrengthIndex(rsiPeriod, rangePeriod));
    }

    /// <summary>
    /// The textbook definition recomputed from scratch: Wilder RSI for every close, then the
    /// stochastic position of each initialized reading inside the last rangePeriod readings.
    /// Shares no code with the indicator under test.
    /// </summary>
    private static decimal?[] ReferenceStochRsi(decimal[] closes, int rsiPeriod, int rangePeriod)
    {
        decimal?[] rsi = new decimal?[closes.Length];
        decimal avgGain = 0m;
        decimal avgLoss = 0m;
        for (int i = 1; i < closes.Length; i++)
        {
            decimal change = closes[i] - closes[i - 1];
            decimal gain = change > 0m ? change : 0m;
            decimal loss = change < 0m ? -change : 0m;
            if (i <= rsiPeriod)
            {
                avgGain += gain / rsiPeriod;
                avgLoss += loss / rsiPeriod;
            }
            else
            {
                avgGain = (avgGain * (rsiPeriod - 1) + gain) / rsiPeriod;
                avgLoss = (avgLoss * (rsiPeriod - 1) + loss) / rsiPeriod;
            }

            if (i >= rsiPeriod)
            {
                rsi[i] = avgLoss == 0m ? 100m : 100m - 100m / (1m + avgGain / avgLoss);
            }
        }

        decimal?[] result = new decimal?[closes.Length];
        List<decimal> readings = [];
        for (int i = 0; i < closes.Length; i++)
        {
            if (rsi[i] is not decimal current)
            {
                continue;
            }

            readings.Add(current);
            if (readings.Count < rangePeriod)
            {
                continue;
            }

            decimal highest = readings.Skip(readings.Count - rangePeriod).Max();
            decimal lowest = readings.Skip(readings.Count - rangePeriod).Min();
            result[i] = highest == lowest ? 50m : (current - lowest) / (highest - lowest) * 100m;
        }

        return result;
    }
}
