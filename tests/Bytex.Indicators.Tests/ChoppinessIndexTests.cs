using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Choppiness Index (CHOP): 100 * log10(sum(TR, N) / (max(High, N) - min(Low, N))) / log10(N).
// First bar's TR is H - L; subsequent bars include gaps against the previous close.
public class ChoppinessIndexTests
{
    [Fact]
    public void Values_match_an_independently_computed_table_including_gaps()
    {
        // N = 3
        // Bar 1: H=10, L=8,  C=9    -> TR = 2
        // Bar 2: H=11, L=9,  C=10   -> TR = max(2, |11-9|, |9-9|) = 2
        // Bar 3: H=15, L=13, C=14   -> TR = max(2, |15-10|, |13-10|) = 5; sumTR=9, range=15-8=7
        //        CHOP = 100 * log10(9/7) / log10(3) = 22.8756256414...
        // Bar 4: H=14, L=12, C=13   -> TR = max(2, |14-14|, |12-14|) = 2; sumTR=9, range=15-9=6
        //        CHOP = 100 * log10(9/6) / log10(3) = 36.9070246428...
        // Bar 5: H=14, L=12, C=13.5 -> TR = max(2, |14-13|, |12-13|) = 2; sumTR=9, range=15-12=3
        //        CHOP = 100 * log10(9/3) / log10(3) = 100.0
        ChoppinessIndex chop = new(3);

        chop.Update(Make.Bar(10m, 8m, 9m));
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        chop.Update(Make.Bar(11m, 9m, 10m));
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        chop.Update(Make.Bar(15m, 13m, 14m));
        Assert.True(chop.IsInitialized);
        Check.Close(22.87562564m, chop.Value, tolerance: 0.0001m);

        chop.Update(Make.Bar(14m, 12m, 13m));
        Check.Close(36.90702464m, chop.Value, tolerance: 0.0001m);

        chop.Update(Make.Bar(14m, 12m, 13.5m));
        Check.Close(100m, chop.Value, tolerance: 0.0001m);
    }

    [Fact]
    public void It_becomes_initialized_on_exactly_the_Nth_bar()
    {
        ChoppinessIndex chop = new(5);
        Assert.False(chop.HasInputs);

        for (int i = 1; i <= 4; i++)
        {
            chop.Update(Make.Bar(high: 11m + i, low: 9m + i, close: 10m + i));
            Assert.True(chop.HasInputs);
            Assert.False(chop.IsInitialized, $"after {i} bars");
        }

        chop.Update(Make.Bar(high: 16m, low: 14m, close: 15m));
        Assert.True(chop.IsInitialized);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    [InlineData(-5)]
    public void Period_below_two_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChoppinessIndex(period));
    }

    [Fact]
    public void Flat_bars_without_any_range_give_zero()
    {
        ChoppinessIndex chop = new(4);
        for (int i = 0; i < 6; i++)
        {
            chop.Update(Make.Bar(high: 100m, low: 100m, close: 100m));
        }

        Assert.True(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);
    }

    [Fact]
    public void Single_value_input_is_rejected()
    {
        ChoppinessIndex chop = new(14);
        Assert.Throws<NotSupportedException>(() => chop.UpdateRaw(100m));
    }

    [Fact]
    public void Sideways_bars_score_higher_than_trending_bars()
    {
        ChoppinessIndex trending = new(10);
        ChoppinessIndex sideways = new(10);

        for (int i = 0; i < 12; i++)
        {
            decimal trendClose = 100m + i * 2m;
            trending.Update(Make.Bar(high: trendClose + 0.5m, low: trendClose - 0.5m, close: trendClose));

            decimal chopClose = (i % 2 == 0) ? 102m : 100m;
            sideways.Update(Make.Bar(high: 103m, low: 99m, close: chopClose));
        }

        Assert.True(trending.Value < 38.2m, $"expected low CHOP in trend, got {trending.Value}");
        Assert.True(sideways.Value > 61.8m, $"expected high CHOP in sideways range, got {sideways.Value}");
    }

    [Fact]
    public void Reset_clears_state_and_replays_identically()
    {
        ChoppinessIndex chop = new(4);
        (decimal H, decimal L, decimal C)[] bars =
        [
            (10m, 8m, 9m),
            (12m, 9m, 11m),
            (13m, 10m, 12m),
            (15m, 11m, 14m),
            (14m, 12m, 13m),
        ];

        foreach ((decimal h, decimal l, decimal c) in bars)
        {
            chop.Update(Make.Bar(h, l, c));
        }

        decimal firstRun = chop.Value;
        chop.Reset();

        Assert.False(chop.HasInputs);
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        foreach ((decimal h, decimal l, decimal c) in bars)
        {
            chop.Update(Make.Bar(h, l, c));
        }

        Assert.Equal(firstRun, chop.Value);
    }
}
