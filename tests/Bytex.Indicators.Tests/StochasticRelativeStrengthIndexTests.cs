using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Stochastic RSI: (RSI - lowest RSI) / (highest RSI - lowest RSI) * 100 over the last
// rangePeriod initialized Wilder RSI readings, unsmoothed. A flat RSI range reads 50.
public class StochasticRelativeStrengthIndexTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // RSI period 2, range 3, closes 10 12 10 14 12 13.
        // Changes: +2 -2 +4 -2 +1. Wilder averages (stored as sums while seeding):
        //   after change 2: gain sum 2, loss sum 2          -> RSI 50
        //   after change 3: gain 2 + 4 - 2/2 = 5, loss 2 - 2/2 = 1      -> RSI 500/6 = 83.33..
        //   after change 4: gain 5 - 5/2 = 2.5, loss 1 + 2 - 1/2 = 2.5   -> RSI 50
        //   after change 5: gain 2.5 + 1 - 2.5/2 = 2.25, loss 2.5 - 2.5/2 = 1.25 -> RSI 225/3.5 = 64.2857..
        // Stoch RSI over the last 3 RSI readings:
        //   fifth close:  window [50, 83.33.., 50], current at the low  -> 0
        //   sixth close:  window [83.33.., 50, 64.2857..]
        //                 (64.2857.. - 50) / (83.33.. - 50) * 100 = 300/7 = 42.857142..
        StochasticRelativeStrengthIndex stochRsi = new(rsiPeriod: 2, rangePeriod: 3);

        foreach (decimal close in new[] { 10m, 12m, 10m, 14m })
        {
            stochRsi.UpdateRaw(close);
            Assert.False(stochRsi.IsInitialized);
        }

        stochRsi.UpdateRaw(12m);
        Assert.True(stochRsi.IsInitialized);
        Check.Close(50m, stochRsi.RsiValue);
        Check.Close(0m, stochRsi.Value);

        stochRsi.UpdateRaw(13m);
        Check.Close(225m / 3.5m, stochRsi.RsiValue);
        Check.Close(300m / 7m, stochRsi.Value);
    }

    [Fact]
    public void It_waits_for_the_rsi_and_then_for_the_range_to_fill()
    {
        // RSI(14) initializes on the 15th close; the range then needs 13 more closes.
        StochasticRelativeStrengthIndex stochRsi = new();
        Assert.False(stochRsi.HasInputs);

        for (int i = 0; i < 27; i++)
        {
            stochRsi.UpdateRaw(100m + i);
            Assert.False(stochRsi.IsInitialized);
        }

        stochRsi.UpdateRaw(200m);
        Assert.True(stochRsi.HasInputs);
        Assert.True(stochRsi.IsInitialized);
    }

    [Fact]
    public void A_flat_series_reads_the_neutral_middle()
    {
        StochasticRelativeStrengthIndex stochRsi = new(rsiPeriod: 2, rangePeriod: 3);

        foreach (decimal close in new[] { 10m, 10m, 10m, 10m, 10m, 10m })
        {
            stochRsi.UpdateRaw(close);
        }

        Assert.True(stochRsi.IsInitialized);
        Check.Close(50m, stochRsi.Value);
    }

    [Fact]
    public void A_rising_series_pins_the_value_at_the_top_of_its_range()
    {
        // Every change is a gain, so RSI sits at 100 and the range is flat at the top.
        StochasticRelativeStrengthIndex stochRsi = new(rsiPeriod: 3, rangePeriod: 4);

        for (int i = 0; i < 12; i++)
        {
            stochRsi.UpdateRaw(10m + i);
        }

        Assert.True(stochRsi.IsInitialized);
        Check.Close(100m, stochRsi.RsiValue);
        Check.Close(50m, stochRsi.Value); // flat range convention, even at RSI 100
    }

    [Theory]
    [InlineData(2, 3)]
    [InlineData(14, 14)]
    [InlineData(5, 9)]
    public void Values_match_the_naive_reference_on_a_long_series(int rsiPeriod, int rangePeriod)
    {
        decimal[] closes = Series.Closes;
        decimal?[] want = NaiveStochRsi(closes, rsiPeriod, rangePeriod);
        StochasticRelativeStrengthIndex stochRsi = new(rsiPeriod, rangePeriod);

        for (int i = 0; i < closes.Length; i++)
        {
            stochRsi.UpdateRaw(closes[i]);
            Assert.Equal(want[i].HasValue, stochRsi.IsInitialized);
            if (want[i] is { } expected)
            {
                Check.Close(expected, stochRsi.Value, tolerance: 0.000000001m, because: $"index {i}");
                Assert.InRange(stochRsi.Value, 0m, 100m);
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

        Assert.True(stochRsi.IsInitialized);

        stochRsi.Reset();
        Assert.False(stochRsi.HasInputs);
        Assert.False(stochRsi.IsInitialized);
        Assert.Equal(0m, stochRsi.Value);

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
    public void Periods_below_one_are_refused(int rsiPeriod, int rangePeriod)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new StochasticRelativeStrengthIndex(rsiPeriod, rangePeriod));
    }

    // Independent reference: Wilder RSI from scratch over the whole series, then the
    // stochastic formula over each trailing window of initialized RSI readings.
    private static decimal?[] NaiveStochRsi(decimal[] closes, int rsiPeriod, int rangePeriod)
    {
        decimal?[] result = new decimal?[closes.Length];
        List<decimal> rsiReadings = [];
        decimal avgGain = 0m;
        decimal avgLoss = 0m;

        for (int i = 1; i < closes.Length; i++)
        {
            decimal change = closes[i] - closes[i - 1];
            decimal gain = Math.Max(change, 0m);
            decimal loss = Math.Max(-change, 0m);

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

            if (i < rsiPeriod)
            {
                continue;
            }

            decimal rsi = avgLoss == 0m ? 100m : avgGain / (avgGain + avgLoss) * 100m;
            rsiReadings.Add(rsi);
            if (rsiReadings.Count < rangePeriod)
            {
                continue;
            }

            List<decimal> window = rsiReadings.Skip(rsiReadings.Count - rangePeriod).ToList();
            decimal highest = window.Max();
            decimal lowest = window.Min();
            result[i] = highest == lowest ? 50m : (rsi - lowest) / (highest - lowest) * 100m;
        }

        return result;
    }
}
