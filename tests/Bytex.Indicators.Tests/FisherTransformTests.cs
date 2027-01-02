using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

public sealed class FisherTransformTests
{
    [Fact]
    public void Matches_the_Ehlers_double_smoothing_definition_and_previous_value_trigger()
    {
        const int period = 3;
        decimal[] prices = [10m, 12m, 11m, 15m, 14m, 18m, 16m];
        FisherTransform fisher = new(period);
        IReadOnlyList<(decimal Value, decimal Trigger, bool Initialized)> expected = Reference(prices, period);

        for (int i = 0; i < prices.Length; i++)
        {
            fisher.UpdateRaw(prices[i]);

            Assert.Equal(expected[i].Initialized, fisher.IsInitialized);
            Check.Close(expected[i].Value, fisher.Value, 0.000000000001m);
            Check.Close(expected[i].Trigger, fisher.Trigger, 0.000000000001m);
        }
    }

    [Fact]
    public void A_flat_price_window_normalizes_to_zero_without_dividing_by_zero()
    {
        FisherTransform fisher = new(period: 3);

        for (int i = 0; i < 5; i++)
        {
            fisher.UpdateRaw(42m);
        }

        Assert.True(fisher.IsInitialized);
        Assert.Equal(0m, fisher.Value);
        Assert.Equal(0m, fisher.Trigger);
    }

    [Fact]
    public void Period_one_is_ready_on_its_first_flat_window()
    {
        FisherTransform fisher = new(period: 1);

        fisher.UpdateRaw(10m);

        Assert.True(fisher.HasInputs);
        Assert.True(fisher.IsInitialized);
        Assert.Equal(0m, fisher.Value);

        fisher.UpdateRaw(11m);

        Assert.True(fisher.IsInitialized);
        Assert.Equal(0m, fisher.Value);
    }

    [Fact]
    public void Extreme_prices_and_sustained_trends_remain_finite_at_the_transform_clamp()
    {
        decimal[] extremeRise = [decimal.MinValue, decimal.MinValue / 2m, 0m, decimal.MaxValue / 2m, decimal.MaxValue];
        FisherTransform rising = new(period: 3);
        foreach (decimal price in extremeRise)
        {
            rising.UpdateRaw(price);
            Assert.InRange(rising.Value, -8m, 8m);
        }

        FisherTransform falling = new(period: 3);
        foreach (decimal price in extremeRise.Reverse())
        {
            falling.UpdateRaw(price);
            Assert.InRange(falling.Value, -8m, 8m);
        }

        Assert.True(rising.IsInitialized);
        Assert.True(falling.IsInitialized);
        Assert.True(rising.Value > 0m);
        Assert.True(falling.Value < 0m);

        FisherTransform saturatedUp = new(period: 3);
        FisherTransform saturatedDown = new(period: 3);
        for (int i = 0; i <= 100; i++)
        {
            saturatedUp.UpdateRaw(i);
            saturatedDown.UpdateRaw(100 - i);
        }

        // At the fixed point F = atanh(0.999) + F/2, so F = ln(1999).
        const decimal limit = 7.600402334500473m;
        Check.Close(limit, saturatedUp.Value, 1e-12m);
        Check.Close(-limit, saturatedDown.Value, 1e-12m);
    }

    [Fact]
    public void A_small_negative_offset_survives_normalization_and_smoothing()
    {
        FisherTransform fisher = new(period: 100);
        fisher.UpdateRaw(-1m);
        fisher.UpdateRaw(1m);
        for (int i = 0; i < 98; i++)
        {
            fisher.UpdateRaw(-0.00000000000000001m);
        }

        Assert.True(fisher.IsInitialized);
        Assert.True(fisher.Value < 0m);
        Assert.True(fisher.Value < fisher.Trigger);
    }

