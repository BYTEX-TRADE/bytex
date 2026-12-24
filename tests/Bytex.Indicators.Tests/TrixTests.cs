using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// TRIX = 100 * (EMA3(today) / EMA3(yesterday) - 1), where EMA3 is three EMAs of the same
// period applied in succession, each seeded with its first input. The stages settle on bars
// period, 2 * period - 1 and 3 * period - 2, so the first change is bar 3 * period - 1.
public class TrixTests
{
    [Fact]
    public void The_starter_example_gives_twelve_and_a_half_on_the_first_valid_bar()
    {
        // Period 3, alpha = 1/2. Seven closes of 8 leave every stage at 8. A close of 16
        // takes the stages to 12, 10 and 9, and 100 * (9 / 8 - 1) = 12.5. Bar 8 is
        // 3 * 3 - 1, the first valid observation.
        Trix trix = new(3);

        for (int i = 0; i < 7; i++)
        {
            trix.UpdateRaw(8m);
            Assert.True(trix.HasInputs);
            Assert.False(trix.IsInitialized, $"input #{i + 1}");
            Assert.Equal(0m, trix.Value);
        }

        trix.UpdateRaw(16m);

        Assert.True(trix.IsInitialized);
        Assert.Equal(12.5m, trix.Value);
    }

    [Fact]
    public void The_next_bar_continues_from_the_same_stages()
    {
        // Continuing the example with another 16: the stages go 12 -> 14, 10 -> 12 and
        // 9 -> 10.5, so TRIX is 100 * (10.5 / 9 - 1) = 16.666...
        Trix trix = new(3);
        for (int i = 0; i < 7; i++)
        {
            trix.UpdateRaw(8m);
        }

        trix.UpdateRaw(16m);
        trix.UpdateRaw(16m);

        Assert.True(trix.IsInitialized);
        Check.Close(100m * (10.5m / 9m - 1m), trix.Value);
    }

    [Fact]
    public void A_constant_series_gives_zero_once_initialized()
    {
        Trix trix = new(4);
        for (int i = 0; i < 20; i++)
        {
            trix.UpdateRaw(19.99m);
        }

        Assert.True(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);
    }

    [Fact]
    public void A_period_of_one_is_the_one_bar_percentage_change_from_the_second_bar()
    {
        // Alpha is 1, so every stage is the latest close and TRIX is the plain change.
        // The first valid bar is 3 * 1 - 1 = 2.
        Trix trix = new(1);

        trix.UpdateRaw(50m);
        Assert.False(trix.IsInitialized);

        trix.UpdateRaw(75m);
        Assert.True(trix.IsInitialized);
        Assert.Equal(50m, trix.Value);

        trix.UpdateRaw(75m);
        Assert.Equal(0m, trix.Value);

        trix.UpdateRaw(30m);
        Assert.Equal(-60m, trix.Value);
    }

    [Fact]
    public void A_zero_previous_triple_ema_does_not_initialize_the_indicator()
    {
        // (x - 0) / 0 is undefined; the engine must neither throw nor pretend to have a value.
        Trix trix = new(1);
        trix.UpdateRaw(0m);

        trix.UpdateRaw(5m);

        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);

        trix.UpdateRaw(10m); // previous triple EMA is now 5
        Assert.True(trix.IsInitialized);
        Assert.Equal(100m, trix.Value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_period_below_one_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Trix(period));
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
            Assert.False(trix.IsInitialized);
        }

        trix.UpdateRaw(16m);
        Assert.True(trix.IsInitialized);
        Assert.Equal(12.5m, trix.Value);
    }
}
