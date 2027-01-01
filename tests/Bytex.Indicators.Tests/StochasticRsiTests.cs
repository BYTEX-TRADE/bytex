using Bytex.Core.Indicators;
using Bytex.Core.Model;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Unsmoothed Stochastic RSI: applies the stochastic calculation (RSI - min(RSI)) / (max(RSI) - min(RSI)) * 100
// over the last stochPeriod initialized Wilder RSI readings.
// Warm-up requires rsiPeriod + 1 prices for the first initialized RSI, plus stochPeriod - 1 additional bars
// to fill the rolling range window, so IsInitialized becomes true on bar rsiPeriod + stochPeriod.
// When the RSI window is flat (highest == lowest), the oscillator reports the neutral midpoint 50.
public class StochasticRsiTests
{
    private static decimal?[] NaiveStochasticRsi(IReadOnlyList<decimal> closes, int rsiPeriod, int stochPeriod)
    {
        // Compute Wilder RSI completely independently from the engine implementation.
        decimal?[] rsi = new decimal?[closes.Count];
        decimal avgGain = 0m;
        decimal avgLoss = 0m;

        for (int i = 1; i < closes.Count; i++)
        {
            decimal change = closes[i] - closes[i - 1];
            decimal gain = change > 0m ? change : 0m;
            decimal loss = change < 0m ? -change : 0m;

            if (i < rsiPeriod)
            {
                avgGain += gain;
                avgLoss += loss;
                continue;
            }

            if (i == rsiPeriod)
            {
                avgGain = (avgGain + gain) / rsiPeriod;
                avgLoss = (avgLoss + loss) / rsiPeriod;
            }
            else
            {
                avgGain = (avgGain * (rsiPeriod - 1) + gain) / rsiPeriod;
                avgLoss = (avgLoss * (rsiPeriod - 1) + loss) / rsiPeriod;
            }

            if (avgGain == 0m && avgLoss == 0m)
            {
                rsi[i] = 50m;
            }
            else if (avgLoss == 0m)
            {
                rsi[i] = 100m;
            }
            else
            {
                decimal rs = avgGain / avgLoss;
                rsi[i] = 100m - 100m / (1m + rs);
            }
        }

        // Apply the stochastic formula over rolling windows of initialized RSI readings.
        decimal?[] stochRsi = new decimal?[closes.Count];
        List<decimal> initializedRsi = [];

        for (int i = 0; i < closes.Count; i++)
        {
            if (rsi[i] is not { } currentRsi)
            {
                continue;
            }

            initializedRsi.Add(currentRsi);
            if (initializedRsi.Count < stochPeriod)
            {
                continue;
            }

            int start = initializedRsi.Count - stochPeriod;
            decimal lowest = currentRsi;
            decimal highest = currentRsi;
            for (int j = start; j < initializedRsi.Count; j++)
            {
                if (initializedRsi[j] < lowest)
                {
                    lowest = initializedRsi[j];
                }

                if (initializedRsi[j] > highest)
                {
                    highest = initializedRsi[j];
                }
            }

            decimal range = highest - lowest;
            stochRsi[i] = range == 0m ? 50m : (currentRsi - lowest) / range * 100m;
        }

        return stochRsi;
    }

