using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// TRIX = 100 * (EMA3 today / EMA3 yesterday - 1), where EMA3 is the third of three
// successive EMAs of equal period, each seeded with its first input (Engine EMA seed).
public class TrixTests
{
    [Fact]
    public void Starter_vector_matches_the_hand_computed_value()
    {
        // Period 3, alpha = 1/2. Seven closes of 8 leave all three EMAs at 8.
        // The close of 16 then gives EMA1 = 12, EMA2 = 10, EMA3 = 9, and the
        // previous EMA3 was 8, so TRIX = 100 * (9/8 - 1) = 12.5.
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
    public void Period_two_matches_a_hand_computed_value()
    {
        // Period 2, alpha = 2/3. Inputs 9, 9 leave every EMA at 9. Input 18 gives
        // EMA1 = 15, EMA2 = 13, EMA3 = 9 + (2/3)(13 - 9) = 35/3, so
        // TRIX = 100 * ((35/3)/9 - 1) = 800/27.
        Trix trix = new(2);
        trix.UpdateRaw(9m);
        trix.UpdateRaw(9m);
        trix.UpdateRaw(18m);

        Check.Close(800m / 27m, trix.Value);
    }

    [Fact]
    public void First_valid_observation_is_the_period_th_input()
    {
        Trix trix = new(3);

        trix.UpdateRaw(10m);
        Assert.True(trix.HasInputs);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);

        trix.UpdateRaw(11m);
        Assert.False(trix.IsInitialized);

        trix.UpdateRaw(12m);
        Assert.True(trix.IsInitialized);
    }

    [Fact]
    public void Period_one_is_the_plain_percentage_change_from_the_second_input()
    {
        // Alpha is 1, so every EMA stage equals the input itself.
        Trix trix = new(1);
        trix.UpdateRaw(100m);
        Assert.False(trix.IsInitialized);

        trix.UpdateRaw(150m);
        Assert.True(trix.IsInitialized);
        Assert.Equal(50m, trix.Value);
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
    public void A_zero_previous_smoothed_value_reports_zero_instead_of_dividing_by_zero()
    {
        // (x - 0) / 0 is undefined; the convention is to report zero for that bar.
        Trix trix = new(3);
        trix.UpdateRaw(0m);
        trix.UpdateRaw(0m);
        trix.UpdateRaw(0m);
        Assert.True(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);

        trix.UpdateRaw(10m); // previous EMA3 is still 0
        Assert.Equal(0m, trix.Value);

        // After the 10 above, EMA1 = 5, EMA2 = 2.5, EMA3 = 1.25. Another 10 gives
        // EMA1 = 7.5, EMA2 = 5, EMA3 = 3.125, so TRIX = 100 * (3.125/1.25 - 1) = 150.
        trix.UpdateRaw(10m);
        Assert.Equal(150m, trix.Value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_period_below_one_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Trix(period));
    }

    [Fact]
    public void After_Reset_a_replay_reproduces_the_first_run()
    {
        decimal[] inputs = [8m, 8m, 8m, 8m, 8m, 8m, 8m, 16m, 16m, 4m];
        Trix trix = new(3);
        List<decimal> first = [];
        foreach (decimal input in inputs)
        {
            trix.UpdateRaw(input);
            first.Add(trix.Value);
        }

        trix.Reset();
        Assert.False(trix.HasInputs);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);

        for (int i = 0; i < inputs.Length; i++)
        {
            trix.UpdateRaw(inputs[i]);
            Assert.Equal(first[i], trix.Value);
        }
    }
}
