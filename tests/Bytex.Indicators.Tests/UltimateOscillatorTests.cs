using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Hand-computed: periods 2/3/4. BP = close - min(low, prevClose),
// TR = max(high, prevClose) - min(low, prevClose).
// Bar 1 (H10 L10 C10): seed only, no sample.
// Bar 2 (H12 L9  C11): BP = 11-9 = 2,  TR = 12-9 = 3.
// Bar 3 (H11 L8  C8):  BP = 8-8 = 0,   TR = 11-8 = 3.
// Bar 4 (H10 L9  C10): prevClose 8 gaps below the low:
//                      BP = 10-8 = 2,  TR = 10-8 = 2.
// Bar 5 (H13 L10 C13): BP = 13-10 = 3, TR = 13-10 = 3.
//   avg2 = 5/5 = 1, avg3 = 5/8, avg4 = 7/11,
//   UO = 100*(4 + 2*(5/8) + 7/11)/7 = 6475/77 = 84.090909...
// Bar 6 (H12 L11 C11): prevClose 13 gaps above the high:
//                      BP = 11-11 = 0, TR = 13-11 = 2.
//   avg2 = 3/5, avg3 = 5/7, avg4 = 5/10 = 0.5,
//   UO = 100*(4*(3/5) + 2*(5/7) + 0.5)/7 = 3030/49 = 61.836734...
public class UltimateOscillatorTests
{
    [Fact]
    public void Values_match_hand_computed_table()
    {
        UltimateOscillator uo = new(shortPeriod: 2, mediumPeriod: 3, longPeriod: 4);
        uo.Update(Make.Bar(high: 10m, low: 10m, close: 10m));
        uo.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        uo.Update(Make.Bar(high: 11m, low: 8m, close: 8m));
        uo.Update(Make.Bar(high: 10m, low: 9m, close: 10m));
        Assert.False(uo.IsInitialized);
        Assert.Equal(0m, uo.Value);

        uo.Update(Make.Bar(high: 13m, low: 10m, close: 13m));
        Assert.True(uo.IsInitialized);
        Check.Close(6475m / 77m, uo.Value);

        uo.Update(Make.Bar(high: 12m, low: 11m, close: 11m));
        Check.Close(3030m / 49m, uo.Value);
    }

    [Fact]
    public void Flat_market_reads_the_midpoint_and_defaults_initialize_on_bar_29()
    {
        UltimateOscillator uo = new();
        for (int i = 0; i < 28; i++)
        {
            uo.Update(Make.Bar(high: 100m, low: 100m, close: 100m));
        }

        Assert.False(uo.IsInitialized);
        uo.Update(Make.Bar(high: 100m, low: 100m, close: 100m));
        Assert.True(uo.IsInitialized);
        Assert.Equal(50m, uo.Value);
        Assert.Equal("ULTOSC(7,14,28)", uo.Name);
    }

    [Fact]
    public void Raw_values_are_flat_bars()
    {
        // Rising by 1 each bar: BP = TR = 1, every average is 1, UO = 100.
        UltimateOscillator uo = new(shortPeriod: 1, mediumPeriod: 2, longPeriod: 3);
        foreach (decimal price in new[] { 10m, 11m, 12m, 13m })
        {
            uo.UpdateRaw(price);
        }

        Assert.True(uo.IsInitialized);
        Assert.Equal(100m, uo.Value);
    }

    [Fact]
    public void Invalid_periods_rejected_and_reset_forgets()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new UltimateOscillator(0, 14, 28));
        Assert.Throws<ArgumentOutOfRangeException>(() => new UltimateOscillator(7, 7, 28));
        Assert.Throws<ArgumentOutOfRangeException>(() => new UltimateOscillator(7, 14, 14));
        Assert.Throws<ArgumentOutOfRangeException>(() => new UltimateOscillator(28, 14, 7));
        UltimateOscillator uo = new(shortPeriod: 2, mediumPeriod: 3, longPeriod: 4);
        uo.Update(Make.Bar(high: 13m, low: 10m, close: 13m));
        uo.Reset();
        Assert.False(uo.HasInputs);
        Assert.False(uo.IsInitialized);
        Assert.Equal(0m, uo.Value);
    }
}