    [Fact]
    public void A_range_wider_than_decimal_preserves_the_midpoint()
    {
        FisherTransform fisher = new(period: 3);
        fisher.UpdateRaw(decimal.MinValue);
        fisher.UpdateRaw(decimal.MaxValue);
        fisher.UpdateRaw(0m);

        var expected = Reference([-1m, 1m, 0m], 3);
        Check.Close(expected[^1].Value, fisher.Value, 1e-12m);
        Check.Close(expected[^1].Trigger, fisher.Trigger, 1e-12m);
    }

    [Fact]
    public void Scaling_prices_down_preserves_both_outputs()
    {
        FisherTransform original = new(period: 3);
        FisherTransform scaled = new(period: 3);
        foreach (decimal price in new[] { 10m, 12m, 11m, 15m, 14m, 18m, 16m })
        {
            original.UpdateRaw(price);
            scaled.UpdateRaw(price * 1e-12m);

            Check.Close(original.Value, scaled.Value, 1e-12m);
            Check.Close(original.Trigger, scaled.Trigger, 1e-12m);
        }
    }

    [Fact]
    public void A_flat_window_after_a_rise_decays_without_resetting_the_trigger()
    {
        decimal[] prices = [10m, 11m, 12m, 12m, 12m, 12m, 12m, 12m];
        FisherTransform fisher = new(period: 3);
        var expected = Reference(prices, 3);
        for (int i = 0; i < prices.Length; i++)
        {
            decimal previous = fisher.Value;
            fisher.UpdateRaw(prices[i]);

            Assert.Equal(previous, fisher.Trigger);
            Check.Close(expected[i].Value, fisher.Value, 1e-12m);
            if (i >= 4) // All three prices in the window are now equal.
            {
                Assert.True(fisher.Value > 0m && fisher.Value < previous);
            }
        }
    }

    [Fact]
    public void Reset_is_idempotent_and_replaying_produces_the_same_values_and_triggers()
    {
        decimal[] prices = [10m, 12m, 11m, 15m, 14m, 18m];
        FisherTransform fisher = new(period: 3);
        List<(decimal Value, decimal Trigger)> first = Run(fisher, prices);

        fisher.Reset();
        fisher.Reset();

        Assert.False(fisher.HasInputs);
        Assert.False(fisher.IsInitialized);
        Assert.Equal(0m, fisher.Value);
        Assert.Equal(0m, fisher.Trigger);
        Assert.Equal(first, Run(fisher, prices));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Period_must_be_positive(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new FisherTransform(period));
    }

    private static List<(decimal Value, decimal Trigger)> Run(FisherTransform fisher, IEnumerable<decimal> prices)
    {
        List<(decimal Value, decimal Trigger)> values = [];
        foreach (decimal price in prices)
        {
            fisher.UpdateRaw(price);
            values.Add((fisher.Value, fisher.Trigger));
        }

        return values;
    }

    // Directly evaluates the rolling range and Ehlers recurrence without calling an indicator or moving-average class.
    private static IReadOnlyList<(decimal Value, decimal Trigger, bool Initialized)> Reference(IReadOnlyList<decimal> prices, int period)
    {
        List<(decimal Value, decimal Trigger, bool Initialized)> values = [];
        double previousNormalized = 0d;
        double previousFisher = 0d;

        for (int i = 0; i < prices.Count; i++)
        {
            int first = Math.Max(0, i - period + 1);
            decimal minimum = prices[first];
            decimal maximum = prices[first];
            for (int j = first + 1; j <= i; j++)
            {
                minimum = Math.Min(minimum, prices[j]);
                maximum = Math.Max(maximum, prices[j]);
            }

            double position = maximum == minimum ? 0.5d : (double)((prices[i] - minimum) / (maximum - minimum));
            double normalized = (2d * position) - 1d;
            double smoothed = Math.Clamp((0.33d * normalized) + (0.67d * previousNormalized), -0.999d, 0.999d);
            double current = (0.5d * Math.Log((1d + smoothed) / (1d - smoothed))) + (0.5d * previousFisher);

            values.Add(((decimal)current, (decimal)previousFisher, i + 1 >= period));
            previousNormalized = smoothed;
            previousFisher = current;
        }

        return values;
    }
}
