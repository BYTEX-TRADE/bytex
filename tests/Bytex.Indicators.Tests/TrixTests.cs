using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// TRIX = 100 * (E3(t) - E3(t-1)) / E3(t-1), where E1 = EMA(price), E2 = EMA(E1), E3 = EMA(E2),
// every stage with the same period and seeded with the first value it is handed (the DEMA convention).
// Expected values below are derived by hand from that definition, not from the implementation.
public class TrixTests
{
    [Fact]
    public void Starter_example_period_3_seven_eights_then_sixteen_gives_12_point_5()
    {
        // Seven closes of 8 leave every stage at 8. The 16 then moves the stages to
        // E1 = 12, E2 = 10, E3 = 9 (alpha = 1/2), so TRIX = 100 * (9/8 - 1) = 12.5.
        Trix trix = new(3);

        for (int i = 0; i < 7; i++)
        {
            trix.UpdateRaw(8m);
            Assert.Equal(0m, trix.Value);
        }

        trix.UpdateRaw(16m);

        Assert.True(trix.IsInitialized);
        Assert.Equal(12.5m, trix.Value);
    }

    [Fact]
    public void Period_2_matches_a_hand_computed_table()
    {
        // alpha = 2/3. Third-stage values for 10, 12, 14, 13, 16 work out to
        // 10, 286/27, 106/9, 1010/81, 9970/729 by applying the EMA recurrence
        // stage by stage; the readings are the percentage steps between them:
        // 160/27, 1600/143, 2800/477, 8800/909.
        Trix trix = new(2);
        decimal[] inputs = [10m, 12m, 14m, 13m, 16m];
        decimal[] expected = [160m / 27m, 1600m / 143m, 2800m / 477m, 8800m / 909m];

        for (int i = 0; i < inputs.Length; i++)
        {
            trix.UpdateRaw(inputs[i]);
            if (i > 0)
            {
                Check.Close(expected[i - 1], trix.Value, because: $"input #{i + 1}");
            }
        }
    }

    [Fact]
    public void Period_1_is_the_one_period_rate_of_change()
    {
        // alpha = 1, so every stage reproduces its input and TRIX is ROC(1).
        Trix trix = new(1);

        trix.UpdateRaw(10m);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);

        trix.UpdateRaw(11m);
        Assert.True(trix.IsInitialized);
        Assert.Equal(10m, trix.Value);

        trix.UpdateRaw(9.9m);
        Check.Close(-10m, trix.Value);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(14)]
    public void Values_match_a_from_scratch_reference_on_a_long_series(int period)
    {
        decimal[] closes = Series.Closes;
        decimal?[] want = Reference(closes, period);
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
    public void First_initialized_reading_is_on_input_period_plus_one()
    {
        Trix trix = new(5);

        for (int i = 0; i < 5; i++)
        {
            trix.UpdateRaw(100m + i);
            Assert.True(trix.HasInputs);
            Assert.False(trix.IsInitialized, $"after {i + 1} inputs");
        }

        trix.UpdateRaw(105m);
        Assert.True(trix.IsInitialized);
    }

    [Fact]
    public void A_constant_series_gives_zero_and_a_zero_previous_stage_reads_zero()
    {
        Trix flat = new(4);
        for (int i = 0; i < 12; i++)
        {
            flat.UpdateRaw(19.99m);
        }

        Assert.True(flat.IsInitialized);
        Assert.Equal(0m, flat.Value);

        // The third stage sits at zero until the 5 arrives; the step away from
        // zero is reported as 0 instead of dividing by the previous value.
        Trix fromZero = new(2);
        fromZero.UpdateRaw(0m);
        fromZero.UpdateRaw(0m);
        fromZero.UpdateRaw(5m);
        Assert.Equal(0m, fromZero.Value);
    }

    [Fact]
    public void Reset_returns_it_to_new_and_replay_reproduces_the_first_run()
    {
        decimal[] inputs = Series.Closes;
        Trix trix = new(6);
        List<decimal> first = [];
        foreach (decimal v in inputs)
        {
            trix.UpdateRaw(v);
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

    [Fact]
    public void Period_below_one_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Trix(0));
    }

    // From-scratch TRIX: three plain EMA recurrences over the whole series,
    // written independently of the indicator's incremental state.
    private static decimal?[] Reference(IReadOnlyList<decimal> x, int period)
    {
        decimal alpha = 2m / (period + 1m);
        decimal[] stage = new decimal[3];
        decimal?[] result = new decimal?[x.Count];
        decimal previousThird = 0m;

        for (int i = 0; i < x.Count; i++)
        {
            decimal value = x[i];
            for (int s = 0; s < 3; s++)
            {
                stage[s] = i == 0 ? value : alpha * value + (1m - alpha) * stage[s];
                value = stage[s];
            }

            if (i >= period)
            {
                result[i] = previousThird == 0m ? 0m : (stage[2] - previousThird) / previousThird * 100m;
            }

            previousThird = stage[2];
        }

        return result;
    }
}
