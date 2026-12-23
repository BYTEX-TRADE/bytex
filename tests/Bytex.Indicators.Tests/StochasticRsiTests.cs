using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Stochastic RSI applies the stochastic formula to initialized Wilder RSI readings:
// 100 * (RSI - lowest RSI) / (highest RSI - lowest RSI) over stochPeriod RSI values.
// RSI of period N is first defined after N changes (N + 1 prices). The first Stochastic RSI
// therefore needs rsiPeriod + stochPeriod prices. A zero RSI range (min == max) reads 50.
public class StochasticRsiTests
{
    [Fact]
    public void The_published_starter_series_gives_0_then_300_over_7()
    {
        // RSI period 2, range lookback 3, closes 10, 12, 10, 14, 12, 13.
        // Wilder RSI, computed independently:
        //   close 10: first price, no RSI
        //   close 12: change +2, seed not yet full
        //   close 10: change -2; avgGain 1, avgLoss 1; RSI = 50
        //   close 14: change +4; avgGain 2.5, avgLoss 0.5; RSI = 250/3
        //   close 12: change -2; avgGain 1.25, avgLoss 1.25; RSI = 50
        //   close 13: change +1; avgGain 1.125, avgLoss 0.625; RSI = 450/7
        // Fifth close: window 50, 250/3, 50 → (50 - 50) / (250/3 - 50) * 100 = 0
        // Sixth close: window 250/3, 50, 450/7
        //   numerator 450/7 - 50 = 100/7, denominator 250/3 - 50 = 100/3
        //   (100/7) / (100/3) * 100 = 300/7
        StochasticRsi stochRsi = new(2, 3);
        decimal[] closes = [10m, 12m, 10m, 14m, 12m, 13m];
        foreach (decimal close in closes.Take(4))
        {
            stochRsi.UpdateRaw(close);
            Assert.False(stochRsi.IsInitialized);
        }

        stochRsi.UpdateRaw(closes[4]);
        Assert.True(stochRsi.IsInitialized);
        Assert.Equal(0m, stochRsi.Value);

        stochRsi.UpdateRaw(closes[5]);
        Check.Close(300m / 7m, stochRsi.Value);
    }

    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // Same series as the starter, with the RSI window written out so a later change
        // cannot silently replace the published 0 and 300/7 with whatever the engine prints.
        decimal[] rsi = [50m, 250m / 3m, 50m, 450m / 7m];
        StochasticRsi stochRsi = new(2, 3);
        foreach (decimal close in new[] { 10m, 12m, 10m, 14m })
        {
            stochRsi.UpdateRaw(close);
        }

        stochRsi.UpdateRaw(12m);
        decimal fifthLowest = rsi.Take(3).Min();
        decimal fifthHighest = rsi.Take(3).Max();
        Check.Close((rsi[2] - fifthLowest) / (fifthHighest - fifthLowest) * 100m, stochRsi.Value);

