using Bytex.Core.Model;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// KAMA convention: seeded with the mean of the first `period` inputs, then each step moves by
// SC * (price - KAMA) where SC = (ER * (fast - slow) + slow)^2, the fast/slow constants are the
// EMA constants 2 / (N + 1), and ER is |net change| / sum |one-step changes| over the lookback.
// A zero-length path has ER 0. IsInitialized starts on the first adaptive step (input period + 1).
public class KaufmanAdaptiveMovingAverageTests
{
    [Fact]
    public void A_straight_line_move_has_efficiency_one_and_uses_the_fast_constant()
    {
        // Lookback 2, fast 2, slow 3: seed = mean(10, 10) = 10. On 14 the net change is 4 over a
        // path of 0 + 4, so ER = 1, SC = (2/3)^2 = 4/9 and KAMA = 10 + (4/9) * 4 = 10 + 16/9.
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 2, slowPeriod: 3);

        kama.UpdateRaw(10m);
        kama.UpdateRaw(10m);
        Assert.False(kama.IsInitialized);
        Assert.Equal(10m, kama.Value);

        kama.UpdateRaw(14m);

        Assert.True(kama.IsInitialized);
        Assert.Equal(1m, kama.EfficiencyRatio);
        Check.Close(10m + 16m / 9m, kama.Value);

