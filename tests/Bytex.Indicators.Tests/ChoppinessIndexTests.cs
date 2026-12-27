using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

public class ChoppinessIndexTests
{
    // Independent double-precision reference values were computed with Python's math.log10
    // (100 * log10(sum(TR) / (highestHigh - lowestLow)) / log10(period)).
    private const decimal LogTolerance = 0.000000000001m;

    [Fact]
    public void Trending_bars_at_period_two_produce_zero()
    {
        // (high, low, close) = (2,1,2), (3,2,3):
        // TR = [1, 1], sum(TR) = 2; highestHigh - lowestLow = 3 - 1 = 2; ratio = 1 => 100 * log10(1) / log10(2) = 0.
        ChoppinessIndex chop = new(2);

        chop.Update(2m, 1m, 2m);
        Assert.True(chop.HasInputs);
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        chop.Update(3m, 2m, 3m);
        Assert.True(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);
    }

    [Fact]
    public void Identical_oscillating_bars_at_period_two_produce_one_hundred()
    {
        // Two repetitions of (2,0,1):
        // TR = [2, 2], sum(TR) = 4; highestHigh - lowestLow = 2 - 0 = 2; ratio = 2 => 100 * log10(2) / log10(2) = 100.
        ChoppinessIndex chop = new(2);

        chop.Update(2m, 0m, 1m);
        Assert.False(chop.IsInitialized);

        chop.Update(2m, 0m, 1m);
        Assert.True(chop.IsInitialized);
        Check.Close(100m, chop.Value, LogTolerance);
    }

    [Fact]
    public void Multi_bar_series_matches_independently_computed_reference_values()
    {
        (decimal High, decimal Low, decimal Close, bool Initialized, decimal Expected)[] series =
        [
            (105m, 100m, 103m, false, 0m),
            (108m, 102m, 107m, false, 0m),
            (106m, 101m, 102m, false, 0m),
            (110m, 103m, 109m, true, 66.096404744368115m),
            (115m, 108m, 114m, true, 47.376629005293225m),
            (114m, 107m, 108m, true, 50.000000000000000m),
            (112m, 106m, 111m, true, 61.119621066822404m),
            (118m, 110m, 117m, true, 61.119621066822404m),
        ];

        ChoppinessIndex chop = new(4);
        foreach ((decimal h, decimal l, decimal c, bool expectedInit, decimal expectedVal) in series)
        {
            chop.Update(Make.Bar(open: c, high: h, low: l, close: c));
            Assert.Equal(expectedInit, chop.IsInitialized);
            Check.Close(expectedVal, chop.Value, LogTolerance);
        }
    }

    [Fact]
    public void True_range_incorporates_previous_close_on_price_gaps()
    {
        // Bar 0: (10, 9, 9.5) -> TR = 1.0
        // Bar 1: (15, 13, 14) -> gap up from prevClose 9.5 -> TR = max(2.0, |15-9.5|, |13-9.5|) = 5.5
        // Bar 2: (16, 14, 15.5) -> TR = 2.0
        // sum(TR) = 8.5, range = 16 - 9 = 7.0 => 100 * log10(8.5 / 7.0) / log10(3) = 17.672842042968615
        ChoppinessIndex chop = new(3);

        chop.Update(10m, 9m, 9.5m);
        chop.Update(15m, 13m, 14m);
        chop.Update(16m, 14m, 15.5m);

        Assert.True(chop.IsInitialized);
        Check.Close(17.672842042968615m, chop.Value, LogTolerance);
    }

    [Fact]
    public void Flat_zero_range_bars_return_zero_and_recover_when_range_expands()
    {
        ChoppinessIndex chop = new(3);

        for (int i = 0; i < 4; i++)
        {
            chop.UpdateRaw(100m);
        }

        Assert.True(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        // Once price moves, the window recovers cleanly without stale state.
        chop.Update(102m, 100m, 102m);
        chop.Update(104m, 102m, 104m);
        chop.Update(106m, 104m, 106m);
        Assert.Equal(0m, chop.Value);
    }

    [Fact]
    public void Reset_clears_all_rolling_state_and_reproduces_exact_outputs()
    {
        ChoppinessIndex chop = new(3);

        chop.Update(10m, 9m, 9.5m);
        chop.Update(15m, 13m, 14m);
        chop.Update(16m, 14m, 15.5m);
        decimal firstRun = chop.Value;

        chop.Reset();
        Assert.False(chop.HasInputs);
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        chop.Update(10m, 9m, 9.5m);
        chop.Update(15m, 13m, 14m);
        chop.Update(16m, 14m, 15.5m);
        Assert.Equal(firstRun, chop.Value);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    [InlineData(-5)]
    public void Period_below_two_is_rejected(int period)
    {
        ArgumentOutOfRangeException ex = Assert.Throws<ArgumentOutOfRangeException>(() => new ChoppinessIndex(period));
        Assert.Equal("period", ex.ParamName);
    }
}
