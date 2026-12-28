using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// TRIX = 100 * (EMA3 today / EMA3 yesterday - 1), where EMA3 is the third of
// three successive EMAs of equal period, each seeded with its first input.
public class TrixTests
{
    [Fact]
    public void Seven_eights_then_sixteen_gives_twelve_point_five_at_period_three()
    {
        // Period 3 means alpha = 1/2. After seven 8s every stage sits at 8.
        // The 16 moves the stages to 12, 10 and 9, so TRIX = 100 * (9/8 - 1).
        Trix trix = new(3);
        for (int i = 0; i < 7; i++)
        {
            trix.UpdateRaw(8m);
        }

        Assert.True(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);
        Assert.Equal(8m, trix.TripleEma);

        trix.UpdateRaw(16m);

        Assert.Equal(9m, trix.TripleEma);
        Assert.Equal(12.5m, trix.Value);
    }

    [Fact]
    public void Values_match_a_hand_computed_table_at_period_three()
    {
        // Continuing the series above by hand (alpha = 1/2 at every stage):
        // input 16: stages 14, 12, 10.5  -> 100 * (10.5/9 - 1)    = 16.666...
        // input 8:  stages 11, 11.5, 11  -> 100 * (11/10.5 - 1)   = 4.7619...
        Trix trix = new(3);
        for (int i = 0; i < 7; i++)
        {
            trix.UpdateRaw(8m);
        }

        trix.UpdateRaw(16m);
        trix.UpdateRaw(16m);
        Assert.Equal(10.5m, trix.TripleEma);
        Check.Close(50m / 3m, trix.Value);

        trix.UpdateRaw(8m);
        Assert.Equal(11m, trix.TripleEma);
        Check.Close(100m / 21m, trix.Value);
    }

    [Fact]
    public void The_first_valid_observation_is_the_period_plus_one_th_input()
    {
        // The third stage initializes on the period-th input, and a change
        // needs one more input to compare against.
        Trix trix = new(3);

        foreach (decimal v in new[] { 10m, 20m, 30m })
        {
            trix.UpdateRaw(v);
            Assert.True(trix.HasInputs);
            Assert.False(trix.IsInitialized);
            Assert.Equal(0m, trix.Value);
        }

        trix.UpdateRaw(40m);

        Assert.True(trix.IsInitialized);
    }

    [Fact]
    public void Period_one_reproduces_the_one_period_rate_of_change()
    {
        // Alpha is 1, so every stage equals the input and TRIX is plain ROC(1).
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
    public void A_constant_series_gives_zero()
    {
        Trix trix = new(4);
        for (int i = 0; i < 12; i++)
        {
            trix.UpdateRaw(19.99m);
        }

        Assert.True(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);
        Assert.Equal(19.99m, trix.TripleEma);
    }

    [Fact]
    public void A_zero_previous_triple_ema_does_not_initialize_the_indicator()
    {
        // (x - 0) / 0 is undefined; the engine must neither throw nor pretend
        // to have a value. Period 3, alpha 1/2: after four 0s the stages are
        // 0; a 10 moves them to 5, 2.5, 1.25 against a previous 0; the next
        // 10 moves them to 7.5, 5, 3.125, and 100 * (3.125/1.25 - 1) = 150.
        Trix trix = new(3);
        for (int i = 0; i < 4; i++)
        {
            trix.UpdateRaw(0m);
        }

        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);

        trix.UpdateRaw(10m);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);
        Assert.Equal(1.25m, trix.TripleEma);

        trix.UpdateRaw(10m);
        Assert.True(trix.IsInitialized);
        Assert.Equal(150m, trix.Value);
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
    public void Trades_contribute_their_price()
    {
        Trix trix = new(1);

        trix.Update(Make.Trade(price: 200m));
        trix.Update(Make.Trade(price: 250m));

        Assert.Equal(25m, trix.Value);
    }

    [Fact]
    public void Reset_forgets_the_stages()
    {
        Trix trix = new(1);
        trix.UpdateRaw(1m);
        trix.UpdateRaw(2m);
        Assert.Equal(100m, trix.Value);

        trix.Reset();

        Assert.False(trix.HasInputs);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);
        Assert.Equal(0m, trix.TripleEma);

        trix.UpdateRaw(10m);
        Assert.False(trix.IsInitialized);
        trix.UpdateRaw(11m);
        Assert.Equal(10m, trix.Value);
    }
}
