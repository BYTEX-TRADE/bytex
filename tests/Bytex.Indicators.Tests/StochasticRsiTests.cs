using Bytex.Core.Model;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Stochastic RSI, unsmoothed: Wilder RSI first, then 100 * (RSI - lowest RSI) / (highest RSI - lowest RSI)
// over the last stochPeriod initialized RSI readings. The RSI needs rsiPeriod + 1 prices for its first reading,
// so the first Stochastic RSI value is on input rsiPeriod + stochPeriod. A flat RSI range reads 50.
// The reference below is written from those definitions and shares no code with the indicator.
public class StochasticRsiTests
{
    [Fact]
    public void The_specification_example_gives_0_and_then_300_over_7()
    {
        // RSI period 2, range lookback 3, closes 10, 12, 10, 14, 12, 13.
        // RSI readings: 50; 250/3; 50; 450/7.
        // Fifth close: readings 50, 250/3, 50 -> (50 - 50) / (250/3 - 50) = 0.
        // Sixth close: readings 250/3, 50, 450/7 -> (450/7 - 50) / (250/3 - 50) = (100/7) / (100/3) = 3/7 -> 300/7.
        StochasticRsi stochRsi = new(rsiPeriod: 2, stochPeriod: 3);
        decimal[] closes = [10m, 12m, 10m, 14m, 12m, 13m];
        List<decimal> initialized = [];

        for (int i = 0; i < closes.Length; i++)
        {
            stochRsi.UpdateRaw(closes[i]);
            Assert.Equal(i + 1 >= 5, stochRsi.IsInitialized);
            if (stochRsi.IsInitialized)
            {
                initialized.Add(stochRsi.Value);
            }
        }

        Assert.Equal(2, initialized.Count);
        Assert.Equal(0m, initialized[0]);
        Check.Close(300m / 7m, initialized[1]);
        Check.Close(450m / 7m, stochRsi.Rsi);
    }

    [Theory]
    [InlineData(2, 3)]
    [InlineData(6, 6)]
    [InlineData(14, 14)]
    [InlineData(3, 10)]
    [InlineData(10, 3)]
    [InlineData(5, 1)]
    public void Values_match_the_independent_reference_on_the_shared_series(int rsiPeriod, int stochPeriod)
    {
        decimal[] closes = Series.Closes;
        (decimal?[] want, _) = ReferenceStochRsi(closes, rsiPeriod, stochPeriod);
        StochasticRsi stochRsi = new(rsiPeriod, stochPeriod);

        for (int i = 0; i < closes.Length; i++)
        {
            stochRsi.UpdateRaw(closes[i]);
            Assert.Equal(want[i].HasValue, stochRsi.IsInitialized);
            if (want[i] is { } expected)
            {
                Check.Close(expected, stochRsi.Value, because: $"index {i}");
            }
        }
    }

