using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Stoch RSI: place the current Wilder RSI reading inside the range of the last `rangePeriod` settled readings.
// Hand-derived, independently of the implementation, from Wilder's RSI = 100 * avgGain / (avgGain + avgLoss),
// with the first average seeded as the simple mean of the first N changes (so N + 1 prices settle it):
//
//   closes 10 12 10 14 12 13 -> changes +2 -2 +4 -2 +1, N = 2
//   after close 3: avgGain 1.0,  avgLoss 1.0                     -> RSI 50           (first settled reading)
//   after close 4: avgGain 2.5,  avgLoss 0.5                     -> RSI 100*2.5/3 = 250/3
//   after close 5: avgGain 1.25, avgLoss 1.25                    -> RSI 50
//   after close 6: avgGain 1.125, avgLoss 0.625                  -> RSI 100*1.125/1.75 = 450/7
//
//   close 5: window [50, 250/3, 50], current 50   -> (50 - 50) / (250/3 - 50) * 100 = 0
//   close 6: window [250/3, 50, 450/7]            -> (450/7 - 50) / (250/3 - 50) * 100 = (100/7)/(100/3)*100 = 300/7
public class StochasticRelativeStrengthIndexTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // RSI(2) ranked within a 3-reading window; the readings are derived in the class comment above.
        StochasticRelativeStrengthIndex stochRsi = new(2, 3);

        foreach (decimal close in new[] { 10m, 12m, 10m, 14m })
        {
            stochRsi.UpdateRaw(close);
            Assert.False(stochRsi.IsInitialized, $"prematurely initialized after {close}");
        }

        stochRsi.UpdateRaw(12m); // window [50, 250/3, 50], current 50 sits on the window minimum
        Assert.True(stochRsi.IsInitialized);
        Check.Close(0m, stochRsi.Value, because: "fifth close");

        stochRsi.UpdateRaw(13m); // window [250/3, 50, 450/7]
        Check.Close(300m / 7m, stochRsi.Value, because: "sixth close");
    }

    [Fact]
    public void It_needs_rsiPeriod_plus_rangePeriod_prices_to_have_a_window_of_settled_readings()
    {
        StochasticRelativeStrengthIndex stochRsi = new(2, 3);

        stochRsi.UpdateRaw(10m);
        stochRsi.UpdateRaw(12m);
        Assert.True(stochRsi.HasInputs); // the RSI accepts the price, the ranking has nothing settled yet
        Assert.False(stochRsi.IsInitialized);

        // The third price settles the RSI; two more readings are needed to fill a window of three.
        stochRsi.UpdateRaw(10m);
        Assert.False(stochRsi.IsInitialized);

        stochRsi.UpdateRaw(14m);
        Assert.False(stochRsi.IsInitialized);

        stochRsi.UpdateRaw(12m);
        Assert.True(stochRsi.IsInitialized);
    }

    [Fact]
    public void A_flat_RSI_range_reads_50_instead_of_dividing_by_zero()
    {
        // Strictly rising closes pin the RSI at 100: every settled reading tops the window,
        // so the range is flat and the placement is the neutral midpoint by convention.
        StochasticRelativeStrengthIndex stochRsi = new(2, 3);
        for (int i = 1; i <= 12; i++)
        {
            stochRsi.UpdateRaw(i);
        }

        Assert.True(stochRsi.IsInitialized);
        Check.Close(50m, stochRsi.Value, because: "every settled reading equals 100");
    }

    [Fact]
    public void A_reading_at_the_top_of_its_window_reads_100()
    {
        // Falls then rises: the last reading is the strict maximum of its window.
        StochasticRelativeStrengthIndex stochRsi = new(2, 3);
        foreach (decimal close in new[] { 10m, 8m, 6m, 5m, 9m })
        {
            stochRsi.UpdateRaw(close);
        }

        Check.Close(100m, stochRsi.Value);
    }

    [Fact]
    public void Every_value_stays_within_0_and_100_on_a_mixed_series()
    {
        decimal[] closes = Series.Closes;
        StochasticRelativeStrengthIndex stochRsi = new(3, 5);

        for (int i = 0; i < closes.Length; i++)
        {
            stochRsi.UpdateRaw(closes[i]);
            if (stochRsi.IsInitialized)
            {
                Assert.InRange(stochRsi.Value, 0m, 100m);
            }
        }

        Assert.True(stochRsi.IsInitialized, "the shared series is long enough to warm a 3/5 configuration up");
    }

    [Fact]
    public void Bars_contribute_their_close()
    {
        StochasticRelativeStrengthIndex fromBars = new(2, 3);
        StochasticRelativeStrengthIndex fromValues = new(2, 3);

        foreach (Ohlcv bar in Series.Bars.Take(10))
        {
            fromBars.Update(Make.Bar(bar));
            fromValues.UpdateRaw(bar.Close);
        }

        Assert.Equal(fromValues.IsInitialized, fromBars.IsInitialized);
        Assert.Equal(fromValues.Value, fromBars.Value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-14)]
    public void An_rsi_period_below_one_is_rejected(int rsiPeriod)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new StochasticRelativeStrengthIndex(rsiPeriod, 3));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public void A_range_period_below_one_is_rejected(int rangePeriod)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new StochasticRelativeStrengthIndex(2, rangePeriod));
    }

    [Fact]
    public void Reset_forgets_the_readings_so_a_replay_reproduces_the_first_run()
    {
        StochasticRelativeStrengthIndex stochRsi = new(2, 3);
        List<decimal> first = [];
        foreach (decimal close in new[] { 10m, 12m, 10m, 14m, 12m, 13m, 11m, 15m })
        {
            stochRsi.UpdateRaw(close);
            if (stochRsi.IsInitialized)
            {
                first.Add(stochRsi.Value);
            }
        }

        stochRsi.Reset();

        Assert.False(stochRsi.HasInputs);
        Assert.False(stochRsi.IsInitialized);
        Assert.Equal(0m, stochRsi.Value);

        List<decimal> second = [];
        foreach (decimal close in new[] { 10m, 12m, 10m, 14m, 12m, 13m, 11m, 15m })
        {
            stochRsi.UpdateRaw(close);
            if (stochRsi.IsInitialized)
            {
                second.Add(stochRsi.Value);
            }
        }

        Assert.Equal(first, second);
    }
}
