using Bytex.Core.Model;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Stochastic RSI: 100 * (RSI - lowest RSI) / (highest RSI - lowest RSI) over the last M readings, the current one
// included. A reading exists once Wilder's seed of N changes is complete, so the first value is on price N + M.
// It is the unsmoothed line: %K and %D, as charting packages draw them, are averages of it.
public class StochasticRsiTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // N = 2, M = 3. Changes +2 -2 +4 -2 +1; gain/loss averages by Wilder, avg = (avg + current) / 2:
        // price 3: 1, 1          -> RSI 50
        // price 4: 5/2, 1/2      -> RSI 250/3
        // price 5: 5/4, 5/4      -> RSI 50
        // price 6: 9/8, 5/8      -> RSI 450/7
        // price 5 closes the range {50, 250/3, 50} at its low; price 6 stands (450/7 - 50) / (250/3 - 50) = 3/7 up it.
        StochasticRsi stochRsi = new(2, 3);
        Feed(stochRsi, 10m, 12m, 10m, 14m);
        Assert.False(stochRsi.IsInitialized);

        stochRsi.UpdateRaw(12m);
        Assert.True(stochRsi.IsInitialized);
        Check.Close(0m, stochRsi.Value);

        stochRsi.UpdateRaw(13m);
        Check.Close(300m / 7m, stochRsi.Value);
    }

    [Theory]
    [InlineData(2, 3)]
    [InlineData(3, 14)]
    [InlineData(14, 3)]
    [InlineData(14, 14)]
    [InlineData(1, 5)]
    public void Values_match_the_naive_reference_on_a_long_series(int rsiPeriod, int rangePeriod)
    {
        decimal[] closes = Series.Closes;
        decimal?[] rsi = Reference.RsiWilder(closes, rsiPeriod);
        StochasticRsi stochRsi = new(rsiPeriod, rangePeriod);
        int compared = 0;

        for (int i = 0; i < closes.Length; i++)
        {
            stochRsi.UpdateRaw(closes[i]);
            decimal[] range = rsi.Take(i + 1).TakeLast(rangePeriod).Where(r => r.HasValue).Select(r => r!.Value).ToArray();
            Assert.Equal(range.Length == rangePeriod, stochRsi.IsInitialized);
            if (range.Length < rangePeriod)
            {
                Assert.Equal(0m, stochRsi.Value);
                continue;
            }

            decimal low = range.Min();
            decimal high = range.Max();
            Check.Close(high == low ? 50m : 100m * (range[^1] - low) / (high - low), stochRsi.Value, because: $"index {i}");
            compared++;
        }

        Assert.Equal(closes.Length - rsiPeriod - rangePeriod + 1, compared);
    }

    [Fact]
    public void An_RSI_without_its_seed_never_enters_the_range()
    {
        // N = 3, M = 2. After prices 10, 9 the unseeded RSI would read 0. Were it kept, it would be the low of a range
        // that filled two prices early. The seeded readings are 200/3 at price 4 and 800/9 at price 5.
        StochasticRsi stochRsi = new(3, 2);
        Feed(stochRsi, 10m, 9m, 10m, 11m);
        Assert.False(stochRsi.IsInitialized);
        Assert.Equal(0m, stochRsi.Value);

        stochRsi.UpdateRaw(15m);
        Assert.True(stochRsi.IsInitialized);
        Assert.Equal(100m, stochRsi.Value);
    }

    [Fact]
    public void An_extreme_that_leaves_the_range_stops_counting()
    {
        // N = 1 makes the RSI 100 after a rise, 0 after a fall. M = 2: once the fall is two readings old the range is flat.
        StochasticRsi stochRsi = new(1, 2);
        Feed(stochRsi, 10m, 9m, 10m);
        Assert.Equal(100m, stochRsi.Value);

        stochRsi.UpdateRaw(11m);
        Assert.Equal(50m, stochRsi.Value);

        stochRsi.UpdateRaw(10m);
        Assert.Equal(0m, stochRsi.Value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(-1)]
    public void A_flat_RSI_range_reads_50(int step)
    {
        // No move, only rises, only falls: the RSI is pinned at 100, 100 and 0, and has no range to stand in.
        StochasticRsi stochRsi = new(3, 4);
        for (int i = 0; i < 20; i++)
        {
            stochRsi.UpdateRaw(100m + (i * step));
            Assert.Equal(i >= 6 ? 50m : 0m, stochRsi.Value);
        }
    }

    [Fact]
    public void Every_value_stays_within_0_and_100_and_both_ends_are_reached()
    {
        StochasticRsi stochRsi = new(3, 5);
        List<decimal> values = [];
        foreach (decimal close in Series.Closes)
        {
            stochRsi.UpdateRaw(close);
            values.Add(stochRsi.Value);
        }

        Assert.All(values.Skip(7), v => Assert.InRange(v, 0m, 100m));
        Assert.Contains(0m, values.Skip(7));
        Assert.Contains(100m, values);
    }

    [Fact]
    public void Each_period_is_refused_under_its_own_name()
    {
        Assert.Equal("rsiPeriod", Assert.Throws<ArgumentOutOfRangeException>(() => new StochasticRsi(0, 14)).ParamName);
        Assert.Equal("rangePeriod", Assert.Throws<ArgumentOutOfRangeException>(() => new StochasticRsi(14, 0)).ParamName);
    }

    [Fact]
    public void Bars_contribute_their_close_and_quotes_the_side_that_was_asked_for()
    {
        StochasticRsi fromBars = new(3, 4);
        StochasticRsi fromQuotes = new(3, 4, PriceType.Bid);
        StochasticRsi fromValues = new(3, 4);

        foreach (Ohlcv bar in Series.Bars.Take(12))
        {
            fromBars.Update(Make.Bar(bar));
            fromQuotes.Update(Make.Quote(bid: bar.Close, ask: bar.Close + 5m));
            fromValues.UpdateRaw(bar.Close);
        }

        Assert.True(fromValues.IsInitialized);
        Assert.Equal(fromValues.Value, fromBars.Value);
        Assert.Equal(fromValues.Value, fromQuotes.Value);
    }

    [Fact]
    public void Reset_forgets_the_prices_and_the_range()
    {
        StochasticRsi stochRsi = new(2, 3);
        Feed(stochRsi, 100m, 90m, 95m, 70m, 80m, 85m);

        stochRsi.Reset();

        Assert.False(stochRsi.HasInputs);
        Assert.False(stochRsi.IsInitialized);
        Assert.Equal(0m, stochRsi.Value);

        Feed(stochRsi, 10m, 12m, 10m, 14m, 12m, 13m);
        Check.Close(300m / 7m, stochRsi.Value);
    }

    private static void Feed(StochasticRsi indicator, params decimal[] values)
    {
        foreach (decimal value in values)
        {
            indicator.UpdateRaw(value);
        }
    }
}
