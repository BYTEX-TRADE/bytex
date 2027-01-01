using Bytex.Core.Model;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Stochastic RSI applies the stochastic formula to initialized Wilder RSI readings over a rolling range lookback.
// It is unsmoothed: 100 * (RSI - lowest RSI) / (highest RSI - lowest RSI), and a flat RSI range reads 50.
public class StochasticRelativeStrengthIndexTests
{
    [Fact]
    public void The_worked_example_gives_0_on_the_fifth_close_and_300_over_7_on_the_sixth()
    {
        // RSI(2) changes: +2, -2, +4, -2, +1 over closes 10, 12, 10, 14, 12, 13.
        // Seed: avgGain (2 + 0) / 2 = 1, avgLoss (0 + 2) / 2 = 1 -> RSI 50.
        // Then: avgGain (1 + 4) / 2 = 2.5, avgLoss (1 + 0) / 2 = 0.5 -> RSI 100 - 100 / 6 = 250/3.
        // Then: avgGain (2.5 + 0) / 2 = 1.25, avgLoss (0.5 + 2) / 2 = 1.25 -> RSI 50.
        // Range 3 at the fifth close: 50, 250/3, 50 -> (50 - 50) / (250/3 - 50) * 100 = 0.
        // Then: avgGain (1.25 + 1) / 2 = 1.125, avgLoss (1.25 + 0) / 2 = 0.625 -> RSI 100 * 1.125 / 1.75 = 450/7.
        // Range 3 at the sixth close: 250/3, 50, 450/7 -> (450/7 - 50) / (250/3 - 50) * 100 = 300/7.
        StochasticRelativeStrengthIndex srsi = new(rsiPeriod: 2, rangePeriod: 3);
        foreach (decimal close in new[] { 10m, 12m, 10m, 14m })
        {
            srsi.UpdateRaw(close);
            Assert.False(srsi.IsInitialized);
        }

        srsi.UpdateRaw(12m);
        Assert.True(srsi.IsInitialized);
        Assert.Equal(0m, srsi.Value);

        srsi.UpdateRaw(13m);
        Check.Close(300m / 7m, srsi.Value);
    }

    [Theory]
    [InlineData(2, 3)]
    [InlineData(5, 4)]
    [InlineData(14, 14)]
    public void Values_match_the_naive_reference_on_a_long_series(int rsiPeriod, int rangePeriod)
    {
        decimal[] closes = Series.Closes;
        decimal?[] want = Reference.StochRsi(closes, rsiPeriod, rangePeriod);
        StochasticRelativeStrengthIndex indicator = new(rsiPeriod, rangePeriod);

        for (int i = 0; i < closes.Length; i++)
        {
            indicator.UpdateRaw(closes[i]);
            Assert.Equal(want[i].HasValue, indicator.IsInitialized);
            if (want[i] is { } expected)
            {
                Check.Close(expected, indicator.Value, because: $"index {i}");
            }
        }
    }

    [Fact]
    public void It_needs_rsiPeriod_plus_rangePeriod_prices()
    {
        StochasticRelativeStrengthIndex srsi = new(rsiPeriod: 3, rangePeriod: 2);

        // Four prices give RSI(3) its first reading; a second reading is needed to fill the range of 2.
        for (int i = 0; i < 4; i++)
        {
            srsi.UpdateRaw(10m + i);
            Assert.True(srsi.HasInputs);
            Assert.False(srsi.IsInitialized);
            Assert.Equal(0m, srsi.Value);
        }

        srsi.UpdateRaw(14m);
        Assert.True(srsi.IsInitialized);
    }

    [Fact]
    public void A_flat_RSI_range_reads_50()
    {
        StochasticRelativeStrengthIndex srsi = new(rsiPeriod: 2, rangePeriod: 3);
        for (int i = 0; i < 6; i++)
        {
            srsi.UpdateRaw(77m);
        }

        Assert.True(srsi.IsInitialized);
        Assert.Equal(50m, srsi.Value);
    }

    [Fact]
    public void A_flat_RSI_range_at_100_also_reads_50()
    {
        StochasticRelativeStrengthIndex srsi = new(rsiPeriod: 3, rangePeriod: 2);
        for (int i = 1; i <= 10; i++)
        {
            srsi.UpdateRaw(i);
        }

        Assert.True(srsi.IsInitialized);
        Assert.Equal(50m, srsi.Value);
    }

    [Fact]
    public void Every_value_stays_within_0_and_100()
    {
        StochasticRelativeStrengthIndex srsi = new(rsiPeriod: 3, rangePeriod: 4);
        foreach (decimal close in Series.Closes)
        {
            srsi.UpdateRaw(close);
            Assert.InRange(srsi.Value, 0m, 100m);
            if (!srsi.IsInitialized)
            {
                Assert.Equal(0m, srsi.Value);
            }
        }
    }

    [Fact]
    public void Reset_clears_the_Rsi_the_range_and_the_value()
    {
        decimal[] closes = [10m, 12m, 10m, 14m, 12m, 13m];
        StochasticRelativeStrengthIndex srsi = new(rsiPeriod: 2, rangePeriod: 3);
        foreach (decimal close in closes)
        {
            srsi.UpdateRaw(close);
        }

        srsi.Reset();

        Assert.False(srsi.HasInputs);
        Assert.False(srsi.IsInitialized);
        Assert.Equal(0m, srsi.Value);

        foreach (decimal close in closes)
        {
            srsi.UpdateRaw(close);
        }

        Check.Close(300m / 7m, srsi.Value);
    }

    [Fact]
    public void Bars_contribute_their_close()
    {
        StochasticRelativeStrengthIndex fromBars = new(rsiPeriod: 3, rangePeriod: 2);
        StochasticRelativeStrengthIndex fromValues = new(rsiPeriod: 3, rangePeriod: 2);

        foreach (Ohlcv bar in Series.Bars.Take(12))
        {
            fromBars.Update(Make.Bar(bar));
            fromValues.UpdateRaw(bar.Close);
        }

        Assert.True(fromBars.IsInitialized);
        Assert.Equal(fromValues.Value, fromBars.Value);
    }

    [Fact]
    public void The_priceType_parameter_selects_the_quote_side()
    {
        decimal[] mids = [10m, 12m, 10m, 14m, 12m, 13m];
        StochasticRelativeStrengthIndex fromQuotes = new(rsiPeriod: 2, rangePeriod: 3, PriceType.Mid);
        StochasticRelativeStrengthIndex fromValues = new(rsiPeriod: 2, rangePeriod: 3);

        foreach (decimal mid in mids)
        {
            fromQuotes.Update(Make.Quote(bid: mid - 1m, ask: mid + 1m));
            fromValues.UpdateRaw(mid);
        }

        Assert.True(fromQuotes.IsInitialized);
        Assert.Equal(PriceType.Mid, fromQuotes.PriceType);
        Check.Close(fromValues.Value, fromQuotes.Value);
        Check.Close(300m / 7m, fromQuotes.Value);
    }

    [Theory]
    [InlineData(0, 3, "rsiPeriod")]
    [InlineData(-1, 3, "rsiPeriod")]
    [InlineData(2, 0, "rangePeriod")]
    [InlineData(2, -3, "rangePeriod")]
    public void A_period_below_one_is_rejected_under_its_own_name(int rsiPeriod, int rangePeriod, string paramName)
    {
        Assert.Equal(paramName, Assert.Throws<ArgumentOutOfRangeException>(() => new StochasticRelativeStrengthIndex(rsiPeriod, rangePeriod)).ParamName);
    }
}