    [Fact]
    public void Values_match_the_independent_reference_on_the_published_StockCharts_closes()
    {
        decimal[] closes = Series.StockChartsCloses;
        (decimal?[] want, decimal?[] wantRsi) = ReferenceStochRsi(closes, 5, 4);
        StochasticRsi stochRsi = new(5, 4);
        int compared = 0;

        for (int i = 0; i < closes.Length; i++)
        {
            stochRsi.UpdateRaw(closes[i]);
            Assert.Equal(want[i].HasValue, stochRsi.IsInitialized);
            if (want[i] is { } expected)
            {
                Check.Close(expected, stochRsi.Value, because: $"index {i}");
                Check.Close(wantRsi[i]!.Value, stochRsi.Rsi, because: $"RSI, index {i}");
                compared++;
            }
        }

        Assert.Equal(closes.Length - (5 + 4) + 1, compared);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 3)]
    [InlineData(14, 14)]
    [InlineData(3, 7)]
    public void It_is_initialized_on_exactly_input_rsiPeriod_plus_stochPeriod(int rsiPeriod, int stochPeriod)
    {
        StochasticRsi stochRsi = new(rsiPeriod, stochPeriod);
        int firstValue = rsiPeriod + stochPeriod;

        for (int i = 1; i < firstValue; i++)
        {
            stochRsi.UpdateRaw(Series.Closes[i - 1]);
            Assert.True(stochRsi.HasInputs);
            Assert.False(stochRsi.IsInitialized, $"initialized after {i} inputs, before input {firstValue}");
            Assert.Equal(0m, stochRsi.Value);
        }

        stochRsi.UpdateRaw(Series.Closes[firstValue - 1]);
        Assert.True(stochRsi.IsInitialized, $"not initialized after {firstValue} inputs");
    }

    [Fact]
    public void A_new_indicator_has_no_inputs_and_reports_zero()
    {
        StochasticRsi stochRsi = new();

        Assert.False(stochRsi.HasInputs);
        Assert.False(stochRsi.IsInitialized);
        Assert.Equal(0m, stochRsi.Value);
        Assert.Equal(0m, stochRsi.Rsi);
        Assert.Equal("STOCHRSI(14,14)", stochRsi.Name);
        Assert.Equal(14, StochasticRsi.DefaultRsiPeriod);
        Assert.Equal(14, StochasticRsi.DefaultStochPeriod);
    }

    [Fact]
    public void A_flat_price_series_reads_50_because_the_RSI_range_is_flat()
    {
        StochasticRsi stochRsi = new(2, 3);
        for (int i = 0; i < 12; i++)
        {
            stochRsi.UpdateRaw(77m);
        }

        Assert.True(stochRsi.IsInitialized);
        Assert.Equal(100m, stochRsi.Rsi);
        Assert.Equal(50m, stochRsi.Value);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void A_monotonic_series_reads_50_because_the_RSI_stays_at_its_extreme(int direction)
    {
        StochasticRsi stochRsi = new(3, 4);
        for (int i = 0; i < 20; i++)
        {
            stochRsi.UpdateRaw(100m + direction * i);
        }

        Assert.True(stochRsi.IsInitialized);
        Assert.Equal(direction > 0 ? 100m : 0m, stochRsi.Rsi);
        Assert.Equal(50m, stochRsi.Value);
    }

    [Fact]
    public void A_range_lookback_of_one_always_reads_50()
    {
        // A window of one reading has its highest and lowest value equal, so the range is always flat.
        StochasticRsi stochRsi = new(5, 1);
        foreach (decimal close in Series.Closes)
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
    public void The_value_is_100_at_the_top_of_the_RSI_range_and_0_at_its_bottom()
    {
        // Range lookback 3 over RSI readings 50, 250/3, 50: the fifth close is the lowest reading, so 0.
        StochasticRsi bottom = new(2, 3);
        foreach (decimal close in new[] { 10m, 12m, 10m, 14m, 12m })
        {
            bottom.UpdateRaw(close);
        }

        Assert.Equal(0m, bottom.Value);

        // RSI period 1 reads 100 after a rise and 0 after a fall. Readings 100, 0, 100: the latest is the highest, so 100.
        StochasticRsi top = new(1, 3);
        foreach (decimal close in new[] { 10m, 11m, 10m, 12m })
        {
            top.UpdateRaw(close);
        }

        Assert.True(top.IsInitialized);
        Assert.Equal(100m, top.Rsi);
        Assert.Equal(100m, top.Value);
    }

    [Fact]
    public void Readings_leave_the_range_once_the_lookback_has_passed()
    {
        // RSI period 2, lookback 2. Initialized RSI readings: 50 (close 10), 250/3 (close 14), 50 (close 12), 450/7 (close 13).
        // Fourth close: range over 50 and 250/3, latest 250/3 -> 100.
        // Fifth close: range over 250/3 and 50, latest 50 -> 0.
        // Sixth close: range over 50 and 450/7, latest 450/7 -> 100. The earlier 250/3 has left the window.
        StochasticRsi stochRsi = new(2, 2);
        decimal[] closes = [10m, 12m, 10m, 14m, 12m, 13m];
        List<decimal> values = [];
        foreach (decimal close in closes)
        {
            stochRsi.UpdateRaw(close);
            if (stochRsi.IsInitialized)
            {
                values.Add(stochRsi.Value);
            }
        }

        Assert.Equal([100m, 0m, 100m], values);
    }

    [Fact]
    public void Bars_quotes_and_trades_feed_the_same_values_as_raw_closes()
    {
        StochasticRsi raw = new(3, 3);
        StochasticRsi bars = new(3, 3);
        StochasticRsi trades = new(3, 3);
        StochasticRsi quotes = new(3, 3, PriceType.Mid);

        foreach (decimal close in Series.Closes)
        {
            raw.UpdateRaw(close);
            bars.Update(Make.Bar(close + 0.5m, close - 0.5m, close));
            trades.Update(Make.Trade(close));
            quotes.Update(Make.Quote(close - 0.25m, close + 0.25m));

            Assert.Equal(raw.IsInitialized, bars.IsInitialized);
            Assert.Equal(raw.Value, bars.Value);
            Assert.Equal(raw.Value, trades.Value);
            Assert.Equal(raw.Value, quotes.Value);
        }

        Assert.True(raw.IsInitialized);
    }

    [Fact]
    public void After_Reset_a_replay_reproduces_the_first_run_and_the_state_is_as_new()
    {
        StochasticRsi stochRsi = new(4, 5);
        List<(bool, decimal, decimal)> first = [];
        foreach (decimal close in Series.Closes)
        {
            stochRsi.UpdateRaw(close);
            first.Add((stochRsi.IsInitialized, stochRsi.Value, stochRsi.Rsi));
        }

        stochRsi.Reset();
        Assert.False(stochRsi.HasInputs);
        Assert.False(stochRsi.IsInitialized);
        Assert.Equal(0m, stochRsi.Value);
        Assert.Equal(0m, stochRsi.Rsi);

        List<(bool, decimal, decimal)> second = [];
        foreach (decimal close in Series.Closes)
        {
            stochRsi.UpdateRaw(close);
            second.Add((stochRsi.IsInitialized, stochRsi.Value, stochRsi.Rsi));
        }

        Assert.Equal(first, second);
    }

    [Fact]
    public void Extreme_prices_stay_within_0_and_100()
    {
        StochasticRsi stochRsi = new(3, 3);
        decimal[] closes = [0.00000001m, 1_000_000_000m, 0.00000002m, 999_999_999m, 0.5m, 123_456_789m, 0.00000001m, 42m, 42m, 7m, 8m, 1m];
        (decimal?[] want, _) = ReferenceStochRsi(closes, 3, 3);

        for (int i = 0; i < closes.Length; i++)
        {
            stochRsi.UpdateRaw(closes[i]);
            Assert.InRange(stochRsi.Value, 0m, 100m);
            if (want[i] is { } expected)
            {
                Check.Close(expected, stochRsi.Value, 0.000000000001m, because: $"index {i}");
            }
        }

        Assert.True(stochRsi.IsInitialized);
    }

    [Theory]
    [InlineData(0, 3, "rsiPeriod")]
    [InlineData(-2, 3, "rsiPeriod")]
    [InlineData(3, 0, "stochPeriod")]
    [InlineData(3, -1, "stochPeriod")]
    public void A_period_below_one_is_refused_under_its_own_name(int rsiPeriod, int stochPeriod, string parameter)
    {
        Assert.Equal(parameter, Assert.Throws<ArgumentOutOfRangeException>(() => new StochasticRsi(rsiPeriod, stochPeriod)).ParamName);
    }

    [Fact]
    public void The_factory_builds_it_with_separate_periods_and_refuses_bad_ones()
    {
        BuiltinIndicatorFactory factory = new();

        StochasticRsi defaults = Assert.IsType<StochasticRsi>(factory.Create("stochrsi", new Dictionary<string, string>()));
        Assert.Equal(14, defaults.RsiPeriod);
        Assert.Equal(14, defaults.StochPeriod);

        StochasticRsi custom = Assert.IsType<StochasticRsi>(factory.Create("STOCHRSI", new Dictionary<string, string> { ["rsiPeriod"] = "2", ["stochPeriod"] = "3" }));
        Assert.Equal(2, custom.RsiPeriod);
        Assert.Equal(3, custom.StochPeriod);

        Assert.Throws<ArgumentException>(() => factory.Create("STOCHRSI", new Dictionary<string, string> { ["stochPeriod"] = "three" }));
        Assert.Throws<ArgumentOutOfRangeException>(() => factory.Create("STOCHRSI", new Dictionary<string, string> { ["rsiPeriod"] = "0" }));
    }

    /// <summary>
    /// Plain reference: Wilder RSI from its definition (simple mean of the first N gains and losses, then
    /// avg = (avg * (N - 1) + current) / N; 100 when there is no average loss), then the unsmoothed stochastic
    /// of the initialized RSI readings, 50 when the range is flat.
    /// </summary>
    private static (decimal?[] StochRsi, decimal?[] Rsi) ReferenceStochRsi(IReadOnlyList<decimal> closes, int rsiPeriod, int stochPeriod)
    {
        decimal?[] rsi = new decimal?[closes.Count];
        decimal avgGain = 0m;
        decimal avgLoss = 0m;
        for (int i = 1; i < closes.Count; i++)
        {
            decimal change = closes[i] - closes[i - 1];
            decimal gain = Math.Max(change, 0m);
            decimal loss = Math.Max(-change, 0m);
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

            rsi[i] = avgLoss == 0m ? 100m : 100m * avgGain / (avgGain + avgLoss);
        }

        decimal?[] result = new decimal?[closes.Count];
        List<decimal> window = [];
        for (int i = 0; i < closes.Count; i++)
        {
            if (rsi[i] is not { } reading)
            {
                continue;
            }

            window.Add(reading);
            if (window.Count > stochPeriod)
            {
                window.RemoveAt(0);
            }

            if (window.Count == stochPeriod)
            {
                decimal lowest = window.Min();
                decimal highest = window.Max();
                result[i] = highest == lowest ? 50m : 100m * (reading - lowest) / (highest - lowest);
            }
        }

        return (result, rsi);
    }
}
