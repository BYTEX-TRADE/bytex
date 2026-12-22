using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Choppiness Index: 100 * log10(sum(TR, N) / (max(H, N) - min(L, N))) / log10(N) for N >= 2.
// First bar TR = H - L; subsequent bars TR = max(H - L, |H - prevClose|, |L - prevClose|).
// When the rolling high-low range is zero (completely flat prices), Value returns 0.
public class ChoppinessIndexTests
{
    [Fact]
    public void Exact_reference_cases_at_period_two()
    {
        // Trending bars (2,1,2), (3,2,3):
        // TR1 = 1, TR2 = max(1, |3-2|, |2-2|) = 1 => sumTR = 2, range = 3 - 1 = 2 => ratio = 1 => 0.
        ChoppinessIndex trending = new(2);
        trending.Update(Make.Bar(high: 2m, low: 1m, close: 2m));
        Assert.True(trending.HasInputs);
        Assert.False(trending.IsInitialized);
        Assert.Equal(0m, trending.Value);

        trending.Update(Make.Bar(high: 3m, low: 2m, close: 3m));
        Assert.True(trending.IsInitialized);
        Check.Close(0m, trending.Value);

        // Choppy identical bars (2,0,1), (2,0,1):
        // TR1 = 2, TR2 = max(2, |2-1|, |0-1|) = 2 => sumTR = 4, range = 2 - 0 = 2 => ratio = 2 => 100.
        ChoppinessIndex choppy = new(2);
        choppy.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        choppy.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        Assert.True(choppy.IsInitialized);
        Check.Close(100m, choppy.Value);
    }

    [Fact]
    public void Values_match_independent_reference_with_gaps_and_rolling_window()
    {
        // Period = 3
        // Bar 0: (10, 8, 9)   TR = 2
        // Bar 1: (12, 9, 11)  TR = max(3, |12-9|, |9-9|) = 3
        // Bar 2: (15, 11, 14) TR = max(4, |15-11|, |11-11|) = 4
        //   Window [0..2]: sumTR = 9, maxH = 15, minL = 8, range = 7
        //   Expected = 100 * log10(9 / 7) / log10(3)
        // Bar 3: (11, 9, 10)  gap down: TR = max(2, |11-14|, |9-14|) = 5
        //   Window [1..3]: sumTR = 3 + 4 + 5 = 12, maxH = 15, minL = 9, range = 6
        //   Expected = 100 * log10(12 / 6) / log10(3) = 100 * log10(2) / log10(3)
        ChoppinessIndex chop = new(3);
        (decimal High, decimal Low, decimal Close)[] bars =
        [
            (10m, 8m, 9m),
            (12m, 9m, 11m),
            (15m, 11m, 14m),
            (11m, 9m, 10m),
        ];

        double expectedBar2 = 100.0 * Math.Log10(9.0 / 7.0) / Math.Log10(3.0);
        double expectedBar3 = 100.0 * Math.Log10(2.0) / Math.Log10(3.0);

        chop.Update(Make.Bar(bars[0].High, bars[0].Low, bars[0].Close));
        Assert.False(chop.IsInitialized);
        chop.Update(Make.Bar(bars[1].High, bars[1].Low, bars[1].Close));
        Assert.False(chop.IsInitialized);

        chop.Update(Make.Bar(bars[2].High, bars[2].Low, bars[2].Close));
        Assert.True(chop.IsInitialized);
        Check.Close((decimal)expectedBar2, chop.Value);

        chop.Update(Make.Bar(bars[3].High, bars[3].Low, bars[3].Close));
        Assert.True(chop.IsInitialized);
        Check.Close((decimal)expectedBar3, chop.Value);
    }

    [Fact]
    public void Flat_zero_range_window_returns_zero_without_throwing()
    {
        ChoppinessIndex chop = new(4);
        for (int i = 0; i < 6; i++)
        {
            chop.Update(Make.Bar(high: 100m, low: 100m, close: 100m));
        }

        Assert.True(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);
    }

    [Theory]
    [InlineData(-5)]
    [InlineData(0)]
    [InlineData(1)]
    public void Period_below_two_is_rejected(int invalidPeriod)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChoppinessIndex(invalidPeriod));
    }

    [Fact]
    public void Reset_restores_initial_state_and_reproduces_identical_results()
    {
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        decimal firstRun = chop.Value;
        Assert.True(chop.IsInitialized);

        chop.Reset();
        Assert.False(chop.HasInputs);
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        Assert.False(chop.IsInitialized);
        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        Assert.True(chop.IsInitialized);
        Assert.Equal(firstRun, chop.Value);
    }

    [Fact]
    public void Factory_creates_CHOP_with_default_and_custom_period()
    {
        BuiltinIndicatorFactory factory = new();

        ChoppinessIndex def = Assert.IsType<ChoppinessIndex>(factory.Create("CHOP", new Dictionary<string, string>()));
        Assert.Equal(ChoppinessIndex.DefaultPeriod, def.Period);
        Assert.Equal("CHOP(14)", def.Name);

        ChoppinessIndex custom = Assert.IsType<ChoppinessIndex>(factory.Create("chop", new Dictionary<string, string> { ["period"] = "7" }));
        Assert.Equal(7, custom.Period);
        Assert.Equal("CHOP(7)", custom.Name);
    }
}
