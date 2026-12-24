using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Williams %R = (highest high - close) / (highest high - lowest low) * -100 over the period's bars, in [-100, 0].
// A flat window (highest high == lowest low) is reported as the -50 midpoint, mirroring Stochastics' flat %K of 50.
public class WilliamsPercentRTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // period = 4
        // bar  H   L   C    HH  LL  range  %R = (HH - C) / (HH - LL) * -100
        // 1    15  12  14
        // 2    18  10  12
        // 3    20  14  19
        // 4    16  13  14   20  10  10     (20 - 14) / 10 * -100 = -60
        // 5    17  12  16   20  10  10     (20 - 16) / 10 * -100 = -40
        // 6    22  15  22   22  12  10     (22 - 22) / 10 * -100 = 0
        // 7    21  11  11   22  11  11     (22 - 11) / 11 * -100 = -100
        // 8    30  10  20   30  10  20     (30 - 20) / 20 * -100 = -50
        (decimal High, decimal Low, decimal Close)[] bars =
        [
            (15m, 12m, 14m),
            (18m, 10m, 12m),
            (20m, 14m, 19m),
            (16m, 13m, 14m),
            (17m, 12m, 16m),
            (22m, 15m, 22m),
            (21m, 11m, 11m),
            (30m, 10m, 20m),
        ];
        decimal[] expectedFromBar4 = [-60m, -40m, 0m, -100m, -50m];

        WilliamsPercentR williams = new(4);
        for (int i = 0; i < bars.Length; i++)
        {
            williams.Update(Make.Bar(bars[i].High, bars[i].Low, bars[i].Close));
            Assert.True(williams.HasInputs, $"after bar {i + 1}");
            if (i < 3)
            {
                Assert.False(williams.IsInitialized, $"after {i + 1} bars");
            }
            else
            {
                Assert.True(williams.IsInitialized, $"after {i + 1} bars");
                Check.Close(expectedFromBar4[i - 3], williams.Value, because: $"bar {i + 1}");
            }
        }
    }

    [Theory]
    [InlineData(4)]
    [InlineData(14)]
    public void From_the_first_textbook_value_values_match_the_naive_reference(int period)
    {
        decimal?[] expected = Reference.WilliamsR(Series.Bars, period);
        WilliamsPercentR williams = new(period);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            williams.Update(Make.Bar(Series.Bars[i]));
            if (expected[i] is { } value)
            {
                Assert.True(williams.IsInitialized, $"not initialized at index {i}");
                Check.Close(value, williams.Value, because: $"index {i}");
                Assert.InRange(williams.Value, -100m, 0m);
            }
            else
            {
                Assert.False(williams.IsInitialized, $"initialized early at index {i}");
            }
        }
    }

    [Fact]
    public void It_is_not_initialized_before_period_bars()
    {
        WilliamsPercentR williams = new(4);
        for (int i = 1; i <= 3; i++)
        {
            williams.Update(Make.Bar(high: 10m + i, low: 9m, close: 10m));
            Assert.True(williams.HasInputs);
            Assert.False(williams.IsInitialized, $"after {i} bars");
        }

        williams.Update(Make.Bar(high: 14m, low: 9m, close: 10m));
        Assert.True(williams.IsInitialized);
    }

    [Fact]
    public void A_close_on_the_high_gives_zero_and_a_close_on_the_low_gives_minus_one_hundred()
    {
        WilliamsPercentR williams = new(1);

        williams.Update(Make.Bar(high: 10m, low: 5m, close: 10m));
        Assert.True(williams.IsInitialized);
        Assert.Equal(0m, williams.Value);

        williams.Update(Make.Bar(high: 10m, low: 5m, close: 5m));
        Assert.Equal(-100m, williams.Value);
    }

    [Fact]
    public void A_flat_window_gives_the_neutral_midpoint_instead_of_dividing_by_zero()
    {
        WilliamsPercentR williams = new(3);
        for (int i = 0; i < 3; i++)
        {
            williams.Update(Make.Bar(high: 100m, low: 100m, close: 100m));
        }

        Assert.True(williams.IsInitialized);
        Assert.Equal(-50m, williams.Value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-25)]
    public void A_period_below_one_is_rejected(int period)
    {
        ArgumentOutOfRangeException error = Assert.Throws<ArgumentOutOfRangeException>(() => new WilliamsPercentR(period));
        Assert.Equal("period", error.ParamName);
    }

    [Fact]
    public void Reset_forgets_old_extremes_and_the_window()
    {
        WilliamsPercentR williams = new(4);
        for (int i = 0; i < 4; i++)
        {
            williams.Update(Make.Bar(high: 1000m, low: 1m, close: 500m));
        }

        Assert.True(williams.IsInitialized);

        williams.Reset();

        Assert.False(williams.HasInputs);
        Assert.False(williams.IsInitialized);
        Assert.Equal(0m, williams.Value);

        for (int i = 0; i < 4; i++)
        {
            williams.Update(Make.Bar(high: 20m, low: 10m, close: 20m));
        }

        Assert.True(williams.IsInitialized);
        Assert.Equal(0m, williams.Value); // 0, not about -98 if the old 1..1000 range had survived
    }

    [Fact]
    public void It_refuses_inputs_that_carry_no_high_and_low()
    {
        WilliamsPercentR williams = new();

        Assert.Throws<NotSupportedException>(() => williams.UpdateRaw(10m));
        Assert.Throws<NotSupportedException>(() => williams.Update(Make.Quote(bid: 10m, ask: 11m)));
        Assert.Throws<NotSupportedException>(() => williams.Update(Make.Trade(price: 10m)));
        Assert.False(williams.HasInputs);
    }
}
