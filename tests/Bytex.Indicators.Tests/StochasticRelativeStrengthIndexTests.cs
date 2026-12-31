using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Stochastic RSI, unsmoothed: (RSI - lowest RSI) / (highest RSI - lowest RSI) * 100 over the
// last lookbackPeriod initialized Wilder RSI readings. A flat RSI range reads 50.
// The first textbook value needs rsiPeriod + lookbackPeriod bars: the first initialized RSI
// is on bar rsiPeriod + 1, and the range then needs lookbackPeriod such readings.
public class StochasticRelativeStrengthIndexTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // RSI period 2, lookback 3. Closes 10, 12, 10, 14, 12, 13 (changes +2, -2, +4, -2, +1).
        // Wilder averages (gain, loss) and RSI from the third close on:
        //   close 10: (1, 1)          -> RSI 50
        //   close 14: (2.5, 0.5)      -> RSI 250/3
        //   close 12: (1.25, 1.25)    -> RSI 50, at the bottom of [50, 250/3]  -> Stoch RSI 0
        //   close 13: (1.125, 0.625)  -> RSI 450/7, in [50, 250/3]:
        //             (450/7 - 50) / (250/3 - 50) * 100 = 300/7
        StochasticRelativeStrengthIndex stochRsi = new(2, 3);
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
    public void A_current_RSI_at_the_top_of_its_range_gives_100()
    {
        // Continuing the table above with a close of 20 (change +7): the Wilder averages
        // become (4.0625, 0.3125), RSI 1300/14, above the previous window's readings
        // 50 and 450/7, so the latest RSI is the window maximum.
        StochasticRelativeStrengthIndex stochRsi = new(2, 3);
        foreach (decimal close in new[] { 10m, 12m, 10m, 14m, 12m, 13m, 20m })
        {
            stochRsi.UpdateRaw(close);
        }

        Check.Close(100m, stochRsi.Value);
    }

    [Theory]
    [InlineData(2, 3)]
    [InlineData(5, 4)]
    [InlineData(14, 14)]
    public void From_the_first_textbook_value_on_it_matches_the_naive_reference(int rsiPeriod, int lookbackPeriod)
    {
        decimal[] closes = Series.Bars.Select(bar => bar.Close).ToArray();
        decimal?[] want = ReferenceStochRsi(closes, rsiPeriod, lookbackPeriod);
        StochasticRelativeStrengthIndex stochRsi = new(rsiPeriod, lookbackPeriod);

        for (int i = 0; i < closes.Length; i++)
        {
            stochRsi.UpdateRaw(closes[i]);
            Assert.Equal(want[i].HasValue, stochRsi.IsInitialized);
            if (want[i] is { } expected)
            {
                Check.Close(expected, stochRsi.Value, because: $"index {i}");
                Assert.InRange(stochRsi.Value, 0m, 100m);
            }
        }
    }

    [Fact]
    public void A_flat_RSI_range_reads_the_midpoint_instead_of_dividing_by_zero()
    {
        // A strictly rising series pins Wilder RSI at 100, so its range is flat.
        StochasticRelativeStrengthIndex stochRsi = new(2, 3);
        for (int i = 1; i <= 10; i++)
        {
            stochRsi.UpdateRaw(i);
        }

        Assert.True(stochRsi.IsInitialized);
        Assert.Equal(50m, stochRsi.Value);
    }

    [Fact]
    public void Bars_feed_the_close()
    {
        StochasticRelativeStrengthIndex fromBars = new(2, 3);
        StochasticRelativeStrengthIndex fromRaw = new(2, 3);
        foreach (decimal close in new[] { 10m, 12m, 10m, 14m, 12m, 13m })
        {
            fromBars.Update(Make.Bar(high: close + 5m, low: close - 5m, close: close));
            fromRaw.UpdateRaw(close);
        }

        Assert.Equal(fromRaw.Value, fromBars.Value);
        Assert.Equal(fromRaw.IsInitialized, fromBars.IsInitialized);
    }

    [Theory]
    [InlineData(0, 3, "rsiPeriod")]
    [InlineData(-1, 3, "rsiPeriod")]
    [InlineData(2, 0, "lookbackPeriod")]
    [InlineData(2, -3, "lookbackPeriod")]
    public void A_period_below_one_is_rejected_under_its_own_name(int rsiPeriod, int lookbackPeriod, string paramName)
    {
        ArgumentOutOfRangeException error = Assert.Throws<ArgumentOutOfRangeException>(
            () => new StochasticRelativeStrengthIndex(rsiPeriod, lookbackPeriod));
        Assert.Equal(paramName, error.ParamName);
    }

    [Fact]
    public void Reset_forgets_the_RSI_and_its_range()
    {
        StochasticRelativeStrengthIndex stochRsi = new(2, 3);
        foreach (decimal close in new[] { 10m, 12m, 10m, 14m, 12m, 13m })
        {
            stochRsi.UpdateRaw(close);
        }

        stochRsi.Reset();

        Assert.False(stochRsi.HasInputs);
        Assert.False(stochRsi.IsInitialized);
        Assert.Equal(0m, stochRsi.Value);

        // Replaying the same closes reproduces the same first textbook values.
        foreach (decimal close in new[] { 10m, 12m, 10m, 14m, 12m })
        {
            stochRsi.UpdateRaw(close);
        }

        Assert.True(stochRsi.IsInitialized);
        Check.Close(0m, stochRsi.Value);
    }

    // Independent reference: Wilder RSI from scratch, then the stochastic over its
    // initialized readings only. Shares no code with the indicator under test.
    private static decimal?[] ReferenceStochRsi(decimal[] closes, int rsiPeriod, int lookbackPeriod)
    {
        decimal?[] result = new decimal?[closes.Length];
        List<decimal> rsiReadings = [];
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

            if (i < rsiPeriod)
            {
                continue;
            }

            rsiReadings.Add(avgLoss == 0m ? 100m : 100m - (100m / (1m + (avgGain / avgLoss))));
            if (rsiReadings.Count < lookbackPeriod)
            {
                continue;
            }

            List<decimal> window = rsiReadings.Skip(rsiReadings.Count - lookbackPeriod).ToList();
            decimal range = window.Max() - window.Min();
            result[i] = range == 0m ? 50m : (window[^1] - window.Min()) / range * 100m;
        }

        return result;
    }
}