        stochRsi.UpdateRaw(13m);
        decimal sixthLowest = rsi.Skip(1).Take(3).Min();
        decimal sixthHighest = rsi.Skip(1).Take(3).Max();
        Check.Close((rsi[3] - sixthLowest) / (sixthHighest - sixthLowest) * 100m, stochRsi.Value);
    }

    [Theory]
    [InlineData(2, 3)]
    [InlineData(5, 5)]
    [InlineData(14, 14)]
    [InlineData(3, 1)]
    public void Values_match_the_naive_reference_on_a_long_series(int rsiPeriod, int stochPeriod)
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
                Check.Close(expected, stochRsi.Value, because: $"index {i}");
            }
        }
    }

    [Fact]
    public void It_needs_rsiPeriod_plus_stochPeriod_prices()
    {
        StochasticRsi stochRsi = new(2, 3);
        Assert.False(stochRsi.HasInputs);

        stochRsi.UpdateRaw(10m);
        Assert.True(stochRsi.HasInputs);
        Assert.False(stochRsi.IsInitialized);
        Assert.Equal(0m, stochRsi.Value);

        stochRsi.UpdateRaw(12m);
        stochRsi.UpdateRaw(10m);
        stochRsi.UpdateRaw(14m);
        Assert.False(stochRsi.IsInitialized);
        Assert.Equal(0m, stochRsi.Value);

        stochRsi.UpdateRaw(12m);
        Assert.True(stochRsi.IsInitialized);
    }

    [Fact]
    public void A_flat_series_gives_50_because_the_RSI_window_has_no_range()
    {
        // A flat price series has no losses, so Wilder RSI reads 100 on every initialized bar.
        // Every RSI in the lookback is then 100, the range is zero, and Stochastic RSI reads 50.
        StochasticRsi stochRsi = new(5, 3);
        for (int i = 0; i < 20; i++)
        {
            stochRsi.UpdateRaw(77m);
        }

        Assert.True(stochRsi.IsInitialized);
        Assert.Equal(50m, stochRsi.Value);
    }

    [Fact]
    public void A_zero_range_gives_the_midpoint_instead_of_dividing_by_zero()
    {
        // Lookback 1: the window holds a single RSI, so highest RSI equals lowest RSI on every bar.
        StochasticRsi stochRsi = new(2, 1);
        foreach (decimal close in new[] { 10m, 12m, 10m, 14m, 12m, 13m })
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
    public void RSI_held_at_the_window_low_gives_0_and_at_the_window_high_gives_100()
    {
        // Starter series, fifth close: RSI window 50, 250/3, 50, so the latest RSI is the window low.
        StochasticRsi atLow = new(2, 3);
        foreach (decimal close in new[] { 10m, 12m, 10m, 14m, 12m })
        {
            atLow.UpdateRaw(close);
        }

        Assert.Equal(0m, atLow.Value);

        // RSI period 2, lookback 2, closes 10, 12, 10, 14.
        // RSI readings: 50 then 250/3. The latest RSI is the window high, so Stochastic RSI is 100.
        StochasticRsi atHigh = new(2, 2);
        foreach (decimal close in new[] { 10m, 12m, 10m, 14m })
        {
            atHigh.UpdateRaw(close);
        }

        Assert.True(atHigh.IsInitialized);
        Assert.Equal(100m, atHigh.Value);
    }

    [Fact]
    public void Every_value_stays_within_0_and_100()
    {
        StochasticRsi stochRsi = new(3, 4);
        foreach (decimal close in Series.Closes)
        {
            stochRsi.UpdateRaw(close);
            Assert.InRange(stochRsi.Value, 0m, 100m);
        }
    }

    [Theory]
    [InlineData(0, 3)]
    [InlineData(2, 0)]
    [InlineData(-2, 3)]
    [InlineData(2, -3)]
    public void A_period_below_one_is_rejected(int rsiPeriod, int stochPeriod)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new StochasticRsi(rsiPeriod, stochPeriod));
    }

    [Fact]
    public void Bars_contribute_their_close()
    {
        StochasticRsi fromBars = new(3, 3);
        StochasticRsi fromValues = new(3, 3);

        foreach (Ohlcv bar in Series.Bars.Take(12))
        {
            fromBars.Update(Make.Bar(bar));
            fromValues.UpdateRaw(bar.Close);
        }

        Assert.True(fromBars.IsInitialized);
        Assert.Equal(fromValues.Value, fromBars.Value);
        Assert.NotEqual(0m, fromBars.Value);
    }

    [Fact]
    public void Reset_forgets_the_RSI_and_the_rolling_window()
    {
        StochasticRsi stochRsi = new(2, 3);
        foreach (decimal close in new[] { 10m, 12m, 10m, 14m, 12m, 13m })
        {
            stochRsi.UpdateRaw(close);
        }

        stochRsi.Reset();

        Assert.False(stochRsi.HasInputs);
        Assert.False(stochRsi.IsInitialized);
        Assert.Equal(0m, stochRsi.Value);

        foreach (decimal close in new[] { 10m, 12m, 10m, 14m, 12m })
        {
            stochRsi.UpdateRaw(close);
        }

        Assert.Equal(0m, stochRsi.Value);
    }

    [Fact]
    public void The_factory_builds_the_same_indicator_the_starter_series_checks()
    {
        StochasticRsi stochRsi = Assert.IsType<StochasticRsi>(
            new BuiltinIndicatorFactory().Create("STOCHRSI", new Dictionary<string, string>
            {
                ["rsiPeriod"] = "2",
                ["stochPeriod"] = "3",
            }));

        foreach (decimal close in new[] { 10m, 12m, 10m, 14m, 12m })
        {
            stochRsi.UpdateRaw(close);
        }

        Assert.Equal(0m, stochRsi.Value);
        stochRsi.UpdateRaw(13m);
        Check.Close(300m / 7m, stochRsi.Value);
    }
}
