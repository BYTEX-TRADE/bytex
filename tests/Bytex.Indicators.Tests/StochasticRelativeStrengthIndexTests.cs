using Bytex.Core.Model;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Stoch RSI = 100 * (RSI - lowest RSI) / (highest RSI - lowest RSI) over the last M initialized Wilder RSI readings.
// The first RSI needs N + 1 prices, so the first Stoch RSI needs N + M. A flat RSI range reads 50.
public class StochasticRelativeStrengthIndexTests
{
    // StockCharts closes, N = 14, M = 5. Computed outside this repository with Python's fractions.Fraction, so every
    // step is exact, and rounded once to 20 decimals at the end.
    private static readonly decimal[] ExactRationalValues =
    [
        0.86865859872807296706m,
        0m,
        43.34315596907367651171m,
        46.20841644527152334901m,
        0m,
        87.77306750895126456493m,
        0m,
    ];

    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // N = 2, M = 3, closes 10 12 10 14 12 13 -> changes +2 -2 +4 -2 +1.
        // Wilder averages (gain, loss) from the second change: (1, 1), (5/2, 1/2), (5/4, 5/4), (9/8, 5/8).
        // RSI = 100 * gain / (gain + loss):                     50,     250/3,      50,         450/7.
        // Fifth close: range 50..250/3, RSI at the low -> 0.
        // Sixth close: (450/7 - 50) / (250/3 - 50) * 100 = (100/7) / (100/3) * 100 = 300/7.
        StochasticRelativeStrengthIndex stochRsi = new(2, 3);
        foreach (decimal close in new[] { 10m, 12m, 10m, 14m })
        {
            stochRsi.UpdateRaw(close);
            Assert.False(stochRsi.IsInitialized);
            Assert.Equal(0m, stochRsi.Value);
        }

        stochRsi.UpdateRaw(12m);
        Assert.True(stochRsi.IsInitialized);
        Check.Close(0m, stochRsi.Value);

        stochRsi.UpdateRaw(13m);
        Check.Close(300m / 7m, stochRsi.Value);
    }

    [Fact]
    public void Values_match_exact_rational_arithmetic_on_published_closes()
    {
        StochasticRelativeStrengthIndex stochRsi = new(14, 5);
        List<decimal> actual = [];

        foreach (decimal close in Series.StockChartsCloses)
        {
            stochRsi.UpdateRaw(close);
            if (stochRsi.IsInitialized)
            {
                actual.Add(stochRsi.Value);
            }
        }

        Assert.Equal(ExactRationalValues.Length, actual.Count);
        for (int i = 0; i < actual.Count; i++)
        {
            Check.Close(ExactRationalValues[i], actual[i], because: $"value {i}");
        }
    }

    [Theory]
    [InlineData(2, 3)]
    [InlineData(5, 8)]
    [InlineData(8, 5)]
    [InlineData(14, 14)]
    public void Values_match_the_naive_reference_on_a_long_series(int rsiPeriod, int stochPeriod)
    {
        decimal[] closes = Series.Closes;
        decimal?[] rsi = Reference.RsiWilder(closes, rsiPeriod);
        StochasticRelativeStrengthIndex stochRsi = new(rsiPeriod, stochPeriod);

        for (int i = 0; i < closes.Length; i++)
        {
            stochRsi.UpdateRaw(closes[i]);
            Assert.Equal(i + 1 >= rsiPeriod + stochPeriod, stochRsi.IsInitialized);
            if (stochRsi.IsInitialized)
            {
                decimal[] range = rsi[(i - stochPeriod + 1)..(i + 1)].Select(v => v!.Value).ToArray();
                Check.Close(100m * (range[^1] - range.Min()) / (range.Max() - range.Min()), stochRsi.Value, because: $"index {i}");
            }
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(-1)]
    public void A_flat_RSI_range_reads_50(int step)
    {
        // Unchanged and rising prices hold the RSI at 100, falling prices at 0. Neither is an extreme of its own range.
        StochasticRelativeStrengthIndex stochRsi = new(3, 4);
        for (int i = 0; i < 12; i++)
        {
            stochRsi.UpdateRaw(100m + step * i);
        }

        Assert.True(stochRsi.IsInitialized);
        Assert.Equal(50m, stochRsi.Value);
    }

    [Fact]
    public void A_price_that_stops_moving_ends_at_exactly_50()
    {
        // The RSI rests strictly between 0 and 100 here, so a rounding tail in it would read as a range and give 0 or 100.
        StochasticRelativeStrengthIndex stochRsi = new(3, 4);
        foreach (decimal close in new[] { 10m, 11m, 10.3m, 11.7m, 11.1m, 11.4m })
        {
            stochRsi.UpdateRaw(close);
        }

        for (int i = 0; i < 4; i++)
        {
            stochRsi.UpdateRaw(11.4m);
        }

        Assert.Equal(50m, stochRsi.Value);
    }

    [Fact]
    public void With_a_range_of_one_reading_there_is_never_a_range()
    {
        StochasticRelativeStrengthIndex stochRsi = new(2, 1);
        foreach (decimal close in new[] { 10m, 12m, 10m, 14m, 12m })
        {
            stochRsi.UpdateRaw(close);
        }

        Assert.True(stochRsi.IsInitialized);
        Assert.Equal(50m, stochRsi.Value);
    }

    [Fact]
    public void Every_value_stays_within_0_and_100_and_reaches_both()
    {
        StochasticRelativeStrengthIndex stochRsi = new(3, 5);
        List<decimal> values = [];
        foreach (decimal close in Series.Closes)
        {
            stochRsi.UpdateRaw(close);
            Assert.InRange(stochRsi.Value, 0m, 100m);
            if (stochRsi.IsInitialized)
            {
                values.Add(stochRsi.Value);
            }
        }

        Assert.Contains(0m, values);
        Assert.Contains(100m, values);
    }

    [Fact]
    public void Each_period_is_refused_under_its_own_name()
    {
        Assert.Equal("rsiPeriod", Assert.Throws<ArgumentOutOfRangeException>(() => new StochasticRelativeStrengthIndex(0, 14)).ParamName);
        Assert.Equal("stochPeriod", Assert.Throws<ArgumentOutOfRangeException>(() => new StochasticRelativeStrengthIndex(14, 0)).ParamName);
    }

    [Fact]
    public void Bars_contribute_their_close_and_quotes_the_chosen_side()
    {
        StochasticRelativeStrengthIndex raw = new(3, 4);
        StochasticRelativeStrengthIndex bars = new(3, 4);
        StochasticRelativeStrengthIndex bids = new(3, 4, PriceType.Bid);

        foreach (Ohlcv bar in Series.Bars.Take(15))
        {
            raw.UpdateRaw(bar.Close);
            bars.Update(Make.Bar(bar));
            bids.Update(Make.Quote(bid: bar.Close, ask: bar.High + 1m));
            Assert.Equal(raw.Value, bars.Value);
            Assert.Equal(raw.Value, bids.Value);
        }

        Assert.True(raw.IsInitialized);
    }

    [Fact]
    public void Reset_forgets_the_RSI_and_its_range()
    {
        StochasticRelativeStrengthIndex stochRsi = new(2, 3);
        foreach (decimal close in new[] { 100m, 90m, 95m, 80m, 85m, 70m })
        {
            stochRsi.UpdateRaw(close);
        }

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
}
