using Bytex.Core.Model;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Unsmoothed Stochastic RSI: applies (RSI - min(RSI)) / (max(RSI) - min(RSI)) * 100
// over initialized Wilder RSI readings. A flat RSI window (max == min) reads 50.
public class StochasticRsiTests
{
    [Fact]
    public void Values_match_hand_computed_wilder_rsi_table()
    {
        // rsiPeriod = 2, stochPeriod = 3, closes = 10, 12, 10, 14, 12, 13
        // Changes: +2, -2, +4, -2, +1
        // Bar 1 (10): seed price only -> RSI uninitialized
        // Bar 2 (12): change +2 -> RSI count=1 < 2 -> uninitialized
        // Bar 3 (10): change -2 -> avgGain = (2+0)/2 = 1, avgLoss = (0+2)/2 = 1 -> RSI = 50 (window: [50])
        // Bar 4 (14): change +4 -> avgGain = (1*1+4)/2 = 2.5, avgLoss = (1*1+0)/2 = 0.5 -> RSI = 250/3 (window: [50, 250/3])
        // Bar 5 (12): change -2 -> avgGain = (2.5+0)/2 = 1.25, avgLoss = (0.5+2)/2 = 1.25 -> RSI = 50 (window: [50, 250/3, 50])
        //   -> min = 50, max = 250/3, StochRSI = (50 - 50) / (250/3 - 50) * 100 = 0
        // Bar 6 (13): change +1 -> avgGain = (1.25+1)/2 = 1.125, avgLoss = (1.25+0)/2 = 0.625 -> RSI = 1.125/1.75*100 = 450/7
        //   -> window: [250/3, 50, 450/7], min = 50, max = 250/3, range = 100/3
        //   -> StochRSI = (450/7 - 50) / (100/3) * 100 = (100/7) / (100/3) * 100 = 300/7 (~42.857143)
        StochasticRsi stochRsi = new(rsiPeriod: 2, stochPeriod: 3);

        decimal[] closes = [10m, 12m, 10m, 14m, 12m, 13m];

        for (int i = 0; i < 4; i++)
        {
            stochRsi.UpdateRaw(closes[i]);
            Assert.True(stochRsi.HasInputs);
            Assert.False(stochRsi.IsInitialized, $"bar {i + 1}");
            Assert.Equal(0m, stochRsi.Value);
        }

        stochRsi.UpdateRaw(closes[4]);
        Assert.True(stochRsi.IsInitialized);
        Check.Close(0m, stochRsi.Value);

        stochRsi.UpdateRaw(closes[5]);
        Assert.True(stochRsi.IsInitialized);
        Check.Close(300m / 7m, stochRsi.Value);
    }

    [Theory]
    [InlineData(2, 3)]
    [InlineData(5, 5)]
    [InlineData(7, 10)]
    [InlineData(14, 14)]
    [InlineData(14, 1)]
    public void Values_match_naive_reference_on_long_series(int rsiPeriod, int stochPeriod)
    {
        decimal[] closes = Series.Closes;
        decimal?[] want = Reference.StochasticRsi(closes, rsiPeriod, stochPeriod);
        StochasticRsi stochRsi = new(rsiPeriod, stochPeriod);

        for (int i = 0; i < closes.Length; i++)
        {
            stochRsi.UpdateRaw(closes[i]);
            Assert.Equal(want[i].HasValue, stochRsi.IsInitialized);
            if (want[i] is { } expected)
            {
                Check.Close(expected, stochRsi.Value, because: $"index {i} ({rsiPeriod},{stochPeriod})");
            }
            else
            {
                Assert.Equal(0m, stochRsi.Value);
            }
        }
    }

    [Fact]
    public void Warmup_requires_rsiPeriod_plus_stochPeriod_inputs()
    {
        StochasticRsi stochRsi = new(rsiPeriod: 4, stochPeriod: 3);
        Assert.False(stochRsi.HasInputs);
        Assert.False(stochRsi.IsInitialized);

        // 4 + 3 = 7 inputs required (RSI initializes on input 5; window fills on inputs 5, 6, 7).
        for (int i = 0; i < 6; i++)
        {
            stochRsi.UpdateRaw(Series.Closes[i]);
            Assert.False(stochRsi.IsInitialized);
        }

        stochRsi.UpdateRaw(Series.Closes[6]);
        Assert.True(stochRsi.IsInitialized);
    }

