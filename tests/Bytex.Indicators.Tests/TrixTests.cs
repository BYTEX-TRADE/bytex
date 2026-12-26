using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// TRIX = one-bar percentage change of EMA(EMA(EMA(price))). Expected values
// below were computed independently with exact rational arithmetic
// (alpha = 2/(period+1), each EMA seeded with its first input), not by
// running the indicator.
public class TrixTests
{
    [Fact]
    public void Values_match_exact_rational_arithmetic_for_period_two()
    {
        // alpha = 2/3. The percentage changes work out to 80/27, 840/139, -2600/2211 and 23800/3933.
        Trix trix = new(2);
        decimal[] inputs = [100m, 110m, 121m, 99m, 132m];
        decimal[] want = [80m / 27m, 840m / 139m, -2600m / 2211m, 23800m / 3933m];

        for (int i = 0; i < inputs.Length; i++)
        {
            trix.UpdateRaw(inputs[i]);
            if (i >= 1)
            {
                Check.Close(want[i - 1], trix.Value, tolerance: 0.000000000001m, because: $"input #{i + 1}");
            }
        }
    }

    [Fact]
    public void Values_match_exact_rational_arithmetic_for_period_three()
    {
        // alpha = 1/2. Percentage changes: 5/2, 100/41, 75/14, 300/59,
        // 1325/186, 4900/797, 2075/282.
        Trix trix = new(3);
        decimal[] inputs = [10m, 12m, 11m, 14m, 13m, 16m, 15m, 18m];
        decimal[] want =
        [
            5m / 2m, 100m / 41m, 75m / 14m, 300m / 59m,
            1325m / 186m, 4900m / 797m, 2075m / 282m,
        ];

        for (int i = 0; i < inputs.Length; i++)
        {
            trix.UpdateRaw(inputs[i]);
            if (i >= 1)
            {
                Check.Close(want[i - 1], trix.Value, tolerance: 0.000000000001m, because: $"input #{i + 1}");
            }
        }
    }

    [Fact]
    public void Period_one_is_the_plain_percentage_change()
    {
        // alpha = 1, so every EMA stage passes its input through unchanged.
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
    public void A_constant_series_gives_zero_once_initialized()
    {
        Trix trix = new(4);
        for (int i = 0; i < 12; i++)
        {
            trix.UpdateRaw(19.99m);
        }

        Assert.True(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);
        Assert.Equal(19.99m, trix.Smoothed);
    }

    [Fact]
    public void Initialization_waits_for_the_third_stage_plus_one_bar()
    {
        Trix trix = new(3);
        foreach (decimal v in new[] { 10m, 12m, 11m })
        {
            trix.UpdateRaw(v);
            Assert.True(trix.HasInputs);
            Assert.False(trix.IsInitialized);
        }

        trix.UpdateRaw(14m);
        Assert.True(trix.IsInitialized);
    }

    [Fact]
    public void Reset_clears_all_three_stages()
    {
        Trix trix = new(2);
        foreach (decimal v in new[] { 100m, 110m, 121m, 99m })
        {
            trix.UpdateRaw(v);
        }

        trix.Reset();
        Assert.False(trix.HasInputs);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);
        Assert.Equal(0m, trix.Smoothed);

        // Replaying the same inputs after reset reproduces the same value.
        foreach (decimal v in new[] { 100m, 110m, 121m, 99m })
        {
            trix.UpdateRaw(v);
        }

        Check.Close(-2600m / 2211m, trix.Value, tolerance: 0.000000000001m);
    }

    [Fact]
    public void A_zero_smoothed_value_reports_zero_instead_of_dividing_by_it()
    {
        Trix trix = new(1);
        trix.UpdateRaw(0m);
        trix.UpdateRaw(10m);
        Assert.Equal(0m, trix.Value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public void Period_below_one_is_refused(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Trix(period));
    }
}
