using Bytex.Core.Model;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// KAMA convention used by the engine: the smoothing constant interpolates from the slow EMA constant to the
// fast one by the efficiency ratio and is squared before it is applied; the average is seeded with the mean of
// the first `lookback` inputs, so the first adaptive value needs one more input than the seed.
public class KaufmanAdaptiveMovingAverageTests
{
    [Theory]
    // lookback 2, fast 2, slow 3: nothing is reported before the seed; seed mean(10, 10) = 10 at the second input; the window 10 -> 10 -> 14 has efficiency 1 and
    // constant (1 * (2/3 - 1/2) + 1/2)^2 = 4/9, so the value is 10 + 4/9 * 4 = 10 + 16/9.
    [InlineData("10 10 14", "0 10 11.777777777777777777777777778")]
    // seed mean(10, 12) = 11; the window 10 -> 12 -> 10 nets nowhere, efficiency 0 and constant (1/2)^2 = 1/4,
    // so the value is 11 + 1/4 * (10 - 11) = 10.75.
    [InlineData("10 12 10", "0 11 10.75")]
    public void Values_match_a_hand_computed_table(string inputs, string expected)
    {
        KaufmanAdaptiveMovingAverage kama = new(lookback: 2, fastPeriod: 2, slowPeriod: 3);
        decimal[] values = Series.Parse(inputs);
        decimal[] want = Series.Parse(expected);

        for (int i = 0; i < values.Length; i++)
        {
            kama.UpdateRaw(values[i]);
            Check.Close(want[i], kama.Value, because: $"input #{i + 1}");
        }
    }

    [Fact]
    public void It_is_seeded_with_the_mean_of_the_first_window_and_initialized_there()
    {
        KaufmanAdaptiveMovingAverage kama = new(lookback: 3, fastPeriod: 2, slowPeriod: 30);

        kama.UpdateRaw(6m);
        Assert.True(kama.HasInputs);
        Assert.False(kama.IsInitialized);

        kama.UpdateRaw(9m);
        Assert.False(kama.IsInitialized);

        kama.UpdateRaw(12m);
        Assert.True(kama.IsInitialized);
        Assert.Equal(9m, kama.Value);
        Assert.Equal(3, kama.Count);
    }

    [Fact]
    public void A_flat_window_has_no_efficiency_and_leaves_a_flat_average_flat()
    {
        KaufmanAdaptiveMovingAverage kama = new(lookback: 2, fastPeriod: 2, slowPeriod: 3);

        kama.UpdateRaw(10m);
        kama.UpdateRaw(10m);
        kama.UpdateRaw(10m);

        Assert.Equal(0m, kama.Efficiency);
        Assert.Equal(10m, kama.Value);
    }

    [Fact]
    public void A_one_way_window_has_full_efficiency_and_the_fastest_constant()
    {
        KaufmanAdaptiveMovingAverage kama = new(lookback: 4, fastPeriod: 2, slowPeriod: 3);

        for (int i = 1; i <= 5; i++)
        {
            kama.UpdateRaw(i);
        }

        Assert.Equal(1m, kama.Efficiency);
        // constant (2/3)^2 = 4/9 over the gap from the seed mean(1..4) = 2.5 to 5
        Check.Close(2.5m + 4m / 9m * 2.5m, kama.Value);
    }

    [Fact]
    public void Reset_makes_the_next_inputs_a_new_seed()
    {
        KaufmanAdaptiveMovingAverage kama = new(lookback: 2);
        kama.UpdateRaw(1000m);
        kama.UpdateRaw(2000m);
        kama.UpdateRaw(3000m);

        kama.Reset();

        Assert.False(kama.HasInputs);
        Assert.False(kama.IsInitialized);
        Assert.Equal(0m, kama.Value);
        Assert.Equal(0m, kama.Efficiency);
        Assert.Equal(0, kama.Count);

        kama.UpdateRaw(4m);
        kama.UpdateRaw(8m);
        Assert.Equal(6m, kama.Value);
    }

    [Theory]
    [InlineData(0, 2, 3)]
    [InlineData(2, 0, 3)]
    [InlineData(2, 2, 0)]
    public void A_period_below_one_is_rejected(int lookback, int fast, int slow)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new KaufmanAdaptiveMovingAverage(lookback, fast, slow));
    }

    [Fact]
    public void Quotes_contribute_the_configured_side()
    {
        KaufmanAdaptiveMovingAverage kama = new(lookback: 2, fastPeriod: 2, slowPeriod: 3, priceType: PriceType.Ask);

        kama.Update(Make.Quote(bid: 10m, ask: 12m));
        kama.Update(Make.Quote(bid: 10m, ask: 14m));

        Assert.Equal(13m, kama.Value);
    }
}
