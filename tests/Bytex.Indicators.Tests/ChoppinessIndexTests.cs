using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// CHOP = 100 * log10(sum of N true ranges / (highest high - lowest low over N)) / log10(N).
// The first input's true range is H - L. Expected values below were worked out apart from the engine.
public class ChoppinessIndexTests
{
    // The logarithm is taken in double, which holds about 15 significant digits.
    private const decimal LogTolerance = 0.000000001m;

    [Fact]
    public void A_one_way_move_reads_zero()
    {
        // TR = 1, 1; range = 3 - 1 = 2; ratio 1.
        ChoppinessIndex chop = new(2);
        chop.Update(2m, 1m, 2m);
        chop.Update(3m, 2m, 3m);

        Check.Close(0m, chop.Value, LogTolerance);
    }

    [Fact]
    public void Retracing_the_same_range_reads_one_hundred()
    {
        // TR = 2, 2; range = 2; ratio 2 = period.
        ChoppinessIndex chop = new(2);
        chop.Update(2m, 0m, 1m);
        chop.Update(2m, 0m, 1m);

        Check.Close(100m, chop.Value, LogTolerance);
    }

    [Fact]
    public void A_gap_before_the_window_can_take_the_value_above_one_hundred()
    {
        // Third bar: TR = 10 (the gap), 1; range = 1; 100 * log2(11).
        ChoppinessIndex chop = new(2);
        chop.Update(10m, 9m, 10m);
        chop.Update(20m, 19m, 20m);
        chop.Update(20m, 19m, 20m);

        Check.Close(345.9431618637m, chop.Value, LogTolerance);
    }

    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        ChoppinessIndex chop = new(3);
        (decimal High, decimal Low, decimal Close, decimal Expected)[] rows =
        [
            (10m, 8m, 9m, 0m),
            (11m, 9m, 10m, 0m),
            (15m, 13m, 14m, 22.8756250839m), // 9 / 7
            (14m, 12m, 13m, 36.9070246429m), // 9 / 6
            (9m, 8m, 8.5m, 49.0615757981m), // 12 / 7
        ];

        foreach ((decimal high, decimal low, decimal close, decimal expected) in rows)
        {
            chop.Update(Make.Bar(high, low, close));
            Check.Close(expected, chop.Value, LogTolerance);
        }
    }

    [Fact]
    public void A_window_with_no_range_reads_one_hundred()
    {
        ChoppinessIndex chop = new(3);
        for (int i = 0; i < 3; i++)
        {
            chop.UpdateRaw(50m);
        }

        Assert.True(chop.IsInitialized);
        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void It_stays_at_zero_until_the_window_is_full()
    {
        ChoppinessIndex chop = new(3);
        chop.Update(10m, 8m, 9m);
        chop.Update(11m, 9m, 10m);

        Assert.True(chop.HasInputs);
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);
    }

    [Fact]
    public void Reset_forgets_the_previous_close()
    {
        ChoppinessIndex chop = new(2);
        chop.Update(1000m, 999m, 1000m);
        chop.Reset();
        chop.Update(2m, 1m, 2m);
        chop.Update(3m, 2m, 3m);

        Check.Close(0m, chop.Value, LogTolerance);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(14)]
    public void Values_match_the_naive_reference_on_the_bar_series(int period)
    {
        decimal?[] want = Reference.Choppiness(Series.Bars, period);
        ChoppinessIndex chop = new(period);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            chop.Update(Make.Bar(Series.Bars[i]));
            Assert.Equal(want[i].HasValue, chop.IsInitialized);
            if (want[i] is { } expected)
            {
                Check.Close(expected, chop.Value, LogTolerance);
            }
        }
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    public void A_period_below_two_is_refused(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChoppinessIndex(period));
    }
}
