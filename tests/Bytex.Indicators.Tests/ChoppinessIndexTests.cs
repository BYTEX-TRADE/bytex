using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Independent verification of the Choppiness Index (CHOP):
//   CHOP = 100 * log10(sum(TR, period) / (highestHigh(period) - lowestLow(period))) / log10(period)
// First input uses high - low for TR; subsequent inputs use previous close even after that bar leaves the window.
// Zero price range over the window reports 0.
public class ChoppinessIndexTests
{
    [Fact]
    public void Period_two_pure_trend_gives_zero_and_pure_chop_gives_one_hundred()
    {
        // Straight trend: TR = [1, 1], sum(TR) = 2, HH - LL = 3 - 1 = 2, ratio = 1 -> 100 * log10(1) / log10(2) = 0.
        ChoppinessIndex trending = new(2);
        trending.Update(2m, 1m, 2m);
        Assert.True(trending.HasInputs);
        Assert.False(trending.IsInitialized);
        Assert.Equal(0m, trending.Value);

        trending.Update(3m, 2m, 3m);
        Assert.True(trending.IsInitialized);
        Assert.Equal(0m, trending.Value);

        // Identical overlapping bars: TR = [2, 2], sum(TR) = 4, HH - LL = 2 - 0 = 2, ratio = 2 -> 100 * log10(2) / log10(2) = 100.
        ChoppinessIndex choppy = new(2);
        choppy.Update(2m, 0m, 1m);
        Assert.False(choppy.IsInitialized);

        choppy.Update(2m, 0m, 1m);
        Assert.True(choppy.IsInitialized);
        Assert.Equal(100m, choppy.Value);
    }

    [Fact]
    public void Period_three_matches_independently_computed_values_with_gaps_and_eviction()
    {
        // Independently verified values (Python math.log10):
        // Bar 0: (105, 100, 102) -> TR = 5
        // Bar 1: (112, 106, 110) -> gap up:   TR = max(6, |112-102|=10, |106-102|=4) = 10
        // Bar 2: (108, 103, 104) -> gap down: TR = max(5, |108-110|=2,  |103-110|=7) = 7
        //   Window [0..2]: sum(TR)=22, HH=112, LL=100, range=12, ratio=11/6 -> 55.172858507268
        // Bar 3: (106, 101, 105) -> TR = max(5, 2, 3) = 5
        //   Window [1..3]: Bar 0 evicted, Bar 1 keeps TR=10 from Bar 0's close!
        //   sum(TR)=22, HH=112, LL=101, range=11, ratio=2 -> 100*log10(2)/log10(3) = 63.092975357146
        // Bar 4: (115, 107, 114) -> TR = max(8, 10, 2) = 10
        //   Window [2..4]: sum(TR)=22, HH=115, LL=101, range=14, ratio=11/7 -> 41.141458948272
        ChoppinessIndex chop = new(3);

        chop.Update(Make.Bar(105m, 100m, 102m));
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        chop.Update(Make.Bar(112m, 106m, 110m));
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        chop.Update(Make.Bar(108m, 103m, 104m));
        Assert.True(chop.IsInitialized);
        Check.Close(55.172858507268m, chop.Value, 1e-10m, "bar 3");

        chop.Update(Make.Bar(106m, 101m, 105m));
        Check.Close(63.092975357146m, chop.Value, 1e-10m, "bar 4 (exact 100 * log_3(2))");

        chop.Update(Make.Bar(115m, 107m, 114m));
        Check.Close(41.141458948272m, chop.Value, 1e-10m, "bar 5");
    }

