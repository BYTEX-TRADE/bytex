using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

public class StochasticRsiTests
{
    /// <summary>
    /// Independently computes Wilder RSI and rolling-range Stochastic RSI from raw closes
    /// without calling <see cref="RelativeStrengthIndex"/> or <see cref="StochasticRsi"/>.
    /// </summary>
    private static List<(bool Initialized, decimal Value)> IndependentStochRsi(
        IReadOnlyList<decimal> closes,
        int rsiPeriod,
        int stochasticPeriod)
    {
        List<(bool, decimal)> results = new(closes.Count);
        Queue<decimal> rsiWindow = new();
        decimal avgGain = 0m;
        decimal avgLoss = 0m;
        decimal last = 0m;
        decimal lastRsi = 0m;
        decimal lastValue = 0m;
        int changeCount = 0;

        for (int i = 0; i < closes.Count; i++)
        {
            decimal price = closes[i];
            if (i == 0)
            {
                last = price;
                results.Add((false, 0m));
                continue;
            }

            decimal change = price - last;
            decimal gain = change > 0m ? change : 0m;
            decimal loss = change < 0m ? -change : 0m;
            changeCount++;

            if (changeCount <= rsiPeriod)
            {
                avgGain += gain;
                avgLoss += loss;
            }
            else
            {
                avgGain = avgGain - avgGain / rsiPeriod + gain;
                avgLoss = avgLoss - avgLoss / rsiPeriod + loss;
            }

            if (change != 0m || changeCount == 1 || rsiPeriod == 1)
            {
                decimal total = avgGain + avgLoss;
                lastRsi = total == 0m ? 50m : avgGain / total * 100m;
            }

            last = price;

            if (changeCount < rsiPeriod)
            {
                results.Add((false, 0m));
                continue;
            }

            rsiWindow.Enqueue(lastRsi);
            if (rsiWindow.Count > stochasticPeriod)
            {
                rsiWindow.Dequeue();
            }

            decimal minRsi = rsiWindow.Min();
            decimal maxRsi = rsiWindow.Max();
            decimal range = maxRsi - minRsi;
            lastValue = range == 0m ? 50m : (lastRsi - minRsi) / range * 100m;
            results.Add((rsiWindow.Count == stochasticPeriod, lastValue));
        }

        return results;
    }

    [Fact]
    public void Exact_hand_derived_wilder_reference_matches_specification()
    {
        // RSI period 2, range lookback 3, closes: 10, 12, 10, 14, 12, 13
        // Wilder gains/losses (scaled by period 2):
        //   close 1 (10): seed price
        //   close 2 (12): +2 -> G=2, L=0, count=1 (not initialized)
        //   close 3 (10): -2 -> G=2, L=2, count=2 -> RSI_1 = 50 (1st initialized RSI)
        //   close 4 (14): +4 -> G=2+(4-1)=5, L=2+(0-1)=1 -> RSI_2 = 5/6*100 = 500/6
        //   close 5 (12): -2 -> G=5+(0-2.5)=2.5, L=1+(2-0.5)=2.5 -> RSI_3 = 50
        //     window = [50, 500/6, 50], min = 50, max = 500/6 -> StochRSI = 0
        //   close 6 (13): +1 -> G=2.5+(1-1.25)=2.25, L=2.5+(0-1.25)=1.25 -> RSI_4 = 9/14*100 = 450/7
        //     window = [500/6, 50, 450/7], min = 50, max = 500/6, range = 100/3
        //     StochRSI = (450/7 - 50) / (100/3) * 100 = (100/7) / (100/3) * 100 = 300/7 (~42.857143)
        decimal[] closes = [10m, 12m, 10m, 14m, 12m, 13m];
        StochasticRsi stochRsi = new(rsiPeriod: 2, stochasticPeriod: 3);

        for (int i = 0; i < 4; i++)
        {
            stochRsi.UpdateRaw(closes[i]);
            Assert.True(stochRsi.HasInputs);
            Assert.False(stochRsi.IsInitialized);
        }

        // 5th close: initialized, value = 0
        stochRsi.UpdateRaw(closes[4]);
        Assert.True(stochRsi.IsInitialized);
        Check.Close(0m, stochRsi.Value, 1e-12m);

        // 6th close: value = 300/7
        stochRsi.UpdateRaw(closes[5]);
        Assert.True(stochRsi.IsInitialized);
        Check.Close(300m / 7m, stochRsi.Value, 1e-12m);
    }

    [Theory]
    [InlineData(2, 3)]
    [InlineData(5, 5)]
    [InlineData(14, 14)]
    [InlineData(7, 3)]
    [InlineData(1, 4)]
    public void Matches_independent_reference_across_full_bar_series(int rsiPeriod, int stochasticPeriod)
    {
        decimal[] closes = Series.Bars.Select(b => b.Close).ToArray();
        var expected = IndependentStochRsi(closes, rsiPeriod, stochasticPeriod);
        StochasticRsi indicator = new(rsiPeriod, stochasticPeriod);

        for (int i = 0; i < closes.Length; i++)
        {
            indicator.UpdateRaw(closes[i]);
            Assert.True(indicator.HasInputs);
            Assert.Equal(expected[i].Initialized, indicator.IsInitialized);
            if (indicator.IsInitialized)
            {
                Assert.InRange(indicator.Value, 0m, 100m);
                Check.Close(expected[i].Value, indicator.Value, 1e-9m);
            }
        }
    }

