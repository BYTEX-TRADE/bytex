using Bytex.Core.Model.Primitives;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

public class IndicatorBoundaryTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void Kama_handles_opposite_extremes_and_an_unrepresentable_volatility(int sign)
    {
        KaufmanAdaptiveMovingAverage kama = new(3, 3, 7);
        foreach (decimal value in new[] { -decimal.MaxValue, decimal.MaxValue, -decimal.MaxValue, decimal.MaxValue })
        {
            kama.UpdateRaw(sign * value);
        }

        Assert.Equal(1m / 3m, kama.EfficiencyRatio);
        Assert.InRange(kama.Value, decimal.MinValue, decimal.MaxValue);
        Assert.True(kama.IsInitialized);

        KaufmanAdaptiveMovingAverage one = new(1, 3, 7);
        one.UpdateRaw(sign * decimal.MaxValue);
        one.UpdateRaw(-sign * decimal.MaxValue);
        Assert.Equal(sign * 39614081257132168796771975168m, one.Value);
        Assert.Equal(1m, one.EfficiencyRatio);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void Kama_rounds_the_final_value_instead_of_discarding_subquantum_changes(int sign)
    {
        KaufmanAdaptiveMovingAverage kama = new(1, 3, 7);
        kama.UpdateRaw(sign * 1e-28m);
        kama.UpdateRaw(sign * 3e-28m);
        Assert.Equal(1m, kama.EfficiencyRatio);
        Assert.Equal(0.25m, kama.SmoothingConstant);
        Assert.Equal(sign * 2e-28m, kama.Value); // 1.5 quanta rounds to even.
    }

    [Fact]
    public void Kama_with_unit_smoothing_reaches_a_tiny_target_exactly()
    {
        KaufmanAdaptiveMovingAverage kama = new(1, 1, 1);
        kama.UpdateRaw(decimal.MaxValue);
        kama.UpdateRaw(1e-28m);
        Assert.Equal(1e-28m, kama.Value);
        Assert.Equal(1m, kama.EfficiencyRatio);
    }

    [Fact]
    public void Vwap_reset_replays_mixed_raw_and_dated_values()
    {
        VolumeWeightedAveragePrice vwap = new();
        for (int pass = 0; pass < 2; pass++)
        {
            vwap.UpdateRaw(12m);
            vwap.Update(Make.Trade(42m));
            Assert.Equal(42m, vwap.Value);
            vwap.Reset();
        }
    }

    [Fact]
    public void Midnight_close_finishes_the_previous_day_but_trade_starts_the_next()
    {
        VolumeWeightedAveragePrice vwap = new();
        UnixNanos midnight = Make.Epoch2024;
        vwap.Update(Make.Bar(6m, 6m, 6m, ts: midnight.AddNanos(-UnixNanos.NanosPerMinute)));
        vwap.Update(Make.Bar(10m, 10m, 10m, ts: midnight));
        Assert.Equal(8m, vwap.Value);
        vwap.Update(Make.Trade(11m, ts: midnight));
        Assert.Equal(11m, vwap.Value);
        vwap.Update(Make.Bar(15m, 15m, 15m, ts: midnight.AddNanos(UnixNanos.NanosPerMinute)));
        Assert.Equal(13m, vwap.Value);
    }

    [Fact]
    public void Negative_volume_is_rejected_before_rollover()
    {
        VolumeWeightedAveragePrice vwap = new();
        DateOnly today = new(2026, 12, 14);
        vwap.UpdateRaw(10m, 2m, today);
        Assert.Throws<ArgumentOutOfRangeException>(() => vwap.UpdateRaw(91m, -1m, today.AddDays(1)));
        vwap.UpdateRaw(16m, 1m, today);
        Assert.Equal(12m, vwap.Value);
    }

    [Theory]
    [InlineData(2, 2, 2, 5)]
    [InlineData(5, 2, 3, 1)]
    [InlineData(9, 26, 52, 26)]
    public void Only_a_displaced_full_cloud_is_ready(int conversion, int basis, int spanB, int lag)
    {
        Ichimoku cloud = new(conversion, basis, spanB, lag);
        int period = Math.Max(Math.Max(conversion, basis), spanB);
        for (int pass = 0; pass < 2; pass++)
        {
            for (int i = 1; i <= period + lag; i++)
            {
                Assert.False(cloud.IsInitialized);
                cloud.Update(Make.Bar(i, i, i));
            }

            Assert.True(cloud.IsInitialized);
            Assert.Equal(period, cloud.ChikouReference);
            Assert.Equal(Math.Min(period - (spanB - 1m) / 2m, period - (conversion + basis - 2m) / 4m), cloud.CloudBottom);
            cloud.Reset();
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void Reversal_stop_covers_the_outside_bar(int initial)
    {
        ParabolicSar sar = new();
        sar.Update(Make.Bar(11m, 9m, 10m));
        decimal next = 10m + initial * 2;
        sar.Update(Make.Bar(next + 1m, next - 1m, next));
        sar.Update(Make.Bar(17m, 4m, 10m));
        Assert.Equal(-initial, sar.Direction);
        Assert.True(sar.Flipped);
        Assert.Equal(initial > 0 ? 17m : 4m, sar.Value);
        decimal stop = sar.Value;
        sar.Update(Make.Bar(12m, 9m, 11m));
        Assert.Equal(stop, sar.Value);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void Direction_uses_directional_movement_on_overlapping_bars(int sign)
    {
        ParabolicSar sar = new();
        for (int i = 0; i < 4; i++)
        {
            decimal close = 80m + sign * i / 2m;
            sar.Update(Make.Bar(close + 2m, close - 2m, close));
            Assert.False(sar.Flipped);
            if (i > 0)
            {
                Assert.Equal(sign, sar.Direction);
            }
        }
    }

    [Fact]
    public void Rate_of_change_loses_readiness_on_zero_base()
    {
        RateOfChange roc = new(1);
        roc.UpdateRaw(6m);
        roc.UpdateRaw(0m);
        Assert.True(roc.IsInitialized);
        roc.UpdateRaw(12m);
        Assert.False(roc.IsInitialized);
        Assert.Equal(0m, roc.Value);
        roc.UpdateRaw(18m);
        Assert.True(roc.IsInitialized);
        Assert.Equal(50m, roc.Value);
    }

    [Fact]
    public void Macd_needs_both_average_windows()
    {
        MovingAverageConvergenceDivergence macd = new(6, 3, 2);
        for (int i = 0; i < 6; i++)
        {
            Assert.False(macd.IsInitialized);
            macd.UpdateRaw(i);
        }

        Assert.True(macd.IsInitialized);
    }

    [Theory]
    [InlineData("BB", "k", "1,5")]
    [InlineData("PSAR", "step", "0,02")]
    [InlineData("SMA", "priceType", "999")]
    [InlineData("SMA", "priceType", "ask,bid")]
    [InlineData("EMA", "period", "?")]
    [InlineData("DC", "excludeCurrent", "sometimes")]
    [InlineData("ICHIMOKU", "displacement", "none")]
    [InlineData("SUPERTREND", "multiplier", "auto")]
    public void Invalid_explicit_fields_do_not_become_defaults(string name, string key, string value)
    {
        Assert.Throws<ArgumentException>(() => new BuiltinIndicatorFactory().Create(name,
            new Dictionary<string, string> { [key] = value }));
    }

    [Fact]
    public void An_unchanged_seed_does_not_move()
    {
        ExponentialMovingAverage ema = new(3);
        decimal seed = 4m / 3m;
        ema.UpdateRaw(seed);
        ema.UpdateRaw(seed);
        Assert.Equal(seed, ema.Value);
    }

    [Theory]
    [InlineData(14, 3)]
    [InlineData(21, 4)]
    [InlineData(24, 4)]
    public void Hull_uses_integer_root_for_the_last_average(int period, int root)
    {
        HullMovingAverage hma = new(period);
        int n = period + root - 1;
        for (int i = 1; i <= n; i++)
        {
            Assert.False(hma.IsInitialized);
            hma.UpdateRaw(i);
        }

        Assert.True(hma.IsInitialized);
        Check.Close(n + (period - 1 - 2 * (period / 2 - 1) - (root - 1)) / 3m, hma.Value);
    }

    [Fact]
    public void Expired_money_flow_leaves_a_neutral_index()
    {
        MoneyFlowIndex mfi = new(2);
        mfi.Update(Make.Bar(51m, 51m, 51m));
        mfi.Update(Make.Bar(53m, 52m, 52m));
        for (int i = 0; i < 3; i++)
        {
            mfi.Update(Make.Bar(53m, 53m, 53m));
        }

        Assert.Equal(50m, mfi.Value);
    }

    [Fact]
    public void Money_flow_direction_is_separate_from_notional_magnitude()
    {
        MoneyFlowIndex mfi = new(2);
        mfi.Update(Make.Bar(0m, 0m, 0m));
        mfi.Update(Make.Bar(-6m, -6m, -6m));
        mfi.Update(Make.Bar(2m, 2m, 2m));
        Assert.Equal(25m, mfi.Value);
    }

    [Fact]
    public void Adx_includes_flat_bars_in_the_seed_and_clears_zero_range()
    {
        AverageDirectionalIndex adx = new(2);
        foreach (int i in new[] { 9, 9, 9, 10 })
        {
            adx.UpdateRaw(i);
        }

        Assert.True(adx.IsInitialized);
        Assert.Equal(50m, adx.Value);
        adx = new(1);
        adx.UpdateRaw(10m);
        adx.UpdateRaw(11m);
        adx.UpdateRaw(11m);
        Assert.Equal(0m, adx.PlusDi);
        Assert.Equal(0m, adx.Value);
    }

    [Fact]
    public void Directional_ratio_survives_a_long_flat_period()
    {
        AverageDirectionalIndex adx = new(2);
        adx.UpdateRaw(75m);
        adx.Update(77m, 75m, 75m);
        adx.Update(77m, 74m, 75m);
        for (int i = 0; i < 160; i++)
        {
            adx.UpdateRaw(75m);
            Assert.Equal(40m, adx.PlusDi);
            Assert.Equal(20m, adx.MinusDi);
            Check.Close(100m / 3m, adx.Value);
        }
    }

    [Fact]
    public void Rsi_preserves_a_ratio_on_flat_prices()
    {
        RelativeStrengthIndex rsi = new(2);
        rsi.UpdateRaw(50m);
        rsi.UpdateRaw(53m);
        for (int i = 0; i < 150; i++)
        {
            rsi.UpdateRaw(47m);
            Check.Close(100m / 3m, rsi.Value);
        }
    }

    [Fact]
    public void Rsi_accumulates_before_division()
    {
        RelativeStrengthIndex rsi = new(14);
        for (int i = 0; i <= 14; i++)
        {
            rsi.UpdateRaw(i * 1e-28m);
        }

        rsi.UpdateRaw(13e-28m);
        Check.Close(1300m / 14m, rsi.Value);
    }

    [Theory]
    [InlineData(-15)]
    [InlineData(15)]
    [InlineData(0)]
    public void Regression_is_translation_and_scale_stable(int exponent)
    {
        LinearRegression regression = new(3);
        decimal x = exponent == 0 ? 100000000000000m + 1m / 3m : (decimal)Math.Pow(10d, exponent);
        regression.UpdateRaw(x);
        regression.UpdateRaw(exponent == 0 ? x : x * 2);
        regression.UpdateRaw(x);
        Assert.Equal(0m, regression.Slope);
        Assert.Equal(exponent == 0 ? 1m : 0m, regression.RSquared);
        if (exponent == 0)
        {
            Assert.Equal(x, regression.Intercept);
        }
    }

    [Theory]
    [InlineData(-15)]
    [InlineData(15)]
    [InlineData(0)]
    public void Spread_is_translation_and_scale_stable(int exponent)
    {
        RollingWindow window = new(3);
        decimal x = exponent == 0 ? 100000000000000m + 1m / 3m : (decimal)Math.Pow(10d, exponent);
        window.Add(x);
        window.Add(exponent == 0 ? x : x * 2m);
        Assert.Equal(exponent == 0 ? 0m : x / 2m, window.StandardDeviation());
        if (exponent == 0)
        {
            window.Add(x);
            Assert.Equal(0m, window.StandardDeviation());
        }
    }
}
