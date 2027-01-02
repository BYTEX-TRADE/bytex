using Bytex.Core.Model;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Chande & Kroll (1994) Stochastic RSI:
//   StochRSI_t = (RSI_t - min(RSI_{t-M+1..t})) / (max(RSI_{t-M+1..t}) - min(RSI_{t-M+1..t})) * 100
// computed strictly over initialized Wilder RSI readings (which begin after N price changes, i.e., N + 1 prices).
// Consequently, M initialized RSI readings require N + M prices, and a zero RSI range (max == min) reads 50.
public class StochasticRsiTests
{
    [Fact]
    public void Values_match_the_independently_derived_worked_example()
    {
        // Specification benchmark: RSI period N = 2, range lookback M = 3, closes = 10, 12, 10, 14, 12, 13.
        // Independent hand derivation of Wilder gains, losses, and RSI:
        //   c0 = 10 -> seed price (no change yet)
        //   c1 = 12 (change +2) -> 1st change (< N=2, uninitialized)
        //   c2 = 10 (change -2) -> 2nd change: avgGain = (2 + 0)/2 = 1.0, avgLoss = (0 + 2)/2 = 1.0
        //                          RSI_2 = 100 * 1 / (1 + 1) = 50               [1st initialized RSI]
        //   c3 = 14 (change +4) -> avgGain = (1.0 * 1 + 4)/2 = 2.5, avgLoss = (1.0 * 1 + 0)/2 = 0.5
        //                          RSI_3 = 100 * 2.5 / (2.5 + 0.5) = 250 / 3    [2nd initialized RSI]
        //   c4 = 12 (change -2) -> avgGain = (2.5 * 1 + 0)/2 = 1.25, avgLoss = (0.5 * 1 + 2)/2 = 1.25
        //                          RSI_4 = 100 * 1.25 / (1.25 + 1.25) = 50      [3rd initialized RSI -> window full!]
        //                          window = [50, 250/3, 50]: min = 50, max = 250/3, range = 100/3
        //                          StochRSI_4 = (50 - 50) / (100/3) * 100 = 0
        //   c5 = 13 (change +1) -> avgGain = (1.25 * 1 + 1)/2 = 1.125, avgLoss = (1.25 * 1 + 0)/2 = 0.625
        //                          RSI_5 = 100 * 1.125 / (1.125 + 0.625) = 112.5 / 1.75 = 450 / 7
        //                          window = [250/3, 50, 450/7]: min = 50, max = 250/3, range = 100/3
        //                          StochRSI_5 = (450/7 - 50) / (100/3) * 100 = (100/7) / (100/3) * 100 = 300 / 7
        StochasticRsi indicator = new(rsiPeriod: 2, stochPeriod: 3);
        decimal[] closes = [10m, 12m, 10m, 14m, 12m, 13m];

        for (int i = 0; i < 4; i++)
        {
            indicator.UpdateRaw(closes[i]);
            Assert.True(indicator.HasInputs);
            Assert.False(indicator.IsInitialized);
            Assert.Equal(0m, indicator.Value);
        }

        indicator.UpdateRaw(closes[4]);
        Assert.True(indicator.IsInitialized);
        Check.Close(0m, indicator.Value);

        indicator.UpdateRaw(closes[5]);
        Assert.True(indicator.IsInitialized);
        Check.Close(300m / 7m, indicator.Value);
    }

    [Theory]
    [InlineData(2, 3)]
    [InlineData(5, 5)]
    [InlineData(14, 14)]
    [InlineData(14, 7)]
    [InlineData(7, 14)]
    public void Values_match_an_independent_naive_reference_across_a_long_series(int rsiPeriod, int stochPeriod)
    {
        decimal[] closes = Series.Closes;
        decimal?[] expectedSeries = NaiveStochasticRsi(closes, rsiPeriod, stochPeriod);
        StochasticRsi indicator = new(rsiPeriod, stochPeriod);

        for (int i = 0; i < closes.Length; i++)
        {
            indicator.UpdateRaw(closes[i]);
            Assert.Equal(expectedSeries[i].HasValue, indicator.IsInitialized);
            if (expectedSeries[i] is { } expected)
            {
                Check.Close(expected, indicator.Value, because: $"index {i}");
                Assert.InRange(indicator.Value, 0m, 100m);
            }
        }
    }

    [Fact]
    public void Warmup_requires_rsi_period_plus_stoch_period_prices()
    {
        StochasticRsi indicator = new(rsiPeriod: 4, stochPeriod: 3);
        Assert.False(indicator.HasInputs);
        Assert.False(indicator.IsInitialized);

        // 4 + 3 = 7 prices required; after 6 prices only 2 initialized RSI readings exist.
        for (int i = 1; i <= 6; i++)
        {
            indicator.UpdateRaw(10m + (i % 2 == 0 ? i : -i));
            Assert.True(indicator.HasInputs);
            Assert.False(indicator.IsInitialized);
        }

        indicator.UpdateRaw(25m);
        Assert.True(indicator.IsInitialized);
    }

    [Fact]
    public void Flat_rsi_window_returns_neutral_50_without_dividing_by_zero()
    {
        // Both a completely flat price series (RSI = 50 throughout) and a monotonically rising series
        // (RSI = 100 throughout) yield an identical min and max RSI across the rolling window -> 50.
        StochasticRsi flatPrices = new(rsiPeriod: 3, stochPeriod: 4);
        for (int i = 0; i < 12; i++)
        {
            flatPrices.UpdateRaw(42m);
        }

        Assert.True(flatPrices.IsInitialized);
        Assert.Equal(50m, flatPrices.Value);

        StochasticRsi monotonicUp = new(rsiPeriod: 3, stochPeriod: 4);
        for (int i = 1; i <= 12; i++)
        {
            monotonicUp.UpdateRaw(i * 10m);
        }

        Assert.True(monotonicUp.IsInitialized);
        Assert.Equal(50m, monotonicUp.Value);
    }

