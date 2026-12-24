using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Stochastic RSI: stochastic over initialized Wilder RSI readings, unsmoothed, 0-100.
// Expected values below are derived by hand from the Wilder recurrence, not from the class:
// the engine RSI stores gain/loss sums while seeding (first `period` changes) and then applies
// sum += today - sum / period, which keeps the same ratio as Wilder's averages.
public class StochasticRelativeStrengthIndexTests
{
    [Fact]
    public void Starter_vector_matches_the_hand_computed_table()
    {
        // RSI period 2, range lookback 3. Closes and the Wilder sums behind each RSI reading:
        // close   10    12    10     14      12      13
        // gainSum  -     2     2      5       2.5     2.25
        // lossSum  -     0     2      1       2.5     1.25
        // RSI      -   (seed)  50     250/3   50      450/7
        // The first initialized RSI reading is the third close, so the range window holds
        // [50, 250/3, 50] on the fifth close: current is the low, Stochastic RSI is 0.
        // On the sixth close the window is [250/3, 50, 450/7]:
        // (450/7 - 50) / (250/3 - 50) * 100 = (100/7) / (100/3) * 100 = 300/7.
        StochasticRelativeStrengthIndex stochRsi = new(rsiPeriod: 2, rangePeriod: 3);
        decimal[] closes = [10m, 12m, 10m, 14m, 12m, 13m];

        for (int i = 0; i < 4; i++)
        {
            stochRsi.UpdateRaw(closes[i]);
            Assert.False(stochRsi.IsInitialized, $"after {i + 1} closes");
        }

        stochRsi.UpdateRaw(closes[4]);
        Assert.True(stochRsi.IsInitialized);
        Assert.Equal(50m, stochRsi.RsiValue);
        Assert.Equal(0m, stochRsi.Value);

        stochRsi.UpdateRaw(closes[5]);
        Check.Close(450m / 7m, stochRsi.RsiValue);
        Check.Close(300m / 7m, stochRsi.Value);
    }

    [Fact]
    public void It_becomes_initialized_on_exactly_the_rsi_plus_range_bar()
    {
        // RSI needs rsiPeriod changes (rsiPeriod + 1 closes) before its first reading counts,
        // and the range then needs rangePeriod readings.
        StochasticRelativeStrengthIndex stochRsi = new(rsiPeriod: 3, rangePeriod: 4);
        decimal[] closes = [10m, 11m, 10m, 12m, 11m, 13m, 12m];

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
    public void A_flat_price_series_reads_the_neutral_middle()
    {
        // Flat prices pin the engine RSI at a constant, so the RSI range has no height.
        // The convention is 50, as with Stochastics on a flat window - not 0, which would
        // read as "RSI at its low" when nothing has moved at all.
        StochasticRelativeStrengthIndex stochRsi = new(rsiPeriod: 2, rangePeriod: 3);

        for (int i = 0; i < 6; i++)
        {
            stochRsi.UpdateRaw(10m);
        }

        Assert.True(stochRsi.IsInitialized);
        Assert.Equal(50m, stochRsi.Value);
    }

    [Fact]
    public void A_relentless_rise_saturates_at_one_hundred_and_a_relentless_fall_at_zero()
    {
        StochasticRelativeStrengthIndex rising = new(rsiPeriod: 2, rangePeriod: 3);
        StochasticRelativeStrengthIndex falling = new(rsiPeriod: 2, rangePeriod: 3);

        // RSI is pinned at 100 (rise) / 0 (fall) from its first initialized reading, so the
        // range is flat and the neutral convention applies until a reading actually moves.
        // One reversal bar then puts the current reading at the opposite end of the range.
        foreach (decimal close in new[] { 10m, 11m, 12m, 13m, 14m })
        {
            rising.UpdateRaw(close);
        }

        foreach (decimal close in new[] { 14m, 13m, 12m, 11m, 10m })
        {
            falling.UpdateRaw(close);
        }

        Assert.Equal(100m, rising.RsiValue);
        Assert.Equal(0m, falling.RsiValue);

        rising.UpdateRaw(13m);
        falling.UpdateRaw(11m);

        Assert.True(rising.Value < 50m, $"rising then reversing read {rising.Value}");
        Assert.True(falling.Value > 50m, $"falling then reversing read {falling.Value}");
    }

    [Theory]
    [InlineData(2, 3)]
    [InlineData(5, 5)]
    [InlineData(14, 14)]
    public void Values_match_a_from_scratch_reference_on_the_shared_series(int rsiPeriod, int rangePeriod)
    {
        decimal[] closes = Series.Bars.Select(bar => bar.Close).ToArray();
        decimal?[] want = ReferenceStochRsi(closes, rsiPeriod, rangePeriod);
        StochasticRelativeStrengthIndex stochRsi = new(rsiPeriod, rangePeriod);

        for (int i = 0; i < closes.Length; i++)
        {
            stochRsi.UpdateRaw(closes[i]);
            Assert.Equal(want[i] is not null, stochRsi.IsInitialized);
            if (want[i] is { } expected)
            {
                // 1e-12, not the usual 1e-18: the reference re-divides the Wilder sums on
                // every bar while the engine deliberately does not re-divide on a flat bar,
                // so the last decimal digits legitimately differ.
                Check.Close(expected, stochRsi.Value, 0.000000000001m, because: $"index {i}");
                Assert.InRange(stochRsi.Value, 0m, 100m);
            }
        }
    }

    [Fact]
    public void The_oldest_rsi_reading_leaves_the_range()
    {
        // After the starter vector the window is [250/3, 50, 450/7]. Two more closes chosen so
        // RSI falls below every reading in that window: the 250/3 high must be evicted, or the
        // value would be measured against a range the lookback no longer covers.
        StochasticRelativeStrengthIndex stochRsi = new(rsiPeriod: 2, rangePeriod: 3);
        foreach (decimal close in new[] { 10m, 12m, 10m, 14m, 12m, 13m, 10m, 9m })
        {
            stochRsi.UpdateRaw(close);
        }

        decimal[] closes = [10m, 12m, 10m, 14m, 12m, 13m, 10m, 9m];
        decimal?[] want = ReferenceStochRsi(closes, 2, 3);
        Check.Close(want[^1]!.Value, stochRsi.Value);
        Assert.Equal(0m, stochRsi.Value); // current RSI is the window low once the old high is gone
    }

    [Theory]
    [InlineData(0, 14, "rsiPeriod")]
    [InlineData(-1, 14, "rsiPeriod")]
    [InlineData(14, 0, "rangePeriod")]
    [InlineData(14, -3, "rangePeriod")]
    public void A_period_below_one_is_rejected_under_its_own_name(int rsiPeriod, int rangePeriod, string paramName)
    {
        ArgumentOutOfRangeException error = Assert.Throws<ArgumentOutOfRangeException>(
            () => new StochasticRelativeStrengthIndex(rsiPeriod, rangePeriod));
        Assert.Equal(paramName, error.ParamName);
    }

    [Fact]
    public void Reset_clears_the_rsi_and_the_range()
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

        // A replay after reset reproduces the first run exactly.
        foreach (decimal close in new[] { 10m, 12m, 10m, 14m, 12m })
        {
            stochRsi.UpdateRaw(close);
        }

        Assert.True(stochRsi.IsInitialized);
        Assert.Equal(0m, stochRsi.Value);
    }

