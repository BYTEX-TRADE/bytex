using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Stochastic RSI: (RSI - lowest RSI) / (highest RSI - lowest RSI) * 100 over the last `lookback`
// initialized Wilder RSI readings, unsmoothed. The first value needs rsiPeriod + lookback closes:
// the RSI itself needs rsiPeriod + 1 closes, and the window then needs lookback - 1 more readings.
// A flat RSI range (highest == lowest) reads 50, the midpoint.
public class StochasticRsiTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // RSI period 2, lookback 3, closes 10 12 10 14 12 13.
        // Wilder averages (avg = (avg * 1 + current) / 2 after the seed):
        // close 12: gain 2            -> avgGain 1,     avgLoss 0     -> RSI 100 (not yet initialized)
        // close 10: loss 2            -> avgGain 1,     avgLoss 1     -> RSI 50
        // close 14: gain 4            -> avgGain 2.5,   avgLoss 0.5   -> RSI 100 - 100/6 = 250/3
        // close 12: loss 2            -> avgGain 1.25,  avgLoss 1.25  -> RSI 50
        // close 13: gain 1            -> avgGain 1.125, avgLoss 0.625 -> RSI 100 - 100/2.8 = 450/7
        // Window of 3 initialized readings at close 12: [50, 250/3, 50] -> (50 - 50) / (250/3 - 50) = 0.
        // At close 13: [250/3, 50, 450/7] -> (450/7 - 50) / (250/3 - 50) = (100/7) / (100/3) = 3/7 -> 300/7.
        StochasticRsi stochRsi = new(2, 3);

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
    public void It_is_not_initialized_before_rsiPeriod_plus_lookback_closes()
    {
        StochasticRsi stochRsi = new(5, 3); // first value on close 5 + 3 = 8
        decimal[] closes = [10m, 11m, 10m, 12m, 11m, 13m, 12m, 14m];

        for (int i = 0; i < closes.Length - 1; i++)
        {
            stochRsi.UpdateRaw(closes[i]);
            Assert.True(stochRsi.HasInputs);
            Assert.False(stochRsi.IsInitialized, $"after {i + 1} closes");
        }

        stochRsi.UpdateRaw(closes[^1]);
        Assert.True(stochRsi.IsInitialized);
    }

    [Fact]
    public void A_flat_series_reads_the_midpoint_instead_of_dividing_by_zero()
    {
        // A flat price series gives RSI 100 throughout (no losses), so the RSI range is flat.
        StochasticRsi stochRsi = new(2, 3);
        for (int i = 0; i < 8; i++)
        {
            stochRsi.UpdateRaw(100m);
        }

        Assert.True(stochRsi.IsInitialized);
        Assert.Equal(50m, stochRsi.Value);
    }

    [Fact]
    public void A_rising_series_pins_the_value_at_100()
    {
        // Every close is a new RSI high within the window, so the reading sits at the top of its range.
        StochasticRsi stochRsi = new(2, 3);
        foreach (decimal close in new[] { 10m, 11m, 10m, 12m, 13m, 14m, 15m })
        {
            stochRsi.UpdateRaw(close);
        }

        Assert.True(stochRsi.IsInitialized);
        Check.Close(100m, stochRsi.Value);
    }

    [Fact]
    public void Values_match_the_naive_reference_on_a_long_series()
    {
        decimal[] closes = Series.Closes;
        decimal?[] want = ReferenceStochasticRsi(closes, 5, 4);
        StochasticRsi stochRsi = new(5, 4);

        for (int i = 0; i < closes.Length; i++)
        {
            stochRsi.UpdateRaw(closes[i]);
            Assert.Equal(want[i].HasValue, stochRsi.IsInitialized);
            if (want[i] is { } expected)
            {
                Check.Close(expected, stochRsi.Value, because: $"index {i}");
            }
        }
    }

    [Theory]
    [InlineData(0, 3)]
    [InlineData(14, 0)]
    [InlineData(-1, 3)]
    public void A_period_below_one_is_rejected(int rsiPeriod, int lookback)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new StochasticRsi(rsiPeriod, lookback));
    }

    [Fact]
    public void Reset_forgets_the_rsi_state_and_the_range_window()
    {
        StochasticRsi stochRsi = new(2, 3);
        foreach (decimal close in new[] { 10m, 12m, 10m, 14m, 12m, 13m })
        {
            stochRsi.UpdateRaw(close);
        }

        Assert.True(stochRsi.IsInitialized);

        stochRsi.Reset();

        Assert.False(stochRsi.HasInputs);
        Assert.False(stochRsi.IsInitialized);
        Assert.Equal(0m, stochRsi.Value);

        // The hand-computed table replays identically after a reset.
        foreach (decimal close in new[] { 10m, 12m, 10m, 14m, 12m })
        {
            stochRsi.UpdateRaw(close);
        }

        Check.Close(0m, stochRsi.Value);
    }

    // Independent reference: Wilder RSI from the test project's own reference, then a plain
    // min/max scan of the last `lookback` initialized readings. A flat range reads 50.
    private static decimal?[] ReferenceStochasticRsi(decimal[] closes, int rsiPeriod, int lookback)
    {
        decimal?[] rsi = Reference.RsiWilder(closes, rsiPeriod);
        decimal?[] result = new decimal?[closes.Length];
        List<decimal> initialized = [];

        for (int i = 0; i < closes.Length; i++)
        {
            if (rsi[i] is not { } reading)
            {
                continue;
            }

            initialized.Add(reading);
            if (initialized.Count < lookback)
            {
                continue;
            }

            decimal lowest = decimal.MaxValue;
            decimal highest = decimal.MinValue;
            for (int j = initialized.Count - lookback; j < initialized.Count; j++)
            {
                lowest = Math.Min(lowest, initialized[j]);
                highest = Math.Max(highest, initialized[j]);
            }

            result[i] = highest == lowest ? 50m : (reading - lowest) / (highest - lowest) * 100m;
        }

        return result;
    }
}
