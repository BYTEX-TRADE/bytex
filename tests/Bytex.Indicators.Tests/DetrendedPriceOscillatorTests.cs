using Bytex.Core.Model;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

public class DetrendedPriceOscillatorTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    [InlineData(-5)]
    public void Rejects_period_below_two(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new DetrendedPriceOscillator(period));
    }

    [Fact]
    public void Computes_exact_hand_calculated_values_for_period_four()
    {
        // period = 4 => shift = (4 / 2) + 1 = 3.
        DetrendedPriceOscillator dpo = new(period: 4);
        Assert.Equal(4, dpo.Period);
        Assert.Equal(3, dpo.Shift);

        decimal[] prices = [10m, 14m, 12m, 16m, 20m];
        for (int i = 0; i < 3; i++)
        {
            dpo.UpdateRaw(prices[i]);
            Assert.False(dpo.IsInitialized);
        }

        // Bar 4 (idx 3): SMA([10,14,12,16]) = 13; price[3-3] = 10 => DPO = -3.
        dpo.UpdateRaw(prices[3]);
        Assert.True(dpo.IsInitialized);
        Assert.Equal(-3m, dpo.Value);

        // Bar 5 (idx 4): SMA([14,12,16,20]) = 15.5; price[4-3] = 14 => DPO = -1.5.
        dpo.UpdateRaw(prices[4]);
        Assert.Equal(-1.5m, dpo.Value);
    }

    [Fact]
    public void Computes_exact_values_and_warmup_for_minimum_period_two()
    {
        // period = 2 => shift = 2, so history needs 3 bars to index [t - 2].
        DetrendedPriceOscillator dpo = new(period: 2);
        Assert.Equal(2, dpo.Shift);

        dpo.UpdateRaw(10m);
        Assert.False(dpo.IsInitialized);
        dpo.UpdateRaw(12m);
        Assert.False(dpo.IsInitialized);

        // Bar 3 (idx 2): SMA([12, 16]) = 14; price[0] = 10 => DPO = -4.
        dpo.UpdateRaw(16m);
        Assert.True(dpo.IsInitialized);
        Assert.Equal(-4m, dpo.Value);
    }

    [Fact]
    public void Flat_series_produces_zero()
    {
        DetrendedPriceOscillator dpo = new(period: 6);
        for (int i = 0; i < 10; i++)
        {
            dpo.UpdateRaw(42.5m);
        }

        Assert.True(dpo.IsInitialized);
        Assert.Equal(0m, dpo.Value);
    }

    [Fact]
    public void Constant_slope_ramp_produces_constant_shift_offset()
    {
        // For p[t] = s * t, SMA(N)[t] = s * (t - (N - 1) / 2), so
        // DPO[t] = s * (t - shift) - s * (t - (N - 1) / 2) = s * ((N - 1) / 2 - shift).
        // With N = 5, shift = 3, s = 2: 2 * (2 - 3) = -2.
        DetrendedPriceOscillator dpo = new(period: 5);
        for (int t = 1; t <= 12; t++)
        {
            dpo.UpdateRaw(t * 2m);
            if (dpo.IsInitialized)
            {
                Assert.Equal(-2m, dpo.Value);
            }
        }

        Assert.True(dpo.IsInitialized);
    }

    [Fact]
    public void Factory_creates_dpo_with_defaults_custom_period_and_price_type()
    {
        BuiltinIndicatorFactory factory = new();

        DetrendedPriceOscillator def = Assert.IsType<DetrendedPriceOscillator>(
            factory.Create("DPO", new Dictionary<string, string>()));
        Assert.Equal("DPO(20)", def.Name);
        Assert.Equal(20, def.Period);
        Assert.Equal(11, def.Shift);
        Assert.Equal(PriceType.Last, def.PriceType);

        DetrendedPriceOscillator custom = Assert.IsType<DetrendedPriceOscillator>(
            factory.Create("dpo", new Dictionary<string, string> { ["period"] = "6", ["priceType"] = "Bid" }));
        Assert.Equal("DPO(6)", custom.Name);
        Assert.Equal(6, custom.Period);
        Assert.Equal(4, custom.Shift);
        Assert.Equal(PriceType.Bid, custom.PriceType);

        custom.Update(Make.Quote(bid: 99m, ask: 101m));
        Assert.True(custom.HasInputs);
    }

    [Fact]
    public void Reset_clears_state_and_replays_identically()
    {
        DetrendedPriceOscillator dpo = new(period: 4);
        decimal[] prices = [10m, 14m, 12m, 16m, 20m, 15m];
        foreach (decimal p in prices)
        {
            dpo.UpdateRaw(p);
        }

        decimal before = dpo.Value;
        dpo.Reset();
        Assert.False(dpo.HasInputs);
        Assert.False(dpo.IsInitialized);
        Assert.Equal(0m, dpo.Value);

        foreach (decimal p in prices)
        {
            dpo.UpdateRaw(p);
        }

        Assert.True(dpo.IsInitialized);
        Assert.Equal(before, dpo.Value);
    }
}