    [Fact]
    public void Bars_feed_the_close_like_the_rsi_it_wraps()
    {
        StochasticRelativeStrengthIndex fromBars = new(rsiPeriod: 2, rangePeriod: 3);
        StochasticRelativeStrengthIndex fromRaw = new(rsiPeriod: 2, rangePeriod: 3);

        foreach (decimal close in new[] { 10m, 12m, 10m, 14m, 12m, 13m })
        {
            fromBars.Update(Make.Bar(close + 1m, close - 1m, close));
            fromRaw.UpdateRaw(close);
            Assert.Equal(fromRaw.Value, fromBars.Value);
            Assert.Equal(fromRaw.IsInitialized, fromBars.IsInitialized);
        }
    }

    // Independent reference: Wilder RSI from the definition, then stochastic over the last
    // rangePeriod initialized readings. Shares no code with the class under test.
    private static decimal?[] ReferenceStochRsi(IReadOnlyList<decimal> closes, int rsiPeriod, int rangePeriod)
    {
        decimal?[] result = new decimal?[closes.Count];
        List<decimal> readings = [];
        decimal gainSum = 0m;
        decimal lossSum = 0m;

        for (int i = 1; i < closes.Count; i++)
        {
            decimal change = closes[i] - closes[i - 1];
            decimal gain = change > 0m ? change : 0m;
            decimal loss = change < 0m ? -change : 0m;

            if (i <= rsiPeriod)
            {
                gainSum += gain;
                lossSum += loss;
            }
            else
            {
                gainSum += gain - gainSum / rsiPeriod;
                lossSum += loss - lossSum / rsiPeriod;
            }

            if (i < rsiPeriod)
            {
                continue;
            }

            decimal rsi = lossSum == 0m ? 100m : gainSum / (gainSum + lossSum) * 100m;
            readings.Add(rsi);
            if (readings.Count < rangePeriod)
            {
                continue;
            }

            decimal[] window = readings.TakeLast(rangePeriod).ToArray();
            decimal range = window.Max() - window.Min();
            result[i] = range == 0m ? 50m : (rsi - window.Min()) / range * 100m;
        }

        return result;
    }
}