    [Fact]
    public void Values_match_the_hand_computed_Wilder_example()
    {
        // RSI period = 2, range lookback = 3, closes = [10, 12, 10, 14, 12, 13]
        // Changes:
        //   bar 2 (12): +2 -> gain=2, loss=0 (warming RSI)
        //   bar 3 (10): -2 -> gain=0, loss=2 -> seed avgGain=(2+0)/2=1, avgLoss=(0+2)/2=1 -> RSI_1 = 50
        //   bar 4 (14): +4 -> avgGain=(1*1+4)/2=2.5, avgLoss=(1*1+0)/2=0.5 -> RS=5 -> RSI_2 = 250/3
        //   bar 5 (12): -2 -> avgGain=(2.5*1+0)/2=1.25, avgLoss=(0.5*1+2)/2=1.25 -> RS=1 -> RSI_3 = 50
        //     RSI window = [50, 250/3, 50], min=50, max=250/3, range=100/3 -> StochRSI = (50 - 50)/(100/3)*100 = 0
        //   bar 6 (13): +1 -> avgGain=(1.25*1+1)/2=1.125, avgLoss=(1.25*1+0)/2=0.625 -> RS=9/5 -> RSI_4 = 450/7
        //     RSI window = [250/3, 50, 450/7], min=50, max=250/3, range=100/3 -> StochRSI = (450/7 - 50)/(100/3)*100 = 300/7
        decimal[] closes = [10m, 12m, 10m, 14m, 12m, 13m];
        StochasticRsi indicator = new(rsiPeriod: 2, stochPeriod: 3);

        for (int i = 0; i < 4; i++)
        {
            indicator.UpdateRaw(closes[i]);
            Assert.True(indicator.HasInputs);
            Assert.False(indicator.IsInitialized);
        }

        indicator.UpdateRaw(closes[4]);
        Assert.True(indicator.IsInitialized);
        Check.Close(0m, indicator.Value);

        indicator.UpdateRaw(closes[5]);
        Assert.True(indicator.IsInitialized);
        Check.Close(300m / 7m, indicator.Value, 1e-12m);
    }

    [Theory]
    [InlineData(2, 3)]
    [InlineData(5, 5)]
    [InlineData(7, 14)]
    [InlineData(14, 5)]
    [InlineData(14, 14)]
    public void Values_match_the_naive_reference_on_a_long_series(int rsiPeriod, int stochPeriod)
    {
        decimal[] closes = Series.Closes;
        decimal?[] want = NaiveStochasticRsi(closes, rsiPeriod, stochPeriod);
        StochasticRsi indicator = new(rsiPeriod, stochPeriod);

        for (int i = 0; i < closes.Length; i++)
        {
            indicator.UpdateRaw(closes[i]);
            Assert.Equal(want[i].HasValue, indicator.IsInitialized);
            if (want[i] is { } expected)
            {
                Check.Close(expected, indicator.Value, 1e-10m);
                Assert.InRange(indicator.Value, 0m, 100m);
            }
        }
    }

    [Fact]
    public void Values_match_the_naive_reference_on_StockCharts_closes()
    {
        decimal[] closes = Series.StockChartsCloses;
        decimal?[] want = NaiveStochasticRsi(closes, 14, 5);
        StochasticRsi indicator = new(14, 5);

        int initializedCount = 0;
        for (int i = 0; i < closes.Length; i++)
        {
            indicator.UpdateRaw(closes[i]);
            Assert.Equal(want[i].HasValue, indicator.IsInitialized);
            if (want[i] is { } expected)
            {
                initializedCount++;
                Check.Close(expected, indicator.Value, 1e-10m);
            }
        }

        Assert.True(initializedCount > 0);
    }

    [Fact]
    public void Flat_price_series_reports_neutral_50_without_dividing_by_zero()
    {
        StochasticRsi indicator = new(rsiPeriod: 3, stochPeriod: 3);

        for (int i = 0; i < 10; i++)
        {
            indicator.UpdateRaw(100m);
        }

        Assert.True(indicator.IsInitialized);
        Assert.Equal(50m, indicator.Value);
    }

    [Fact]
    public void Strictly_rising_prices_produce_flat_100_RSI_and_neutral_50_StochRSI()
    {
        StochasticRsi indicator = new(rsiPeriod: 3, stochPeriod: 3);

        for (int i = 1; i <= 10; i++)
        {
            indicator.UpdateRaw(100m + i * 2m);
        }

        Assert.True(indicator.IsInitialized);
        Assert.Equal(50m, indicator.Value);
    }

    [Fact]
    public void Strictly_falling_prices_produce_flat_0_RSI_and_neutral_50_StochRSI()
    {
        StochasticRsi indicator = new(rsiPeriod: 3, stochPeriod: 3);

        for (int i = 1; i <= 10; i++)
        {
            indicator.UpdateRaw(200m - i * 2m);
        }

        Assert.True(indicator.IsInitialized);
        Assert.Equal(50m, indicator.Value);
    }