    [Fact]
    public void Stoch_period_of_one_always_has_zero_range_and_reads_50_once_rsi_initializes()
    {
        StochasticRsi indicator = new(rsiPeriod: 2, stochPeriod: 1);
        indicator.UpdateRaw(10m);
        indicator.UpdateRaw(12m);
        Assert.False(indicator.IsInitialized);

        indicator.UpdateRaw(11m);
        Assert.True(indicator.IsInitialized);
        Assert.Equal(50m, indicator.Value);
    }

    [Fact]
    public void New_highest_rsi_reads_100_and_new_lowest_rsi_reads_0()
    {
        // RSI(2), window 3:
        // prices 10, 11, 10 -> RSI_2 = 50
        // price 12 -> RSI_3 = 83.33..
        // price 15 -> RSI_4 > 83.33.. -> new high in [50, 83.33.., RSI_4] -> StochRSI = 100
        // price 8  -> sharp drop -> new low in [83.33.., RSI_4, RSI_5] -> StochRSI = 0
        StochasticRsi indicator = new(rsiPeriod: 2, stochPeriod: 3);
        indicator.UpdateRaw(10m);
        indicator.UpdateRaw(11m);
        indicator.UpdateRaw(10m);
        indicator.UpdateRaw(12m);
        indicator.UpdateRaw(15m);

        Assert.True(indicator.IsInitialized);
        Check.Close(100m, indicator.Value);

        indicator.UpdateRaw(8m);
        Check.Close(0m, indicator.Value);
    }

    [Fact]
    public void Bars_and_quote_price_types_feed_the_expected_series()
    {
        StochasticRsi fromBars = new(3, 4);
        StochasticRsi fromCloses = new(3, 4);

        foreach (Ohlcv bar in Series.Bars.Take(15))
        {
            fromBars.Update(Make.Bar(bar));
            fromCloses.UpdateRaw(bar.Close);
        }

        Assert.True(fromBars.IsInitialized);
        Assert.Equal(fromCloses.Value, fromBars.Value);

        BuiltinIndicatorFactory factory = new();
        StochasticRsi askStoch = Assert.IsType<StochasticRsi>(
            factory.Create("STOCHRSI", new Dictionary<string, string>
            {
                ["rsiPeriod"] = "2",
                ["stochPeriod"] = "2",
                ["priceType"] = "Ask",
            }));
        Assert.Equal(PriceType.Ask, askStoch.PriceType);
        askStoch.Update(Make.Quote(bid: 99m, ask: 100m));
        askStoch.Update(Make.Quote(bid: 99m, ask: 102m));
        askStoch.Update(Make.Quote(bid: 99m, ask: 101m));
        askStoch.Update(Make.Quote(bid: 99m, ask: 104m));
        Assert.True(askStoch.IsInitialized);
        Check.Close(100m, askStoch.Value);
    }

    [Fact]
    public void Reset_clears_state_and_reproduces_identical_outputs()
    {
        StochasticRsi indicator = new(2, 3);
        decimal[] closes = [10m, 12m, 10m, 14m, 12m, 13m];
        foreach (decimal c in closes)
        {
            indicator.UpdateRaw(c);
        }

        decimal firstRunSixth = indicator.Value;
        indicator.Reset();

        Assert.False(indicator.HasInputs);
        Assert.False(indicator.IsInitialized);
        Assert.Equal(0m, indicator.Value);

        foreach (decimal c in closes)
        {
            indicator.UpdateRaw(c);
        }

        Assert.True(indicator.IsInitialized);
        Assert.Equal(firstRunSixth, indicator.Value);
    }

    [Theory]
    [InlineData(0, 14)]
    [InlineData(-3, 14)]
    [InlineData(14, 0)]
    [InlineData(14, -5)]
    public void Periods_below_one_are_rejected(int rsiPeriod, int stochPeriod)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new StochasticRsi(rsiPeriod, stochPeriod));
    }

    private static decimal?[] NaiveStochasticRsi(IReadOnlyList<decimal> prices, int rsiPeriod, int stochPeriod)
    {
        decimal?[] rsi = Reference.RsiWilder(prices, rsiPeriod);
        decimal?[] output = new decimal?[prices.Count];
        List<decimal> initializedRsi = [];
        List<int> initializedIndices = [];

        for (int i = 0; i < rsi.Length; i++)
        {
            if (rsi[i] is { } r)
            {
                initializedRsi.Add(r);
                initializedIndices.Add(i);
            }
        }

        for (int k = stochPeriod - 1; k < initializedRsi.Count; k++)
        {
            decimal lowest = decimal.MaxValue;
            decimal highest = decimal.MinValue;
            for (int j = k - stochPeriod + 1; j <= k; j++)
            {
                lowest = Math.Min(lowest, initializedRsi[j]);
                highest = Math.Max(highest, initializedRsi[j]);
            }

            decimal current = initializedRsi[k];
            output[initializedIndices[k]] = highest == lowest ? 50m : (current - lowest) / (highest - lowest) * 100m;
        }

        return output;
    }
}
