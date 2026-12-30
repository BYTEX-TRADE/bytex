using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Stochastic RSI: (RSI - lowest RSI in window) / (highest - lowest) * 100 over
// initialized Wilder RSI readings only; a flat RSI range reads 50.
public class StochasticRelativeStrengthIndexTests
{
    [Fact]
    public void It_matches_the_hand_computed_starter_vector()
    {
        // RSI period 2, range lookback 3, closes 10 12 10 14 12 13.
        // Changes: +2 -2 +4 -2 +1. Wilder averages (seed = mean of first 2 changes):
        //   close 10: avgGain 1,    avgLoss 1    -> RSI 50
        //   close 14: avgGain 5/2,  avgLoss 1/2  -> RSI 250/3 = 83.333...
        //   close 12: avgGain 5/4,  avgLoss 5/4  -> RSI 50
        //   close 13: avgGain 9/8,  avgLoss 5/8  -> RSI 450/7 = 64.285714...
        // Fifth close: window (50, 250/3, 50), current at the low  -> 0.
        // Sixth close: window (250/3, 50, 450/7) ->
        //   (450/7 - 50) / (250/3 - 50) * 100 = (100/7) / (100/3) * 100 = 300/7.
        StochasticRelativeStrengthIndex stochRsi = new(rsiPeriod: 2, rangePeriod: 3);
        decimal[] closes = [10m, 12m, 10m, 14m, 12m, 13m];

        for (int i = 0; i < 4; i++)
        {
            stochRsi.UpdateRaw(closes[i]);
            Assert.False(stochRsi.IsInitialized, $"index {i}");
        }

        stochRsi.UpdateRaw(closes[4]);
        Assert.True(stochRsi.IsInitialized);
        Check.Close(0m, stochRsi.Value);
        Check.Close(50m, stochRsi.RsiValue);

        stochRsi.UpdateRaw(closes[5]);
        Check.Close(300m / 7m, stochRsi.Value);
        Check.Close(450m / 7m, stochRsi.RsiValue);
    }

    [Theory]
    [InlineData(2, 3)]
    [InlineData(5, 5)]
    [InlineData(14, 14)]
    public void Values_match_a_naive_reference_on_a_long_series(int rsiPeriod, int rangePeriod)
    {
        decimal[] closes = Series.Closes;
        decimal?[] rsi = Reference.RsiWilder(closes, rsiPeriod);
        StochasticRelativeStrengthIndex stochRsi = new(rsiPeriod, rangePeriod);
        List<decimal> window = [];

        for (int i = 0; i < closes.Length; i++)
        {
            stochRsi.UpdateRaw(closes[i]);
            if (rsi[i] is { } reading)
            {
                window.Add(reading);
                if (window.Count > rangePeriod)
                {
                    window.RemoveAt(0);
                }
            }

            bool ready = window.Count == rangePeriod;
            Assert.Equal(ready, stochRsi.IsInitialized);
            if (ready)
            {
                decimal range = window.Max() - window.Min();
                decimal expected = range == 0m ? 50m : (window[^1] - window.Min()) / range * 100m;
                Check.Close(expected, stochRsi.Value, because: $"index {i}");
            }
        }
    }

    [Fact]
    public void A_flat_series_reads_the_neutral_middle_once_the_window_fills()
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
    public void A_relentless_rise_pins_the_value_at_the_top_of_its_range()
    {
        StochasticRelativeStrengthIndex stochRsi = new(rsiPeriod: 2, rangePeriod: 3);

        foreach (decimal close in new[] { 10m, 11m, 12m, 13m, 14m, 15m })
        {
            stochRsi.UpdateRaw(close);
        }

        // RSI is 100 throughout (no losses), so the range is flat and reads 50,
        // not 100: the value measures position inside the RSI range.
        Assert.True(stochRsi.IsInitialized);
        Check.Close(100m, stochRsi.RsiValue);
        Check.Close(50m, stochRsi.Value);
    }

    [Fact]
    public void Reset_clears_the_rsi_and_the_window()
    {
        StochasticRelativeStrengthIndex stochRsi = new(rsiPeriod: 2, rangePeriod: 3);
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
    }

    [Theory]
    [InlineData(0, 14)]
    [InlineData(14, 0)]
    [InlineData(-1, 3)]
    public void Periods_below_one_are_refused(int rsiPeriod, int rangePeriod)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new StochasticRelativeStrengthIndex(rsiPeriod, rangePeriod));
    }
}