    [Fact]
    public void Flat_price_series_reads_neutral_50()
    {
        StochasticRsi indicator = new(rsiPeriod: 3, stochasticPeriod: 3);
        for (int i = 0; i < 10; i++)
        {
            indicator.UpdateRaw(100m);
        }

        Assert.True(indicator.IsInitialized);
        Assert.Equal(50m, indicator.Value);
    }

    [Fact]
    public void Monotonic_rising_or_falling_series_with_flat_rsi_range_reads_50()
    {
        StochasticRsi rising = new(rsiPeriod: 2, stochasticPeriod: 3);
        StochasticRsi falling = new(rsiPeriod: 2, stochasticPeriod: 3);

        for (int i = 1; i <= 8; i++)
        {
            rising.UpdateRaw(100m + i);
            falling.UpdateRaw(100m - i);
        }

        Assert.True(rising.IsInitialized);
        Assert.True(falling.IsInitialized);
        // RSI stays pinned at 100 (rising) or 0 (falling), so rolling range is 0 -> neutral 50.
        Assert.Equal(50m, rising.Value);
        Assert.Equal(50m, falling.Value);
    }

    [Fact]
    public void Stochastic_period_of_one_reads_neutral_50_once_rsi_initializes()
    {
        StochasticRsi indicator = new(rsiPeriod: 2, stochasticPeriod: 1);
        indicator.UpdateRaw(10m);
        Assert.False(indicator.IsInitialized);
        indicator.UpdateRaw(12m);
        Assert.False(indicator.IsInitialized);
        indicator.UpdateRaw(11m);
        Assert.True(indicator.IsInitialized);
        Assert.Equal(50m, indicator.Value);
    }

    [Fact]
    public void Invalid_periods_throw_with_exact_parameter_names()
    {
        Assert.Equal("rsiPeriod", Assert.Throws<ArgumentOutOfRangeException>(() => new StochasticRsi(0, 14)).ParamName);
        Assert.Equal("rsiPeriod", Assert.Throws<ArgumentOutOfRangeException>(() => new StochasticRsi(-5, 14)).ParamName);
        Assert.Equal("stochasticPeriod", Assert.Throws<ArgumentOutOfRangeException>(() => new StochasticRsi(14, 0)).ParamName);
        Assert.Equal("stochasticPeriod", Assert.Throws<ArgumentOutOfRangeException>(() => new StochasticRsi(14, -3)).ParamName);
    }

    [Fact]
    public void Bars_contribute_their_close()
    {
        StochasticRsi fromBars = new(3, 3);
        StochasticRsi fromValues = new(3, 3);

        foreach (Ohlcv bar in Series.Bars.Take(20))
        {
            fromBars.Update(Make.Bar(bar));
            fromValues.UpdateRaw(bar.Close);
        }

        Assert.Equal(fromValues.IsInitialized, fromBars.IsInitialized);
        Assert.Equal(fromValues.Value, fromBars.Value);
    }

    [Fact]
    public void Reset_clears_both_rsi_and_rolling_window_state()
    {
        StochasticRsi indicator = new(2, 3);
        decimal[] warmup = [100m, 95m, 90m, 85m, 80m, 75m];
        foreach (decimal v in warmup)
        {
            indicator.UpdateRaw(v);
        }

        indicator.Reset();

        Assert.False(indicator.HasInputs);
        Assert.False(indicator.IsInitialized);
        Assert.Equal(0m, indicator.Value);

        decimal[] fresh = [10m, 12m, 10m, 14m, 12m, 13m];
        foreach (decimal v in fresh)
        {
            indicator.UpdateRaw(v);
        }

        Assert.True(indicator.IsInitialized);
        Check.Close(300m / 7m, indicator.Value, 1e-12m);
    }

    [Fact]
    public void Builtin_factory_creates_STOCHRSI_with_defaults_and_parameters()
    {
        BuiltinIndicatorFactory factory = new();
        Assert.Contains("STOCHRSI", factory.Names);

        var defaultInd = Assert.IsType<StochasticRsi>(factory.Create("STOCHRSI", new Dictionary<string, string>()));
        Assert.Equal(StochasticRsi.DefaultRsiPeriod, defaultInd.RsiPeriod);
        Assert.Equal(StochasticRsi.DefaultStochasticPeriod, defaultInd.StochasticPeriod);
        Assert.Equal("STOCHRSI(14,14)", defaultInd.Name);

        var customInd = Assert.IsType<StochasticRsi>(factory.Create("stochrsi", new Dictionary<string, string>
        {
            ["rsiPeriod"] = "2",
            ["stochasticPeriod"] = "3",
        }));
        Assert.Equal(2, customInd.RsiPeriod);
        Assert.Equal(3, customInd.StochasticPeriod);
        Assert.Equal("STOCHRSI(2,3)", customInd.Name);

        foreach (decimal v in new[] { 10m, 12m, 10m, 14m, 12m, 13m })
        {
            customInd.UpdateRaw(v);
        }

        Check.Close(300m / 7m, customInd.Value, 1e-12m);
    }
}