    [Fact]
    public void Single_bar_stochastic_lookback_initializes_on_first_RSI_and_reads_50()
    {
        StochasticRsi indicator = new(rsiPeriod: 2, stochPeriod: 1);

        indicator.UpdateRaw(10m);
        Assert.False(indicator.IsInitialized);
        indicator.UpdateRaw(12m);
        Assert.False(indicator.IsInitialized);
        indicator.UpdateRaw(10m);
        Assert.True(indicator.IsInitialized);
        Assert.Equal(50m, indicator.Value);
    }

    [Fact]
    public void Reset_restores_initial_state_and_replays_identically()
    {
        decimal[] closes = [10m, 12m, 10m, 14m, 12m, 13m, 15m, 11m, 16m];
        StochasticRsi indicator = new(2, 3);
        List<decimal> firstRun = [];

        foreach (decimal c in closes)
        {
            indicator.UpdateRaw(c);
            if (indicator.IsInitialized)
            {
                firstRun.Add(indicator.Value);
            }
        }

        indicator.Reset();
        Assert.False(indicator.HasInputs);
        Assert.False(indicator.IsInitialized);
        Assert.Equal(0m, indicator.Value);

        List<decimal> secondRun = [];
        foreach (decimal c in closes)
        {
            indicator.UpdateRaw(c);
            if (indicator.IsInitialized)
            {
                secondRun.Add(indicator.Value);
            }
        }

        Assert.Equal(firstRun, secondRun);
    }

    [Theory]
    [InlineData(0, 14)]
    [InlineData(-1, 14)]
    [InlineData(14, 0)]
    [InlineData(14, -3)]
    public void Non_positive_periods_are_rejected(int rsiPeriod, int stochPeriod)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new StochasticRsi(rsiPeriod, stochPeriod));
    }

    [Fact]
    public void Bar_quote_and_trade_updates_match_raw_close_updates()
    {
        decimal[] closes = [10m, 12m, 10m, 14m, 12m, 13m];
        StochasticRsi raw = new(2, 3);
        StochasticRsi fromBars = new(2, 3);
        StochasticRsi fromQuotes = new(2, 3, PriceType.Mid);
        StochasticRsi fromTrades = new(2, 3);

        for (int i = 0; i < closes.Length; i++)
        {
            decimal c = closes[i];
            raw.UpdateRaw(c);
            fromBars.Update(Make.Bar(high: c + 1m, low: c - 1m, close: c));
            fromQuotes.Update(Make.Quote(bid: c - 0.5m, ask: c + 0.5m));
            fromTrades.Update(Make.Trade(c));
        }

        Assert.Equal(raw.IsInitialized, fromBars.IsInitialized);
        Assert.Equal(raw.IsInitialized, fromQuotes.IsInitialized);
        Assert.Equal(raw.IsInitialized, fromTrades.IsInitialized);
        Assert.Equal(raw.Value, fromBars.Value);
        Assert.Equal(raw.Value, fromQuotes.Value);
        Assert.Equal(raw.Value, fromTrades.Value);
    }

    [Fact]
    public void Builtin_factory_creates_StochRsi_with_defaults_and_custom_parameters()
    {
        BuiltinIndicatorFactory factory = new();

        IIndicator defaults = factory.Create("STOCHRSI", new Dictionary<string, string>());
        StochasticRsi typedDefaults = Assert.IsType<StochasticRsi>(defaults);
        Assert.Equal("STOCHRSI(14,14)", typedDefaults.Name);
        Assert.Equal(14, typedDefaults.RsiPeriod);
        Assert.Equal(14, typedDefaults.StochPeriod);
        Assert.Equal(PriceType.Last, typedDefaults.PriceType);

        IIndicator custom = factory.Create("stochrsi", new Dictionary<string, string>
        {
            ["rsiPeriod"] = "2",
            ["stochPeriod"] = "3",
            ["priceType"] = "Mid",
        });
        StochasticRsi typedCustom = Assert.IsType<StochasticRsi>(custom);
        Assert.Equal("STOCHRSI(2,3)", typedCustom.Name);
        Assert.Equal(2, typedCustom.RsiPeriod);
        Assert.Equal(3, typedCustom.StochPeriod);
        Assert.Equal(PriceType.Mid, typedCustom.PriceType);
    }
}