        // One more 14: window 10, 14, 14 still has ER 1, so KAMA moves another 4/9 of the gap:
        // 106/9 + (4/9) * (14 - 106/9) = 1034/81.
        kama.UpdateRaw(14m);
        Check.Close(1034m / 81m, kama.Value);
    }

    [Fact]
    public void A_round_trip_has_efficiency_zero_and_uses_the_slow_constant()
    {
        // Seed = mean(10, 12) = 11. On 10 the net change over the lookback is 0 over a path of
        // 2 + 2, so ER = 0, SC = (2/4)^2 = 1/4 and KAMA = 11 + (1/4) * (10 - 11) = 10.75.
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 2, slowPeriod: 3);

        kama.UpdateRaw(10m);
        kama.UpdateRaw(12m);
        kama.UpdateRaw(10m);

        Assert.True(kama.IsInitialized);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Assert.Equal(10.75m, kama.Value);
    }

    [Fact]
    public void A_flat_series_has_a_zero_length_path_and_stays_on_the_constant()
    {
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 2, slowPeriod: 3);

        for (int i = 0; i < 5; i++)
        {
            kama.UpdateRaw(10m);
        }

        Assert.True(kama.IsInitialized);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Assert.Equal(10m, kama.Value);
    }

    [Fact]
    public void It_is_seeded_by_the_mean_of_the_first_window_and_initializes_on_the_next_input()
    {
        KaufmanAdaptiveMovingAverage kama = new(period: 10, fastPeriod: 2, slowPeriod: 30);

        for (int i = 0; i < 10; i++)
        {
            kama.UpdateRaw(100m + i);
        }

        // Mean of 100..109.
        Assert.False(kama.IsInitialized);
        Assert.Equal(104.5m, kama.Value);
        Assert.Equal(10, kama.Count);

        // 110 continues the straight line, so ER = 1 and SC = (2/3)^2 = 4/9:
        // KAMA = 104.5 + (4/9) * 5.5 = 1925/18.
        kama.UpdateRaw(110m);

        Assert.True(kama.IsInitialized);
        Assert.Equal(1m, kama.EfficiencyRatio);
        Check.Close(1925m / 18m, kama.Value);
    }

    [Theory]
    [InlineData(2, 2, 3)]
    [InlineData(6, 3, 6)]
    [InlineData(10, 2, 30)]
    public void Values_match_a_from_scratch_reference_on_a_long_series(int period, int fastPeriod, int slowPeriod)
    {
        decimal[] closes = Series.Closes;
        KaufmanAdaptiveMovingAverage kama = new(period, fastPeriod, slowPeriod);

        for (int i = 0; i < closes.Length; i++)
        {
            kama.UpdateRaw(closes[i]);
            Check.Close(Reference(closes, i, period, fastPeriod, slowPeriod), kama.Value, because: $"index {i}");
        }
    }

    // The textbook definition evaluated from the raw inputs each time, sharing no state or
    // rolling window with the indicator under test.
    private static decimal Reference(decimal[] prices, int index, int period, int fastPeriod, int slowPeriod)
    {
        if (index < period)
        {
            decimal seedSum = 0m;
            for (int i = 0; i <= index; i++)
            {
                seedSum += prices[i];
            }

            return seedSum / (index + 1);
        }

        decimal value = 0m;
        for (int i = 0; i < period; i++)
        {
            value += prices[i];
        }

        value /= period;

        decimal fast = 2m / (fastPeriod + 1);
        decimal slow = 2m / (slowPeriod + 1);
        for (int i = period; i <= index; i++)
        {
            decimal path = 0m;
            for (int j = i - period + 1; j <= i; j++)
            {
                path += Math.Abs(prices[j] - prices[j - 1]);
            }

            decimal efficiency = path == 0m ? 0m : Math.Abs(prices[i] - prices[i - period]) / path;
            decimal interpolated = efficiency * (fast - slow) + slow;
            value += interpolated * interpolated * (prices[i] - value);
        }

        return value;
    }

    [Fact]
    public void In_noise_it_moves_less_than_in_a_trend_of_the_same_size()
    {
        KaufmanAdaptiveMovingAverage trending = new(period: 4, fastPeriod: 2, slowPeriod: 30);
        KaufmanAdaptiveMovingAverage chopping = new(period: 4, fastPeriod: 2, slowPeriod: 30);

        foreach (decimal price in new[] { 10m, 10m, 10m, 10m, 14m })
        {
            trending.UpdateRaw(price);
        }

        foreach (decimal price in new[] { 6m, 14m, 6m, 14m, 14m })
        {
            chopping.UpdateRaw(price);
        }

        // Both are seeded at 10 and end at 14; the round trips drag the efficiency ratio to 1/3,
        // so the chopping average closes less of its gap to the last price.
        Assert.Equal(1m, trending.EfficiencyRatio);
        Assert.True(chopping.EfficiencyRatio < trending.EfficiencyRatio);
        Assert.True(14m - chopping.Value > 14m - trending.Value);
    }

    [Theory]
    [InlineData(0, 2, 30)]
    [InlineData(10, 0, 30)]
    [InlineData(10, 2, 0)]
    [InlineData(-1, 2, 30)]
    public void A_period_below_one_is_rejected(int period, int fastPeriod, int slowPeriod)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new KaufmanAdaptiveMovingAverage(period, fastPeriod, slowPeriod));
    }

    [Fact]
    public void Quotes_contribute_the_configured_side()
    {
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 2, slowPeriod: 3, priceType: PriceType.Ask);

        kama.Update(Make.Quote(bid: 8m, ask: 10m));
        kama.Update(Make.Quote(bid: 8m, ask: 10m));
        kama.Update(Make.Quote(bid: 8m, ask: 14m));

        Check.Close(10m + 16m / 9m, kama.Value);
    }

    [Fact]
    public void Reset_makes_the_next_inputs_a_fresh_seed()
    {
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 2, slowPeriod: 3);
        kama.UpdateRaw(1000m);
        kama.UpdateRaw(2000m);
        kama.UpdateRaw(3000m);

        kama.Reset();

        Assert.False(kama.HasInputs);
        Assert.False(kama.IsInitialized);
        Assert.Equal(0m, kama.Value);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Assert.Equal(0, kama.Count);

        kama.UpdateRaw(10m);
        kama.UpdateRaw(10m);
        kama.UpdateRaw(14m);
        Check.Close(10m + 16m / 9m, kama.Value);
    }
}
