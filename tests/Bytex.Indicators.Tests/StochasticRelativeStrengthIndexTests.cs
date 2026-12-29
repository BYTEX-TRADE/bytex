using Bytex.Core.Indicators;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Stochastic RSI: 100 * (RSI - lowest RSI) / (highest RSI - lowest RSI) over the last M Wilder RSI readings, unsmoothed.
// The first RSI needs N + 1 prices and the range needs M readings, so the first value is on price N + M.
// A flat range reads 50.
public class StochasticRelativeStrengthIndexTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // N = 2, M = 3, prices 10 12 10 14 12 13 13 13 -> changes +2 -2 +4 -2 +1 0 0
        //   price 3: avgGain 1,     avgLoss 1     -> RSI 50
        //   price 4: avgGain 2.5,   avgLoss 0.5   -> RSI 250/3
        //   price 5: avgGain 1.25,  avgLoss 1.25  -> RSI 50      range 50 .. 250/3    -> 0
        //   price 6: avgGain 1.125, avgLoss 0.625 -> RSI 450/7   (100/7) / (100/3)    -> 300/7
        //   price 7: both averages halve          -> RSI 450/7   250/3 has left       -> 100
        //   price 8: both averages halve          -> RSI 450/7   three equal readings -> 50
        StochasticRelativeStrengthIndex stochRsi = new(rsiPeriod: 2, rangePeriod: 3);
        foreach (decimal price in new[] { 10m, 12m, 10m, 14m })
        {
            stochRsi.UpdateRaw(price);
            Assert.False(stochRsi.IsInitialized);
            Assert.Equal(0m, stochRsi.Value);
        }

        stochRsi.UpdateRaw(12m);
        Assert.True(stochRsi.IsInitialized);
        Assert.Equal(0m, stochRsi.Value);

        stochRsi.UpdateRaw(13m);
        Check.Close(300m / 7m, stochRsi.Value);

        stochRsi.UpdateRaw(13m);
        Assert.Equal(100m, stochRsi.Value);

        stochRsi.UpdateRaw(13m);
        Assert.Equal(50m, stochRsi.Value);
    }

    [Fact]
    public void Default_periods_match_values_computed_with_exact_fractions()
    {
        // Wilder's definition evaluated outside the engine on Series.Closes in rational arithmetic, rounded once at the end.
        decimal[] expected =
        [
            14.66286724757424770600m, 23.54523060703360503585m, 50.28983944797684612494m, 63.07714278309430385900m,
            61.58366055470234606712m, 79.70411740579274296581m, 84.09993295641086589536m, 100m, 100m, 100m, 100m,
            86.67797656282600933644m, 100m,
        ];
        StochasticRelativeStrengthIndex stochRsi = new();
        List<decimal> actual = [];

        foreach (decimal close in Series.Closes)
        {
            stochRsi.UpdateRaw(close);
            if (stochRsi.IsInitialized)
            {
                actual.Add(stochRsi.Value);
            }
        }

        Assert.Equal(expected.Length, actual.Count);
        for (int i = 0; i < expected.Length; i++)
        {
            Check.Close(expected[i], actual[i], because: $"value {i}");
        }
    }

    [Theory]
    [InlineData(2, 3)]
    [InlineData(5, 8)]
    [InlineData(8, 5)]
    [InlineData(14, 3)]
    [InlineData(3, 14)]
    public void Values_match_the_naive_reference_on_a_long_series(int rsiPeriod, int rangePeriod)
    {
        decimal[] closes = Series.Closes;
        decimal?[] want = Reference.StochasticRsi(closes, rsiPeriod, rangePeriod);
        StochasticRelativeStrengthIndex stochRsi = new(rsiPeriod, rangePeriod);

        for (int i = 0; i < closes.Length; i++)
        {
            stochRsi.UpdateRaw(closes[i]);
            Assert.Equal(want[i].HasValue, stochRsi.IsInitialized);
            Assert.InRange(stochRsi.Value, 0m, 100m);
            if (want[i] is { } expected)
            {
                Check.Close(expected, stochRsi.Value, because: $"index {i}");
            }
        }
    }

    [Theory]
    [InlineData(1)]  // RSI pinned at 100
    [InlineData(-1)] // RSI pinned at 0
    [InlineData(0)]  // no movement at all
    public void An_RSI_that_does_not_move_reads_50(int step)
    {
        StochasticRelativeStrengthIndex stochRsi = new(4, 3);
        for (int i = 0; i < 20; i++)
        {
            stochRsi.UpdateRaw(100m + step * i);
            Assert.Equal(i >= 6, stochRsi.IsInitialized);
        }

        Assert.Equal(50m, stochRsi.Value);
    }

    [Fact]
    public void A_range_of_one_reading_is_always_flat()
    {
        StochasticRelativeStrengthIndex stochRsi = new(2, 1);
        foreach (decimal close in Series.Closes)
        {
            stochRsi.UpdateRaw(close);
            Assert.Equal(stochRsi.IsInitialized ? 50m : 0m, stochRsi.Value);
        }

        Assert.True(stochRsi.IsInitialized);
    }

    [Fact]
    public void Bars_contribute_their_close()
    {
        StochasticRelativeStrengthIndex fromBars = new(3, 4);
        StochasticRelativeStrengthIndex fromValues = new(3, 4);

        foreach (Ohlcv bar in Series.Bars.Take(12))
        {
            fromBars.Update(Make.Bar(bar));
            fromValues.UpdateRaw(bar.Close);
            Assert.Equal(fromValues.Value, fromBars.Value);
        }

        Assert.True(fromBars.IsInitialized);
        Assert.NotEqual(0m, fromBars.Value);
    }

    [Fact]
    public void Quotes_contribute_the_configured_side()
    {
        // The bid walks through the hand-computed prices and the ask mirrors it, so the mid never moves and reads 50.
        StochasticRelativeStrengthIndex bidSide = new(2, 3, PriceType.Bid);
        StochasticRelativeStrengthIndex mid = new(2, 3);
        IIndicator configured = new BuiltinIndicatorFactory().Create(
            "STOCHRSI", new Dictionary<string, string> { ["period"] = "2", ["range"] = "3", ["priceType"] = "bid" });
        foreach (decimal bid in new[] { 10m, 12m, 10m, 14m, 12m, 13m })
        {
            QuoteTick quote = Make.Quote(bid, ask: 40m - bid);
            bidSide.Update(quote);
            mid.Update(quote);
            configured.Update(quote);
        }

        Check.Close(300m / 7m, bidSide.Value);
        Assert.Equal(50m, mid.Value);
        Assert.Equal(bidSide.Value, Assert.IsType<StochasticRelativeStrengthIndex>(configured).Value);
    }

    [Fact]
    public void Reset_forgets_the_RSI_and_its_range()
    {
        StochasticRelativeStrengthIndex stochRsi = new(2, 3);
        foreach (decimal price in new[] { 100m, 90m, 95m, 70m, 80m, 60m })
        {
            stochRsi.UpdateRaw(price);
        }

        stochRsi.Reset();

        Assert.False(stochRsi.HasInputs);
        Assert.False(stochRsi.IsInitialized);
        Assert.Equal(0m, stochRsi.Value);

        foreach (decimal price in new[] { 10m, 12m, 10m, 14m })
        {
            stochRsi.UpdateRaw(price);
            Assert.True(stochRsi.HasInputs);
            Assert.False(stochRsi.IsInitialized);
        }

        stochRsi.UpdateRaw(12m);
        Assert.Equal(0m, stochRsi.Value);
        stochRsi.UpdateRaw(13m);
        Check.Close(300m / 7m, stochRsi.Value);
    }

    [Fact]
    public void Each_period_is_refused_under_its_own_name()
    {
        Assert.Equal("rsiPeriod", Assert.Throws<ArgumentOutOfRangeException>(() => new StochasticRelativeStrengthIndex(0, 14)).ParamName);
        Assert.Equal("rangePeriod", Assert.Throws<ArgumentOutOfRangeException>(() => new StochasticRelativeStrengthIndex(14, 0)).ParamName);
        Assert.Equal("rangePeriod", Assert.Throws<ArgumentOutOfRangeException>(() => new StochasticRelativeStrengthIndex(14, -3)).ParamName);
    }
}