    [Fact]
    public void A_flat_rsi_range_reads_fifty_for_monotonic_and_constant_series()
    {
        // Strictly rising -> RSI is constant 100 -> flat RSI range -> 50.
        StochasticRsi rising = new(3, 4);
        for (int i = 1; i <= 15; i++)
        {
            rising.UpdateRaw(i);
        }

        Assert.True(rising.IsInitialized);
        Assert.Equal(50m, rising.Value);

        // Strictly falling -> RSI is constant 0 -> flat RSI range -> 50.
        StochasticRsi falling = new(3, 4);
        for (int i = 20; i >= 1; i--)
        {
            falling.UpdateRaw(i);
        }

        Assert.True(falling.IsInitialized);
        Assert.Equal(50m, falling.Value);

        // Constant prices -> RSI is constant 100 -> flat RSI range -> 50.
        StochasticRsi flat = new(3, 4);
        for (int i = 0; i < 15; i++)
        {
            flat.UpdateRaw(42m);
        }

        Assert.True(flat.IsInitialized);
        Assert.Equal(50m, flat.Value);
    }

    [Fact]
    public void Stoch_period_of_one_always_has_flat_range_and_reads_fifty()
    {
        StochasticRsi stochRsi = new(rsiPeriod: 3, stochPeriod: 1);
        foreach (decimal close in Series.Closes.Take(15))
        {
            stochRsi.UpdateRaw(close);
            if (stochRsi.IsInitialized)
            {
                Assert.Equal(50m, stochRsi.Value);
            }
        }

        Assert.True(stochRsi.IsInitialized);
    }

    [Fact]
    public void Every_value_stays_within_zero_and_hundred()
    {
        StochasticRsi stochRsi = new(3, 5);
        foreach (decimal close in Series.Closes)
        {
            stochRsi.UpdateRaw(close);
            Assert.InRange(stochRsi.Value, 0m, 100m);
        }
    }

    [Fact]
    public void Periods_below_one_are_rejected_under_their_own_parameter_names()
    {
        Assert.Equal("rsiPeriod", Assert.Throws<ArgumentOutOfRangeException>(() => new StochasticRsi(0, 14)).ParamName);
        Assert.Equal("rsiPeriod", Assert.Throws<ArgumentOutOfRangeException>(() => new StochasticRsi(-5, 14)).ParamName);
        Assert.Equal("stochPeriod", Assert.Throws<ArgumentOutOfRangeException>(() => new StochasticRsi(14, 0)).ParamName);
        Assert.Equal("stochPeriod", Assert.Throws<ArgumentOutOfRangeException>(() => new StochasticRsi(14, -3)).ParamName);
    }

    [Fact]
    public void Bars_and_quotes_honor_price_type()
    {
        StochasticRsi fromBars = new(2, 3);
        StochasticRsi fromCloses = new(2, 3);

        foreach (Ohlcv bar in Series.Bars.Take(15))
        {
            fromBars.Update(Make.Bar(bar));
            fromCloses.UpdateRaw(bar.Close);
        }

        Assert.Equal(fromCloses.Value, fromBars.Value);

        StochasticRsi fromBidQuotes = new(2, 3, PriceType.Bid);
        StochasticRsi fromRaw = new(2, 3);
        foreach (decimal px in new[] { 10m, 12m, 10m, 14m, 12m, 13m })
        {
            fromBidQuotes.Update(Make.Quote(bid: px, ask: px + 5m));
            fromRaw.UpdateRaw(px);
        }

        Assert.Equal(fromRaw.Value, fromBidQuotes.Value);
        Check.Close(300m / 7m, fromBidQuotes.Value);
    }

    [Fact]
    public void Reset_clears_inner_rsi_and_rolling_window()
    {
        StochasticRsi stochRsi = new(2, 3);
        foreach (decimal v in new[] { 100m, 90m, 80m, 70m, 60m, 50m })
        {
            stochRsi.UpdateRaw(v);
        }

        Assert.True(stochRsi.IsInitialized);

        stochRsi.Reset();

        Assert.False(stochRsi.HasInputs);
        Assert.False(stochRsi.IsInitialized);
        Assert.Equal(0m, stochRsi.Value);

        foreach (decimal v in new[] { 10m, 12m, 10m, 14m, 12m, 13m })
        {
            stochRsi.UpdateRaw(v);
        }

        Assert.True(stochRsi.IsInitialized);
        Check.Close(300m / 7m, stochRsi.Value);
    }
}
