using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// TRIX = 100 * (EMA3 today / EMA3 yesterday - 1), where EMA3 is the third of three successive
// EMAs of equal period, each seeded with its first observation. With period 3 the EMA weight is
// 1/2, so the stages can be followed by hand: seven closes of 8 leave every stage at 8, and a
// close of 16 then moves them to 12, 10 and 9.
public class TrixTests
{
    [Fact]
    public void The_starter_example_gives_twelve_and_a_half_percent()
    {
        Trix trix = new(3);
        for (int i = 0; i < 7; i++)
        {
            trix.UpdateRaw(8m);
        }

        trix.UpdateRaw(16m);

        Assert.True(trix.IsInitialized);
        Assert.Equal(12.5m, trix.Value);
    }

    [Fact]
    public void A_fall_of_the_same_shape_gives_the_mirror_value()
    {
        // Seven closes of 16 leave every stage at 16; a close of 8 moves them to 12, 14 and 15,
        // and 100 * (15 / 16 - 1) = -6.25.
        Trix trix = new(3);
        for (int i = 0; i < 7; i++)
        {
            trix.UpdateRaw(16m);
        }

        trix.UpdateRaw(8m);

        Assert.True(trix.IsInitialized);
        Assert.Equal(-6.25m, trix.Value);
    }

    [Fact]
    public void Before_the_third_stage_has_seen_a_full_period_the_value_is_zero()
    {
        Trix trix = new(3);

        trix.UpdateRaw(8m);
        Assert.True(trix.HasInputs);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);

        trix.UpdateRaw(8m);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);

        // The third input completes the period for every stage; a constant series has no change.
        trix.UpdateRaw(8m);
        Assert.True(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);
    }

    [Fact]
    public void A_period_of_one_is_the_one_period_rate_of_change()
    {
        // Every EMA stage passes its input through, so TRIX(1) compares consecutive prices.
        // The first input has no predecessor, so it cannot initialize the indicator.
        Trix trix = new(1);
        decimal[] inputs = Series.Parse("50 75 75 30");
        decimal[] want = Series.Parse("50 0 -60");

        trix.UpdateRaw(inputs[0]);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);

        for (int i = 1; i < inputs.Length; i++)
        {
            trix.UpdateRaw(inputs[i]);
            Assert.True(trix.IsInitialized);
            Check.Close(want[i - 1], trix.Value, because: $"input #{i + 1}");
        }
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
            else
            {
                Assert.Equal(0m, trix.Value);
            }
        }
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
        // Period 3, weight 1/2: closes 0, 0, 0, 10, 10 move the stages to (5, 2.5, 1.25) and
        // then (7.5, 5, 3.125), so the first defined change is 100 * (3.125 / 1.25 - 1) = 150.
        Trix trix = new(3);
        foreach (decimal v in new[] { 0m, 0m, 0m, 10m })
        {
            trix.UpdateRaw(v);
            Assert.False(trix.IsInitialized);
            Assert.Equal(0m, trix.Value);
        }

        trix.UpdateRaw(10m);
        Assert.True(trix.IsInitialized);
        Assert.Equal(150m, trix.Value);
    }

    [Fact]
    public void A_period_below_one_is_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Trix(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Trix(-1));
    }

    [Fact]
    public void Trades_contribute_their_price()
    {
        Trix trix = new(1);

        trix.Update(Make.Trade(price: 200m));
        trix.Update(Make.Trade(price: 250m));

        Assert.Equal(25m, trix.Value);
    }

    [Fact]
    public void Reset_forgets_every_stage()
    {
        Trix trix = new(3);
        for (int i = 0; i < 7; i++)
        {
            trix.UpdateRaw(8m);
        }

        trix.UpdateRaw(16m);
        Assert.Equal(12.5m, trix.Value);

        trix.Reset();

        Assert.False(trix.HasInputs);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);

        for (int i = 0; i < 7; i++)
        {
            trix.UpdateRaw(8m);
        }

        trix.UpdateRaw(16m);
        Assert.True(trix.IsInitialized);
        Assert.Equal(12.5m, trix.Value);
    }
}
