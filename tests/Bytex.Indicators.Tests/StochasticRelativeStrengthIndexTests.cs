using Bytex.Core.Model;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Stochastic RSI (Chande and Kroll, 1994): 100 * (RSI - lowest RSI) / (highest RSI - lowest RSI) over the last L readings.
// The RSI is Wilder's, so its first reading is on input N + 1 and the first Stochastic RSI on input N + L.
public class StochasticRelativeStrengthIndexTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // N = 2, L = 3. Wilder sums S = S * 1/2 + move, seeded with the first two moves; RSI = 100 * G / (G + L).
        // close   10   12   10    14      12      13
        // move         +2   -2    +4      -2      +1
        // G                  2     5     5/2     9/4
        // L                  2     1     5/2     5/4
        // RSI               50   250/3    50    450/7
        // Input 5: range 50..250/3, latest 50      -> 0
        // Input 6: range 50..250/3, latest 450/7   -> 100 * (100/7) / (100/3) = 300/7
        StochasticRelativeStrengthIndex stochRsi = new(2, 3);
        foreach (decimal close in new[] { 10m, 12m, 10m, 14m })
        {
            stochRsi.UpdateRaw(close);
            Assert.True(stochRsi.HasInputs);
            Assert.False(stochRsi.IsInitialized);
            Assert.Equal(0m, stochRsi.Value);
        }

        stochRsi.UpdateRaw(12m);
        Assert.True(stochRsi.IsInitialized);
        Check.Close(0m, stochRsi.Value);

        stochRsi.UpdateRaw(13m);
        Check.Close(300m / 7m, stochRsi.Value);
    }

    [Theory]
    [InlineData(2, 3)]
    [InlineData(5, 9)]
    [InlineData(9, 5)]
    [InlineData(14, 14)]
    public void Values_match_the_naive_reference_on_a_long_series(int period, int lookback)
    {
        decimal[] closes = Series.Closes;
        decimal?[] rsi = Reference.RsiWilder(closes, period);
        StochasticRelativeStrengthIndex stochRsi = new(period, lookback);

        for (int i = 0; i < closes.Length; i++)
        {
            stochRsi.UpdateRaw(closes[i]);
            bool ready = i >= period + lookback - 1;
            Assert.Equal(ready, stochRsi.IsInitialized);
            if (ready)
            {
                decimal[] window = rsi[(i - lookback + 1)..(i + 1)].Select(v => v!.Value).ToArray();
                decimal expected = 100m * (window[^1] - window.Min()) / (window.Max() - window.Min());
                Check.Close(expected, stochRsi.Value, because: $"index {i}");
                Assert.InRange(stochRsi.Value, 0m, 100m);
            }
        }
    }

    [Theory]
    [InlineData(0)] // never moves: RSI 50 throughout
    [InlineData(1)] // only rises: RSI 100 throughout
    [InlineData(-1)] // only falls: RSI 0 throughout
    public void An_RSI_that_does_not_move_reads_fifty(int step)
    {
        StochasticRelativeStrengthIndex stochRsi = new(3, 4);
        for (int i = 0; i < 20; i++)
        {
            stochRsi.UpdateRaw(100m + step * i);
        }

        Assert.True(stochRsi.IsInitialized);
        Assert.Equal(50m, stochRsi.Value);
    }

    [Fact]
    public void Old_RSI_readings_leave_the_range()
    {
        // The crash gives the lowest RSI. While it is in the window a pause reads above zero; once it has left, every
        // remaining reading is the same held RSI, so the range is flat.
        StochasticRelativeStrengthIndex stochRsi = new(2, 3);
        foreach (decimal close in new[] { 100m, 101m, 102m, 50m, 60m, 60m })
        {
            stochRsi.UpdateRaw(close);
        }

        Assert.Equal(100m, stochRsi.Value);
        stochRsi.UpdateRaw(60m);
        Assert.Equal(50m, stochRsi.Value);
    }

    [Fact]
    public void A_lookback_of_one_has_no_range_and_reads_fifty()
    {
        StochasticRelativeStrengthIndex stochRsi = new(2, 1);
        foreach (decimal close in new[] { 10m, 12m, 10m, 14m })
        {
            stochRsi.UpdateRaw(close);
        }

        Assert.True(stochRsi.IsInitialized);
        Assert.Equal(50m, stochRsi.Value);
    }

    [Fact]
    public void Each_period_is_refused_under_its_own_name()
    {
        Assert.Equal("rsiPeriod", Assert.Throws<ArgumentOutOfRangeException>(() => new StochasticRelativeStrengthIndex(0, 3)).ParamName);
        Assert.Equal("lookback", Assert.Throws<ArgumentOutOfRangeException>(() => new StochasticRelativeStrengthIndex(14, 0)).ParamName);
        Assert.Equal("lookback", Assert.Throws<ArgumentOutOfRangeException>(() => new StochasticRelativeStrengthIndex(14, -2)).ParamName);
    }

    [Fact]
    public void Quotes_use_the_requested_side()
    {
        // The bid replays the hand-computed closes; the ask only rises and would read 50.
        StochasticRelativeStrengthIndex stochRsi = new(2, 3, PriceType.Bid);
        decimal ask = 20m;
        foreach (decimal bid in new[] { 10m, 12m, 10m, 14m, 12m, 13m })
        {
            stochRsi.Update(Make.Quote(bid: bid, ask: ask++));
        }

        Check.Close(300m / 7m, stochRsi.Value);
    }

    [Fact]
    public void Reset_forgets_the_RSI_and_the_range()
    {
        StochasticRelativeStrengthIndex stochRsi = new(2, 3);
        foreach (decimal close in new[] { 500m, 1m, 900m, 3m, 700m, 2m })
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
