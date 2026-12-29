using Bytex.Core.Model;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Chande & Kroll Stochastic RSI:
//   1. Wilder RSI(rsiPeriod) produces its first initialized value on bar (rsiPeriod + 1).
//   2. Over the last stochPeriod initialized RSI values:
//        Raw = (RSI - min(RSI)) / (max(RSI) - min(RSI)) * 100   (50 when max == min).
//   3. %K = SMA(kPeriod) of Raw; %D = SMA(dPeriod) of initialized %K values.
//   4. First textbook %D exists at bar (rsiPeriod + stochPeriod + kPeriod + dPeriod - 2).
public class StochasticRsiTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // Parameters: rsiPeriod = 2, stochPeriod = 3, kPeriod = 2, dPeriod = 2.
        // Prices: 10, 12, 11, 13, 12, 16, 15
        //
        // Bar  Close  Delta  Wilder avgG  Wilder avgL  RSI (100*avgG/(avgG+avgL))
        //  1   10     -      -            -            (seed close)
        //  2   12     +2     2            0            (warming RSI)
        //  3   11     -1     2/2 = 1      1/2 = 0.5    1 / 1.5 * 100 = 200/3  (66.666666...)  [RSI #1]
        //  4   13     +2     (1+2)/2=1.5  (0.5+0)/2=.25 1.5/1.75*100 = 600/7  (85.714285...)  [RSI #2]
        //  5   12     -1     (1.5+0)/2=.75 (.25+1)/2=.625 .75/1.375*100 = 600/11 (54.545454...) [RSI #3]
        //  6   16     +4     (.75+4)/2=2.375 (.625+0)/2=.3125 2.375/2.6875*100 = 3800/43 (88.372093...) [RSI #4]
        //  7   15     -1     (2.375+0)/2=1.1875 (.3125+1)/2=.65625 1.1875/1.84375*100 = 3800/59 (64.406779...) [RSI #5]
        //
        // Stoch window (size 3) of initialized RSIs:
        //  Bar 5: window = {200/3, 600/7, 600/11}, curr = 600/11 = min  -> Raw = 0
        //  Bar 6: window = {600/7, 600/11, 3800/43}, curr = 3800/43 = max -> Raw = 100
        //         %K = SMA(2) of {0, 100} = 50
        //  Bar 7: window = {600/11, 3800/43, 3800/59}, min = 600/11, max = 3800/43, curr = 3800/59
        //         Raw = ((3800/59) - (600/11)) / ((3800/43) - (600/11)) * 100
        //         %K = (100 + Raw_7) / 2
        //         %D = (50 + %K_7) / 2
        decimal rsiMin7 = 600m / 11m;
        decimal rsiMax7 = 3800m / 43m;
        decimal rsiCurr7 = 3800m / 59m;
        decimal expectedRaw7 = (rsiCurr7 - rsiMin7) / (rsiMax7 - rsiMin7) * 100m;
        decimal expectedK7 = (100m + expectedRaw7) / 2m;
        decimal expectedD7 = (50m + expectedK7) / 2m;

        StochasticRsi stochRsi = new(rsiPeriod: 2, stochPeriod: 3, kPeriod: 2, dPeriod: 2);

        decimal[] closes = [10m, 12m, 11m, 13m, 12m, 16m, 15m];
        for (int i = 0; i < 4; i++)
        {
            stochRsi.UpdateRaw(closes[i]);
            Assert.False(stochRsi.IsInitialized, $"bar {i + 1}");
        }

        // Bar 5: first RawValue (0)
        stochRsi.UpdateRaw(closes[4]);
        Assert.False(stochRsi.IsInitialized);
        Check.Close(0m, stochRsi.RawValue);

        // Bar 6: RawValue = 100, %K = 50 (first initialized %K, %D needs 2)
        stochRsi.UpdateRaw(closes[5]);
        Assert.False(stochRsi.IsInitialized);
        Check.Close(100m, stochRsi.RawValue);
        Check.Close(50m, stochRsi.ValueK);
        Check.Close(50m, stochRsi.Value);

        // Bar 7: fully initialized (2 + 3 + 2 + 2 - 2 = 7)
        stochRsi.UpdateRaw(closes[6]);
        Assert.True(stochRsi.IsInitialized);
        Check.Close(expectedRaw7, stochRsi.RawValue, 0.0000000001m);
        Check.Close(expectedK7, stochRsi.ValueK, 0.0000000001m);
        Check.Close(expectedK7, stochRsi.Value, 0.0000000001m);
        Check.Close(expectedD7, stochRsi.ValueD, 0.0000000001m);
    }

    [Theory]
    [InlineData(14, 14, 3, 3)]
    [InlineData(5, 4, 3, 2)]
    [InlineData(7, 5, 1, 1)]
    [InlineData(3, 6, 2, 4)]
    public void From_the_first_textbook_value_on_all_lines_match_the_naive_reference(
        int rsiPeriod,
        int stochPeriod,
        int kPeriod,
        int dPeriod)
    {
        (decimal?[] raw, decimal?[] k, decimal?[] d) = Reference.StochRsi(Series.Closes, rsiPeriod, stochPeriod, kPeriod, dPeriod);
        StochasticRsi stochRsi = new(rsiPeriod, stochPeriod, kPeriod, dPeriod);

        for (int i = 0; i < Series.Closes.Length; i++)
        {
            stochRsi.UpdateRaw(Series.Closes[i]);
            if (raw[i] is { } expectedRaw)
            {
                Check.Close(expectedRaw, stochRsi.RawValue, 0.0000000001m, because: $"Raw, index {i}");
            }

            if (k[i] is { } expectedK)
            {
                Check.Close(expectedK, stochRsi.ValueK, 0.0000000001m, because: $"%K, index {i}");
                Check.Close(expectedK, stochRsi.Value, 0.0000000001m, because: $"Value, index {i}");
            }

            if (d[i] is { } expectedD)
            {
                Assert.True(stochRsi.IsInitialized, $"should be initialized at index {i}");
                Check.Close(expectedD, stochRsi.ValueD, 0.0000000001m, because: $"%D, index {i}");
            }
            else
            {
                Assert.False(stochRsi.IsInitialized, $"initialized prematurely at index {i}");
            }
        }
    }

    [Fact]
    public void Flat_rising_and_falling_series_report_the_midpoint_instead_of_dividing_by_zero()
    {
        // Constant prices, strictly rising prices (RSI=100), and strictly falling prices (RSI=0) all produce
        // a zero-range RSI window, which must report the 50 midpoint rather than dividing by zero.
        decimal[][] degenerateSeries =
        [
            Enumerable.Repeat(100m, 15).ToArray(),
            Enumerable.Range(1, 15).Select(i => 100m + i).ToArray(),
            Enumerable.Range(1, 15).Select(i => 200m - i).ToArray(),
        ];

        foreach (decimal[] prices in degenerateSeries)
        {
            StochasticRsi stochRsi = new(rsiPeriod: 3, stochPeriod: 3, kPeriod: 2, dPeriod: 2);
            foreach (decimal price in prices)
            {
                stochRsi.UpdateRaw(price);
            }

            Assert.True(stochRsi.IsInitialized);
            Assert.Equal(50m, stochRsi.RawValue);
            Assert.Equal(50m, stochRsi.ValueK);
            Assert.Equal(50m, stochRsi.ValueD);
        }
    }

    [Fact]
    public void Outputs_stay_bounded_between_zero_and_one_hundred()
    {
        StochasticRsi stochRsi = new(rsiPeriod: 4, stochPeriod: 4, kPeriod: 3, dPeriod: 3);
        foreach (Ohlcv bar in Series.Bars)
        {
            stochRsi.Update(Make.Bar(bar));
            if (stochRsi.IsInitialized)
            {
                Assert.InRange(stochRsi.RawValue, 0m, 100m);
                Assert.InRange(stochRsi.ValueK, 0m, 100m);
                Assert.InRange(stochRsi.ValueD, 0m, 100m);
                Assert.Equal(stochRsi.ValueK, stochRsi.Value);
            }
        }

        Assert.True(stochRsi.IsInitialized);
    }

    [Fact]
    public void Unsmoothed_mode_equals_raw_value()
    {
        StochasticRsi stochRsi = new(rsiPeriod: 5, stochPeriod: 5, kPeriod: 1, dPeriod: 1);
        foreach (decimal close in Series.Closes)
        {
            stochRsi.UpdateRaw(close);
            if (stochRsi.IsInitialized)
            {
                Assert.Equal(stochRsi.RawValue, stochRsi.ValueK);
                Assert.Equal(stochRsi.RawValue, stochRsi.ValueD);
            }
        }

        Assert.True(stochRsi.IsInitialized);
    }

    [Fact]
    public void PriceType_selects_the_quote_side()
    {
        StochasticRsi bid = new(rsiPeriod: 2, stochPeriod: 2, kPeriod: 1, dPeriod: 1, priceType: PriceType.Bid);
        StochasticRsi ask = new(rsiPeriod: 2, stochPeriod: 2, kPeriod: 1, dPeriod: 1, priceType: PriceType.Ask);

        // Bid rises then dips (low RSI after high RSI -> 0), while Ask falls then rallies (high RSI after low RSI -> 100).
        (decimal Bid, decimal Ask)[] quotes =
        [
            (10m, 20m),
            (12m, 18m),
            (14m, 16m),
            (11m, 19m),
        ];

        foreach ((decimal b, decimal a) in quotes)
        {
            bid.Update(Make.Quote(bid: b, ask: a));
            ask.Update(Make.Quote(bid: b, ask: a));
        }

        Assert.True(bid.IsInitialized);
        Assert.True(ask.IsInitialized);
        Assert.Equal(0m, bid.ValueK);
        Assert.Equal(100m, ask.ValueK);
    }

    [Fact]
    public void Reset_clears_all_internal_windows_and_replays_identically()
    {
        StochasticRsi stochRsi = new(rsiPeriod: 4, stochPeriod: 4, kPeriod: 2, dPeriod: 2);
        List<(bool Init, decimal Raw, decimal K, decimal D)> first = [];
        foreach (decimal close in Series.Closes)
        {
            stochRsi.UpdateRaw(close);
            first.Add((stochRsi.IsInitialized, stochRsi.RawValue, stochRsi.ValueK, stochRsi.ValueD));
        }

        stochRsi.Reset();

        Assert.False(stochRsi.HasInputs);
        Assert.False(stochRsi.IsInitialized);
        Assert.Equal(0m, stochRsi.RawValue);
        Assert.Equal(0m, stochRsi.ValueK);
        Assert.Equal(0m, stochRsi.ValueD);
        Assert.Equal(0m, stochRsi.Value);

        for (int i = 0; i < Series.Closes.Length; i++)
        {
            stochRsi.UpdateRaw(Series.Closes[i]);
            Assert.Equal(first[i], (stochRsi.IsInitialized, stochRsi.RawValue, stochRsi.ValueK, stochRsi.ValueD));
        }
    }
}
