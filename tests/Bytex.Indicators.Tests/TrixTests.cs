using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// TRIX: 100 * (EMA3_t / EMA3_{t-1} - 1), where EMA3 is the third of three chained EMAs of the same period, each seeded
// with its first input (the engine's EMA convention). The first valid reading is on input period + 1.
public class TrixTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // Period 3, alpha = 0.5. Seven 8s leave all three EMAs at 8. The 16 then gives EMA1 = 12, EMA2 = 10, EMA3 = 9,
        // so TRIX = 100 * (9 / 8 - 1) = 12.5.
        Trix trix = new(3);
        decimal[] inputs = [8m, 8m, 8m, 8m, 8m, 8m, 8m, 16m];

        for (int i = 0; i < 3; i++)
        {
            trix.UpdateRaw(inputs[i]);
            Assert.False(trix.IsInitialized, $"after {i + 1} inputs");
        }

        for (int i = 3; i < 7; i++)
        {
            trix.UpdateRaw(inputs[i]);
            Assert.True(trix.IsInitialized, $"after {i + 1} inputs");
            Assert.Equal(0m, trix.Value);
        }

        trix.UpdateRaw(inputs[7]);

        Assert.True(trix.IsInitialized);
        Assert.Equal(12.5m, trix.Value);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(7)]
    [InlineData(15)]
    public void Values_match_the_naive_reference_on_a_long_series(int period)
    {
        decimal[] closes = Series.Closes;
        decimal?[] want = Reference.Trix(closes, period);
        Trix trix = new(period);

        for (int i = 0; i < closes.Length; i++)
        {
            trix.UpdateRaw(closes[i]);
            Assert.Equal(want[i].HasValue, trix.IsInitialized);
            if (want[i] is { } expected)
            {
                Check.Close(expected, trix.Value, because: $"index {i}");
            }
        }
    }

    [Fact]
    public void It_becomes_initialized_on_exactly_the_period_plus_one_th_input()
    {
        Trix trix = new(4);

        for (int i = 1; i <= 4; i++)
        {
            trix.UpdateRaw(10m + i);
            Assert.True(trix.HasInputs);
            Assert.False(trix.IsInitialized, $"after {i} inputs");
            Assert.Equal(0m, trix.Value);
        }

        trix.UpdateRaw(30m);

        Assert.True(trix.IsInitialized);
        Assert.NotEqual(0m, trix.Value);
    }

    [Fact]
    public void A_constant_series_gives_zero_once_initialized()
    {
        Trix trix = new(4);
        for (int i = 0; i < 12; i++)
        {
            trix.UpdateRaw(19.99m);
        }

        Assert.True(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);
    }

    [Fact]
    public void A_zero_previous_third_stage_ema_reads_zero_and_is_not_initialized()
    {
        // The third EMA is seeded with the first value, so inputs of zero leave it at zero: there is no percentage
        // change to report from zero. It becomes initialized once a positive third-stage value is the previous one.
        Trix trix = new(2);
        trix.UpdateRaw(0m);
        trix.UpdateRaw(0m);
        trix.UpdateRaw(0m);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);

        trix.UpdateRaw(10m);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);

        trix.UpdateRaw(10m);
        Assert.True(trix.IsInitialized);
        Assert.True(trix.Value > 0m);
    }

    [Fact]
    public void A_period_below_one_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Trix(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Trix(-3));
    }

    [Fact]
    public void Reset_returns_the_indicator_to_a_fresh_state()
    {
        Trix trix = new(3);
        foreach (decimal value in Series.Closes)
        {
            trix.UpdateRaw(value);
        }

        trix.Reset();

        Assert.False(trix.HasInputs);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);
        Assert.Equal("TRIX(3)", trix.Name);
        Assert.Equal(3, trix.Period);

        Trix replayed = new(3);
        foreach (decimal value in Series.Closes)
        {
            replayed.UpdateRaw(value);
            trix.UpdateRaw(value);
            Assert.Equal(replayed.IsInitialized, trix.IsInitialized);
            Assert.Equal(replayed.Value, trix.Value);
        }
    }
}
