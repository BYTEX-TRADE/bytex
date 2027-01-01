using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Stochastic RSI (Chande & Kroll): raw %K = (RSI - lowest RSI) / (highest RSI - lowest RSI) * 100 over
// stochasticPeriod RSI values, %K = SMA(kSmoothing) of raw %K, %D = SMA(dSmoothing) of %K.
// Only textbook RSI values enter the window, so the first %D needs
// rsiPeriod + stochasticPeriod + kSmoothing + dSmoothing - 3 price changes.
// A flat RSI window reads as the 50 midpoint, the same rule Stochastics uses for a flat price window.
public class StochasticRelativeStrengthIndexTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // rsi = 2, stochastic = 3, k = 2, d = 2; prices 10 11 10 12 11 13 12 ...
        // Wilder RSI(2):        50, 250/3, 50, 1050/13, 50, ...   (first value on the third price)
        // raw %K over 3 RSIs:   at price 11 (RSI 50, window 50..250/3) = 0
        //                       at price 13 (RSI 1050/13, window 50..250/3) = (1050/13 - 50) / (250/3 - 50) * 100 = 1200/13
        // %K = mean of two raw: (0 + 1200/13) / 2 = 600/13, then (1200/13 + 0) / 2 = 600/13 again
        // %D = mean of two %K:  600/13
        StochasticRelativeStrengthIndex stochRsi = new(2, 3, 2, 2);
        foreach (decimal price in new[] { 10m, 11m, 10m, 12m, 11m })
        {
            stochRsi.UpdateRaw(price);
            Assert.False(stochRsi.IsInitialized);
        }

        stochRsi.UpdateRaw(13m);
        Check.Close(600m / 13m, stochRsi.ValueK);
        Assert.False(stochRsi.IsInitialized);

        stochRsi.UpdateRaw(12m);
        Check.Close(600m / 13m, stochRsi.ValueK);
        Check.Close(600m / 13m, stochRsi.ValueD);
        Assert.True(stochRsi.IsInitialized);
    }

    [Theory]
    [InlineData(14, 14, 3, 3)]
    [InlineData(6, 5, 3, 2)]
    [InlineData(2, 3, 1, 1)]
    [InlineData(5, 5, 2, 3)]
    public void From_the_first_textbook_value_on_both_lines_match_the_naive_reference(
        int rsiPeriod, int stochasticPeriod, int kSmoothing, int dSmoothing)
    {
        (decimal?[] k, decimal?[] d) = Reference.StochasticRsi(
            Series.Closes, rsiPeriod, stochasticPeriod, kSmoothing, dSmoothing);
        StochasticRelativeStrengthIndex stochRsi = new(rsiPeriod, stochasticPeriod, kSmoothing, dSmoothing);

        for (int i = 0; i < Series.Closes.Length; i++)
        {
            stochRsi.UpdateRaw(Series.Closes[i]);
            if (k[i] is { } expectedK)
            {
                Check.Close(expectedK, stochRsi.ValueK, because: $"%K, index {i}");
            }

            if (d[i] is { } expectedD)
            {
                Check.Close(expectedD, stochRsi.ValueD, because: $"%D, index {i}");
                Assert.True(stochRsi.IsInitialized, $"index {i}");
            }
            else
            {
                Assert.False(stochRsi.IsInitialized, $"index {i}");
            }
        }
    }

    [Fact]
    public void A_flat_price_series_reads_as_the_midpoint_once_initialized()
    {
        // Flat prices give RSI 100 by the engine's no-loss rule, so the RSI window is flat
        // and raw %K is the 50 midpoint on every bar.
        StochasticRelativeStrengthIndex stochRsi = new(2, 3, 2, 2);
        for (int i = 0; i < 10; i++)
        {
            stochRsi.UpdateRaw(100m);
        }

        Assert.True(stochRsi.IsInitialized);
        Check.Close(50m, stochRsi.ValueK);
        Check.Close(50m, stochRsi.ValueD);
    }

    [Fact]
    public void A_relentless_rally_pins_both_lines_at_100()
    {
        // RSI sits at 100 the whole way, which is also a flat window; use a rally that
        // first dips so the window has a range and the current RSI is its top.
        StochasticRelativeStrengthIndex stochRsi = new(2, 3, 1, 1);
        foreach (decimal price in new[] { 10m, 9m, 10m, 11m, 12m, 13m })
        {
            stochRsi.UpdateRaw(price);
        }

        Assert.True(stochRsi.IsInitialized);
        Check.Close(100m, stochRsi.ValueK);
        Check.Close(100m, stochRsi.ValueD);
    }

    [Theory]
    [InlineData(0, 14, 3, 3)]
    [InlineData(14, 0, 3, 3)]
    [InlineData(14, 14, 0, 3)]
    [InlineData(14, 14, 3, 0)]
    public void A_period_below_one_is_refused(int rsiPeriod, int stochasticPeriod, int kSmoothing, int dSmoothing)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new StochasticRelativeStrengthIndex(rsiPeriod, stochasticPeriod, kSmoothing, dSmoothing));
    }

    [Fact]
    public void Reset_returns_it_to_new_and_a_replay_reproduces_the_first_run()
    {
        StochasticRelativeStrengthIndex stochRsi = new(3, 4, 2, 2);
        List<(decimal K, decimal D, bool Initialized)> first = [];
        foreach (decimal close in Series.Closes)
        {
            stochRsi.UpdateRaw(close);
            first.Add((stochRsi.ValueK, stochRsi.ValueD, stochRsi.IsInitialized));
        }

        stochRsi.Reset();
        Assert.False(stochRsi.HasInputs);
        Assert.False(stochRsi.IsInitialized);
        Assert.Equal(0m, stochRsi.ValueK);
        Assert.Equal(0m, stochRsi.ValueD);

        for (int i = 0; i < Series.Closes.Length; i++)
        {
            stochRsi.UpdateRaw(Series.Closes[i]);
            Assert.Equal(first[i], (stochRsi.ValueK, stochRsi.ValueD, stochRsi.IsInitialized));
        }
    }
}
