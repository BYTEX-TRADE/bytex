using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// TRIX = 100 * (E3[t] / E3[t-1] - 1), where E3 is the third of three EMAs of the same period run in series.
// Each EMA is the engine's: seeded with its first input, alpha = 2 / (N + 1).
public class TrixTests
{
    [Fact]
    public void Seven_eights_then_a_sixteen_give_twelve_and_a_half_percent()
    {
        // Period 3 gives alpha = 1/2. Seven closes of 8 hold all three EMAs at 8. The 16 then moves them to
        // 12 = (16 + 8) / 2, 10 = (12 + 8) / 2 and 9 = (10 + 8) / 2. The third went from 8 to 9: 100 * (9/8 - 1).
        Trix trix = new(3);

        foreach (decimal close in new[] { 8m, 8m, 8m, 8m, 8m, 8m, 8m })
        {
            trix.UpdateRaw(close);
            Assert.Equal(0m, trix.Value);
        }

        trix.UpdateRaw(16m);

        Assert.True(trix.IsInitialized);
        Assert.Equal(12.5m, trix.Value);
    }

    [Fact]
    public void A_hand_computed_series_with_alpha_one_half()
    {
        // Period 3, inputs 8 16 8 16:
        //   E1: 8, 12, 10, 13
        //   E2: 8, 10, 10, 11.5
        //   E3: 8, 9, 9.5, 10.5
        // The first reading is on input 4 (N + 1): 100 * (10.5 / 9.5 - 1).
        Trix trix = new(3);

        foreach (decimal close in new[] { 8m, 16m, 8m })
        {
            trix.UpdateRaw(close);
            Assert.False(trix.IsInitialized);
        }

        trix.UpdateRaw(16m);

        Assert.True(trix.IsInitialized);
        Check.Close(100m * (10.5m / 9.5m - 1m), trix.Value, tolerance: 0.0000000000000000000001m);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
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
    public void Before_N_plus_one_inputs_the_value_is_zero_and_the_indicator_is_not_initialized()
    {
        Trix trix = new(4);

        foreach (decimal v in new[] { 10m, 20m, 30m, 40m })
        {
            trix.UpdateRaw(v);
            Assert.True(trix.HasInputs);
            Assert.False(trix.IsInitialized);
            Assert.Equal(0m, trix.Value);
        }

        trix.UpdateRaw(50m);

        Assert.True(trix.IsInitialized);
        Assert.True(trix.Value > 0m);
    }

    [Fact]
    public void A_constant_series_gives_zero()
    {
        Trix trix = new(5);

        for (int i = 0; i < 30; i++)
        {
            trix.UpdateRaw(42m);
        }

        Assert.True(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);
    }

    [Fact]
    public void Rising_prices_read_positive_and_falling_prices_negative()
    {
        Trix rising = new(5);
        Trix falling = new(5);

        for (int i = 1; i <= 40; i++)
        {
            rising.UpdateRaw(100m + i);
            falling.UpdateRaw(200m - i);
        }

        Assert.True(rising.Value > 0m);
        Assert.True(falling.Value < 0m);
    }

    [Fact]
    public void A_previous_third_stage_of_zero_gives_no_reading()
    {
        // Zero inputs hold all three stages at zero, so there is nothing to take a percentage of. As with ROC,
        // no reading is produced; the first non-zero previous value gives the first one.
        Trix trix = new(2);

        foreach (decimal v in new[] { 0m, 0m, 0m, 0m })
        {
            trix.UpdateRaw(v);
            Assert.False(trix.IsInitialized);
            Assert.Equal(0m, trix.Value);
        }

        trix.UpdateRaw(9m);
        Assert.False(trix.IsInitialized, "the previous third stage was still zero");

        trix.UpdateRaw(9m);
        Assert.True(trix.IsInitialized);
        Assert.True(trix.Value > 0m);
    }

    [Fact]
    public void After_a_reset_it_behaves_like_a_new_instance()
    {
        decimal[] closes = Series.Closes;
        Trix used = new(6);
        foreach (decimal close in closes)
        {
            used.UpdateRaw(close);
        }

        used.Reset();
        Trix fresh = new(6);

        Assert.False(used.HasInputs);
        Assert.False(used.IsInitialized);
        Assert.Equal(0m, used.Value);
        foreach (decimal close in closes)
        {
            used.UpdateRaw(close);
            fresh.UpdateRaw(close);
            Assert.Equal(fresh.IsInitialized, used.IsInitialized);
            Assert.Equal(fresh.Value, used.Value);
        }
    }
}