    [Fact]
    public void Default_period_fourteen_matches_independent_reference_series()
    {
        (decimal High, decimal Low, decimal Close)[] bars =
        [
            (102m, 98m, 100m),
            (104m, 99m, 103m),
            (105m, 101m, 102m),
            (103m, 97m, 98m),
            (101m, 96m, 100m),
            (106m, 99m, 105m),
            (108m, 103m, 107m),
            (107m, 102m, 103m),
            (105m, 100m, 101m),
            (104m, 98m, 99m),
            (102m, 97m, 101m),
            (106m, 100m, 104m),
            (109m, 103m, 108m),
            (110m, 105m, 106m),
            (108m, 102m, 104m),
            (112m, 104m, 111m),
        ];

        ChoppinessIndex chop = new();
        Assert.Equal(ChoppinessIndex.DefaultPeriod, chop.Period);
        Assert.Equal("CHOP(14)", chop.Name);

        for (int i = 0; i < 13; i++)
        {
            chop.Update(bars[i].High, bars[i].Low, bars[i].Close);
            Assert.False(chop.IsInitialized);
        }

        chop.Update(bars[13].High, bars[13].Low, bars[13].Close);
        Assert.True(chop.IsInitialized);
        Check.Close(63.091003931758m, chop.Value, 1e-10m, "bar 14");

        chop.Update(bars[14].High, bars[14].Low, bars[14].Close);
        Check.Close(64.101525635205m, chop.Value, 1e-10m, "bar 15");

        chop.Update(bars[15].High, bars[15].Low, bars[15].Close);
        Check.Close(60.508694233635m, chop.Value, 1e-10m, "bar 16");
    }

    [Fact]
    public void Zero_price_range_reports_zero_without_throwing()
    {
        // Completely flat series: sum(TR) = 0 and range = 0.
        ChoppinessIndex flat = new(3);
        for (int i = 0; i < 5; i++)
        {
            flat.Update(100m, 100m, 100m);
        }

        Assert.True(flat.IsInitialized);
        Assert.Equal(0m, flat.Value);

        // Gap into flat window: sum(TR) > 0 (from gap off previous bar's close) while HH - LL == 0.
        ChoppinessIndex gapFlat = new(3);
        gapFlat.Update(90m, 90m, 90m);
        gapFlat.Update(100m, 100m, 100m);
        gapFlat.Update(100m, 100m, 100m);
        gapFlat.Update(100m, 100m, 100m);

        Assert.True(gapFlat.IsInitialized);
        Assert.Equal(0m, gapFlat.Value);
    }

    [Fact]
    public void Raw_updates_follow_high_low_close_equals_value()
    {
        ChoppinessIndex chop = new(3);
        // Monotonic raw prices: TR = [0, 1, 1], sum(TR) = 2, HH - LL = 102 - 100 = 2 -> ratio = 1 -> 0.
        chop.UpdateRaw(100m);
        chop.UpdateRaw(101m);
        chop.UpdateRaw(102m);
        Assert.True(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        // Reversal back to 100: window [101, 102, 100], TR = [1, 1, 2], sum(TR) = 4, range = 2, ratio = 2 -> 100*log_3(2).
        chop.UpdateRaw(100m);
        Check.Close(63.092975357146m, chop.Value, 1e-10m, "raw reversal");
    }

    [Fact]
    public void Reset_restores_initial_state_and_replays_identically()
    {
        ChoppinessIndex chop = new(3);
        (decimal H, decimal L, decimal C)[] bars =
        [
            (105m, 100m, 102m),
            (112m, 106m, 110m),
            (108m, 103m, 104m),
            (106m, 101m, 105m),
        ];

        foreach ((decimal h, decimal l, decimal c) in bars)
        {
            chop.Update(h, l, c);
        }

        decimal firstRun = chop.Value;
        chop.Reset();

        Assert.False(chop.HasInputs);
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        foreach ((decimal h, decimal l, decimal c) in bars)
        {
            chop.Update(h, l, c);
        }

        Assert.True(chop.IsInitialized);
        Assert.Equal(firstRun, chop.Value);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-14)]
    public void Period_below_two_is_refused(int period)
    {
        ArgumentOutOfRangeException ex = Assert.Throws<ArgumentOutOfRangeException>(() => new ChoppinessIndex(period));
        Assert.Equal("period", ex.ParamName);
    }

    [Fact]
    public void Factory_creates_choppiness_index_case_insensitively_and_rejects_period_one()
    {
        BuiltinIndicatorFactory factory = new();

        ChoppinessIndex lower = Assert.IsType<ChoppinessIndex>(factory.Create("chop", new Dictionary<string, string> { ["period"] = "5" }));
        Assert.Equal(5, lower.Period);
        Assert.Equal("CHOP(5)", lower.Name);

        Assert.Throws<ArgumentOutOfRangeException>(() => factory.Create("CHOP", new Dictionary<string, string> { ["period"] = "1" }));
    }
}
