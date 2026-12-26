using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// KAMA (Kaufman): an EMA-like average whose smoothing constant is the squared interpolation between the fast and the
// slow EMA constant by the efficiency ratio of the lookback window. It is seeded with the mean of the first window and
// takes its first adaptive step one input later, when the window holds period changes as well as period prices.
public class KaufmanAdaptiveMovingAverageTests
{
    [Fact]
    public void Values_match_the_worked_example_with_efficiency_one()
    {
        // lookback 2, fast period 2, slow period 3: fast constant 2/3, slow constant 1/2.
        // At efficiency 1 the smoothing constant is (1 * (2/3 - 1/2) + 1/2)^2 = (2/3)^2 = 4/9.
        // 10, 10 seed KAMA at their mean 10; 14 closes the window with net 4 and path 4 -> 10 + 4/9 * 4 = 10 + 16/9.
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 2, slowPeriod: 3);

        kama.UpdateRaw(10m);
        Assert.False(kama.IsInitialized);
        kama.UpdateRaw(10m);
        Assert.True(kama.IsInitialized);
        Assert.Equal(10m, kama.Value);

        kama.UpdateRaw(14m);
        Assert.Equal(1m, kama.EfficiencyRatio);
        Assert.Equal(10m + 16m / 9m, kama.Value);
    }

    [Fact]
    public void Values_match_the_worked_example_with_efficiency_zero()
    {
        // 10, 12 seed at 11; 10 has net |10 - 10| = 0 over path |12 - 10| + |10 - 12| = 4, so efficiency 0 and the
        // smoothing constant is (1/2)^2 = 1/4: 11 + 1/4 * (10 - 11) = 10.75.
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 2, slowPeriod: 3);

        kama.UpdateRaw(10m);
        kama.UpdateRaw(12m);
        Assert.Equal(11m, kama.Value);

        kama.UpdateRaw(10m);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Assert.Equal(10.75m, kama.Value);
    }

    [Theory]
    [InlineData(2, 2, 3)]
    [InlineData(3, 2, 5)]
    [InlineData(5, 3, 7)]
    [InlineData(10, 2, 30)]
    public void Values_match_the_naive_reference_on_a_long_series(int period, int fastPeriod, int slowPeriod)
    {
        decimal[] closes = Series.Closes;
        decimal?[] want = Reference.Kama(closes, period, fastPeriod, slowPeriod);
        KaufmanAdaptiveMovingAverage kama = new(period, fastPeriod, slowPeriod);

        for (int i = 0; i < closes.Length; i++)
        {
            kama.UpdateRaw(closes[i]);
            if (want[i] is null)
            {
                Assert.False(kama.IsInitialized, $"initialized at index {i}");
                Assert.Equal(0m, kama.Value);
            }
            else
            {
                Assert.True(kama.IsInitialized, $"not initialized at index {i}");
                Check.Close(want[i]!.Value, kama.Value, because: $"index {i}");
            }
        }
    }

    [Fact]
    public void It_is_initialized_on_the_period_th_input_with_the_mean_of_the_first_window()
    {
        KaufmanAdaptiveMovingAverage kama = new(period: 4, fastPeriod: 2, slowPeriod: 5);

        foreach (decimal price in new[] { 11m, 12m, 13m })
        {
            kama.UpdateRaw(price);
            Assert.True(kama.HasInputs);
            Assert.False(kama.IsInitialized);
            Assert.Equal(0m, kama.Value);
            Assert.Equal(0m, kama.EfficiencyRatio);
        }

        kama.UpdateRaw(14m);
        Assert.True(kama.IsInitialized);
        Assert.Equal(12.5m, kama.Value);
        Assert.Equal(0m, kama.EfficiencyRatio);

        // One more price: net |15 - 11| = 4 over path 1 + 1 + 1 + 1 = 4 -> efficiency 1.
        kama.UpdateRaw(15m);
        Assert.Equal(1m, kama.EfficiencyRatio);
        Assert.Equal(12.5m + 4m / 9m * 2.5m, kama.Value);
    }

    [Fact]
    public void A_zero_length_price_path_has_efficiency_zero_and_takes_the_slow_constant()
    {
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 2, slowPeriod: 3);

        for (int i = 0; i < 4; i++)
        {
            kama.UpdateRaw(7m);
        }

        Assert.True(kama.IsInitialized);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Assert.Equal(7m, kama.Value);

        // The flat window ended where it began: net 0, path 0. The next move is all path in one direction -> 1.
        kama.UpdateRaw(11m);
        Assert.Equal(1m, kama.EfficiencyRatio);
        Assert.Equal(7m + 4m / 9m * 4m, kama.Value);
    }

    [Fact]
    public void A_round_trip_window_earns_a_smaller_efficiency_than_a_one_way_move()
    {
        // Period 3, prices ... 12, 10, 12, 10: net |10 - 12| = 2 over path |10 - 12| + |12 - 10| + |10 - 12| = 6 -> 1/3.
        KaufmanAdaptiveMovingAverage zigzag = new(period: 3, fastPeriod: 2, slowPeriod: 3);
        foreach (decimal price in new[] { 10m, 12m, 10m, 12m, 10m })
        {
            zigzag.UpdateRaw(price);
        }

        Check.Close(1m / 3m, zigzag.EfficiencyRatio);

        KaufmanAdaptiveMovingAverage straight = new(period: 3, fastPeriod: 2, slowPeriod: 3);
        foreach (decimal price in new[] { 10m, 11m, 12m, 13m, 14m })
        {
            straight.UpdateRaw(price);
        }

        Assert.Equal(1m, straight.EfficiencyRatio);
    }

    [Fact]
    public void Equal_fast_and_slow_periods_leave_a_fixed_smoothing_constant()
    {
        // fast = slow = 3 gives a constant of 2/4 = 0.5 whichever way efficiency goes: squared 0.25.
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 3, slowPeriod: 3);

        kama.UpdateRaw(10m);
        kama.UpdateRaw(20m);
        Assert.Equal(15m, kama.Value);

        kama.UpdateRaw(30m);
        Assert.Equal(15m + 0.25m * 15m, kama.Value);
    }

    [Fact]
    public void Reset_clears_the_windows_and_the_replay_is_identical()
    {
        KaufmanAdaptiveMovingAverage kama = new(period: 3, fastPeriod: 2, slowPeriod: 5);
        decimal[] closes = Series.Closes;
        decimal[] firstRun = new decimal[closes.Length];
        for (int i = 0; i < closes.Length; i++)
        {
            kama.UpdateRaw(closes[i]);
            firstRun[i] = kama.Value;
        }

        kama.Reset();
        Assert.False(kama.HasInputs);
        Assert.False(kama.IsInitialized);
        Assert.Equal(0m, kama.Value);
        Assert.Equal(0m, kama.EfficiencyRatio);

        for (int i = 0; i < closes.Length; i++)
        {
            kama.UpdateRaw(closes[i]);
            Assert.Equal(firstRun[i], kama.Value);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_period_below_one_is_rejected_under_its_own_name(int period)
    {
        Assert.Equal("period", Assert.Throws<ArgumentOutOfRangeException>(() => new KaufmanAdaptiveMovingAverage(period)).ParamName);
        Assert.Equal("fastPeriod", Assert.Throws<ArgumentOutOfRangeException>(() => new KaufmanAdaptiveMovingAverage(2, period)).ParamName);
        Assert.Equal("slowPeriod", Assert.Throws<ArgumentOutOfRangeException>(() => new KaufmanAdaptiveMovingAverage(2, 2, period)).ParamName);
    }
}
