using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// TRIX = 100 * (ema3 / ema3 one input ago - 1), where ema3 is an EMA of an EMA of an EMA,
// each of the same period and seeded with its first input.
public class TrixTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // Period 3, so alpha = 1/2. Seven closes of 8 seed every stage at 8.
        // The 16 lifts the stages to 12, 10 and 9, so TRIX = 100 * (9/8 - 1) = 12.5.
        // A second 16 lifts them to 14, 12 and 10.5, so TRIX = 100 * (10.5/9 - 1) = 16.666...
        Trix trix = new(3);
        decimal[] values = Series.Parse("8 8 8 8 8 8 8 16 16");

        for (int i = 0; i < values.Length; i++)
        {
            trix.UpdateRaw(values[i]);
            if (i == 7)
            {
                Check.Close(12.5m, trix.Value, because: "first 16");
            }

            if (i == 8)
            {
                Check.Close(100m * (10.5m / 9m - 1m), trix.Value, because: "second 16");
            }
        }

        Assert.True(trix.IsInitialized);
    }

    [Fact]
    public void Before_a_full_period_the_indicator_is_not_initialized()
    {
        Trix trix = new(3);

        trix.UpdateRaw(10m);
        Assert.True(trix.HasInputs);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);

        trix.UpdateRaw(20m);
        Assert.False(trix.IsInitialized);

        trix.UpdateRaw(30m);
        Assert.True(trix.IsInitialized);
    }

    [Fact]
    public void A_constant_series_gives_zero()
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
    public void A_zero_previous_value_does_not_initialize_the_indicator()
    {
        // (x - 0) / 0 is undefined; the engine must neither throw nor pretend to have a value.
        Trix trix = new(3);
        trix.UpdateRaw(0m);
        trix.UpdateRaw(0m);
        trix.UpdateRaw(0m);

        trix.UpdateRaw(8m); // stages reach 4, 2, 1, but the previous third stage was 0
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);

        trix.UpdateRaw(8m); // stages reach 6, 4, 2.5 against a previous 1
        Assert.True(trix.IsInitialized);
        Assert.Equal(150m, trix.Value);
    }

    [Fact]
    public void After_the_third_stage_falls_to_zero_the_next_value_is_zero_and_uninitialized()
    {
        // Period 1 makes every stage track the input, so the third stage can
        // fall exactly to zero. The drop itself reads -100 and stays
        // initialized; the following observation has a zero previous stage,
        // so it must report zero and uninitialized instead of retaining -100.
        Trix trix = new(1);
        trix.UpdateRaw(8m);
        trix.UpdateRaw(0m);
        Assert.True(trix.IsInitialized);
        Assert.Equal(-100m, trix.Value);

        trix.UpdateRaw(8m);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);

        trix.UpdateRaw(16m); // against a previous third stage of 8 again
        Assert.True(trix.IsInitialized);
        Assert.Equal(100m, trix.Value);
    }

    [Fact]
    public void A_negative_period_is_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Trix(-1));
    }

    [Fact]
    public void A_period_of_zero_is_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Trix(0));
    }

    [Fact]
    public void Reset_forgets_the_stages()
    {
        Trix trix = new(3);
        foreach (decimal v in Series.Parse("8 8 8 8 8 8 8 16"))
        {
            trix.UpdateRaw(v);
        }

        trix.Reset();

        Assert.False(trix.HasInputs);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);

        foreach (decimal v in Series.Parse("8 8 8 8 8 8 8 16"))
        {
            trix.UpdateRaw(v);
        }

        Check.Close(12.5m, trix.Value);
    }
}
