using Bytex.Core.Model;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

public class KaufmanAdaptiveMovingAverageTests
{
    [Fact]
    public void A_trend_uses_the_fast_gain_and_starts_after_the_seed()
    {
        KaufmanAdaptiveMovingAverage kama = new(3);
        foreach (decimal x in new[] { 1m, 2m, 3m })
        {
            kama.UpdateRaw(x);
            Assert.False(kama.IsInitialized);
            Assert.Equal(x, kama.Value);
        }

        kama.UpdateRaw(4m);
        Assert.True(kama.IsInitialized);
        Check.Close(31m / 9m, kama.Value);
        kama.UpdateRaw(5m);
        Check.Close(335m / 81m, kama.Value);
    }

    [Fact]
    public void Reversal_and_a_flat_window_still_pull_towards_the_close()
    {
        BuiltinIndicatorFactory factory = new();
        KaufmanAdaptiveMovingAverage kama = Assert.IsType<KaufmanAdaptiveMovingAverage>(factory.Create("kama",
            new Dictionary<string, string> { ["period"] = "2", ["fast"] = "2", ["slow"] = "3", ["priceType"] = "Mid" }));
        Assert.Equal(PriceType.Mid, kama.PriceType);
        kama.UpdateRaw(2m);
        kama.UpdateRaw(5m);
        kama.UpdateRaw(2m);
        Assert.Equal(4.25m, kama.Value);
        kama.UpdateRaw(2m);
        Check.Close(3.25m, kama.Value);
        kama.UpdateRaw(2m);
        Check.Close(2.9375m, kama.Value);
    }

    [Fact]
    public void A_large_expired_move_cannot_erase_a_small_reversal()
    {
        KaufmanAdaptiveMovingAverage kama = new(2, 1, 3);
        kama.UpdateRaw(decimal.MaxValue);
        kama.UpdateRaw(0m);
        kama.UpdateRaw(0m);
        kama.UpdateRaw(1e-15m);
        Assert.Equal(1e-15m, kama.Value);
        kama.UpdateRaw(0m);
        Assert.Equal(0.75e-15m, kama.Value);
    }

    [Fact]
    public void Period_one_supports_the_full_decimal_range_and_reset()
    {
        KaufmanAdaptiveMovingAverage kama = new(1, 1);
        for (int pass = 0; pass < 2; pass++)
        {
            Assert.False(kama.HasInputs);
            Assert.False(kama.IsInitialized);
            Assert.Equal(0, kama.Count);
            Assert.Equal(0m, kama.Value);
            kama.UpdateRaw(decimal.MinValue);
            kama.UpdateRaw(decimal.MaxValue);
            Assert.Equal(decimal.MaxValue, kama.Value);
            kama.Reset();
        }
    }

    [Theory]
    [InlineData(0, 2, 30)]
    [InlineData(10, 0, 30)]
    [InlineData(3, 5, 4)]
    [InlineData(int.MaxValue, 2, 30)]
    public void Invalid_settings_are_rejected_before_allocation(int period, int fast, int slow)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new KaufmanAdaptiveMovingAverage(period, fast, slow));
    }
}
