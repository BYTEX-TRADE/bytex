using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

public class ChoppinessIndexTests
{
    [Fact]
    public void Pure_linear_trend_gives_zero_at_period_two()
    {
        // sum(TR) = (2 - 1) + max(3 - 2, |3 - 2|, |2 - 2|) = 1 + 1 = 2
        // highestHigh - lowestLow = 3 - 1 = 2 -> ratio = 1 -> 100 * log10(1) / log10(2) = 0
        ChoppinessIndex chop = new(2);

        chop.Update(Make.Bar(high: 2m, low: 1m, close: 2m));
        Assert.True(chop.HasInputs);
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        chop.Update(Make.Bar(high: 3m, low: 2m, close: 3m));
        Assert.True(chop.IsInitialized);
        Check.Close(0m, chop.Value, 1e-12m);
    }

    [Fact]
    public void Identical_overlapping_bars_give_one_hundred_at_period_two()
    {
        // sum(TR) = 2 + 2 = 4, highestHigh - lowestLow = 2 - 0 = 2
        // ratio = 2 -> 100 * log10(2) / log10(2) = 100
        ChoppinessIndex chop = new(2);

        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        Assert.False(chop.IsInitialized);

        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        Assert.True(chop.IsInitialized);
        Check.Close(100m, chop.Value, 1e-12m);
    }

    [Fact]
    public void Multi_bar_rolling_window_matches_independent_reference_values()
    {
        // Independently verified with textbook formula 100 * log10(sum(TR) / (HH - LL)) / log10(4)
        // across trending bars, sideways consolidation, and an upward gap bar.
        (decimal High, decimal Low, decimal Close, decimal? Expected)[] series =
        [
            (102.0m, 100.0m, 101.5m, null),
            (104.0m, 101.0m, 103.5m, null),
            (106.0m, 103.0m, 105.0m, null),
            (108.0m, 104.5m, 107.5m, 26.178097802851m),
            (107.0m, 104.0m, 104.5m, 44.654239804174m),
            (106.5m, 103.5m, 106.0m, 68.925581162686m),
            (106.0m, 103.0m, 103.5m, 68.925581162686m),
            (112.0m, 109.0m, 111.0m, 50.000000000000m),
        ];

        ChoppinessIndex chop = new(4);

        foreach ((decimal high, decimal low, decimal close, decimal? expected) in series)
        {
            chop.Update(Make.Bar(high: high, low: low, close: close));
            if (expected is null)
            {
                Assert.False(chop.IsInitialized);
                Assert.Equal(0m, chop.Value);
            }
            else
            {
                Assert.True(chop.IsInitialized);
                Check.Close(expected.Value, chop.Value, 1e-9m);
            }
        }
    }

    [Fact]
    public void Flat_bars_with_zero_price_range_return_zero()
    {
        ChoppinessIndex chop = new(5);
        for (int i = 0; i < 10; i++)
        {
            chop.Update(Make.Bar(high: 50m, low: 50m, close: 50m));
        }

        Assert.True(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);
    }

    [Fact]
    public void Raw_monotonic_values_give_zero_and_oscillating_values_give_positive_choppiness()
    {
        ChoppinessIndex chop = new(3);
        chop.UpdateRaw(10m);
        chop.UpdateRaw(12m);
        chop.UpdateRaw(15m); // TRs: 0, 2, 3 -> sum=5, range=15-10=5 -> ratio=1 -> 0
        Assert.True(chop.IsInitialized);
        Check.Close(0m, chop.Value, 1e-12m);

        chop.UpdateRaw(12m); // window highs/lows: 12,15,12 -> range=3; TRs: 2,3,3 -> sum=8 -> 100*log10(8/3)/log10(3)
        Check.Close(89.278926071437m, chop.Value, 1e-9m);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-14)]
    public void A_period_below_two_is_rejected(int period)
    {
        ArgumentOutOfRangeException ex = Assert.Throws<ArgumentOutOfRangeException>(() => new ChoppinessIndex(period));
        Assert.Equal("period", ex.ParamName);
    }

    [Fact]
    public void Reset_forgets_previous_close_and_replays_identically()
    {
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 1002m, low: 1000m, close: 1001m));
        chop.Update(Make.Bar(high: 1002m, low: 1000m, close: 1001m));
        Assert.True(chop.IsInitialized);

        chop.Reset();

        Assert.False(chop.HasInputs);
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        // If the old close (1001) leaked across Reset(), bar 1's TR would be 999 instead of 1.
        chop.Update(Make.Bar(high: 2m, low: 1m, close: 2m));
        Assert.False(chop.IsInitialized);
        chop.Update(Make.Bar(high: 3m, low: 2m, close: 3m));
        Assert.True(chop.IsInitialized);
        Check.Close(0m, chop.Value, 1e-12m);
    }

    [Fact]
    public void Default_period_matches_independent_reference_values_across_a_downward_gap()
    {
        // ChoppinessIndex() uses DefaultPeriod = 14. Bar 8 gaps down (high 49890 < previous close 50140),
        // so its true range is 50140 - 49720 = 420, not the 170 high-low range.
        // Expected values were computed independently in Python from
        // 100 * log10(sum(TR) / (HH - LL)) / log10(14) over the trailing 14 bars.
        (decimal High, decimal Low, decimal Close)[] bars =
        [
            (50120m, 49980m, 50050m),
            (50180m, 50020m, 50150m),
            (50240m, 50100m, 50200m),
            (50260m, 50120m, 50160m),
            (50220m, 50080m, 50110m),
            (50190m, 50040m, 50170m),
            (50230m, 50110m, 50140m),
            (49890m, 49720m, 49780m),
            (49860m, 49680m, 49820m),
            (49940m, 49760m, 49800m),
            (49910m, 49740m, 49890m),
            (49960m, 49820m, 49850m),
            (49930m, 49790m, 49910m),
            (50010m, 49860m, 49980m),
            (50060m, 49920m, 50030m),
            (50040m, 49900m, 49940m),
        ];
        decimal[] expected = [53.337876172395m, 53.337876172395m, 53.016752910090m];

        ChoppinessIndex chop = new();
        Assert.Equal(14, chop.Period);
        Assert.Equal(ChoppinessIndex.DefaultPeriod, chop.Period);
        Assert.Equal("CHOP(14)", chop.Name);

        for (int i = 0; i < bars.Length; i++)
        {
            (decimal high, decimal low, decimal close) = bars[i];
            if (i == 7)
            {
                Assert.True(high < bars[i - 1].Close, "bar 8 must gap below the previous close");
            }

            chop.Update(Make.Bar(high: high, low: low, close: close));
            if (i < ChoppinessIndex.DefaultPeriod - 1)
            {
                Assert.False(chop.IsInitialized);
                Assert.Equal(0m, chop.Value);
            }
            else
            {
                Assert.True(chop.IsInitialized);
                Check.Close(expected[i - (ChoppinessIndex.DefaultPeriod - 1)], chop.Value, 1e-9m);
            }
        }
    }
}
