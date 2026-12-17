using Bytex.Core.Model;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

public class ZeroLagExponentialMovingAverageTests
{
    [Fact]
    public void Matches_exact_rational_reference_values_bar_for_bar()
    {
        // Period = 5 -> Lag = (5 - 1) / 2 = 2, Alpha = 2 / 6 = 1/3.
        // Window fills on bar 3; inner EMA initializes on its 5th input (bar 7).
        decimal[] prices = [10m, 12m, 15m, 14m, 18m, 21m, 20m, 26m];
        (bool Initialized, decimal Expected)[] reference =
        [
            (false, 0m),
            (false, 0m),
            (false, 20m),
            (false, 56m / 3m),
            (false, 175m / 9m),
            (false, 602m / 27m),
            (true, 1798m / 81m),
            (true, 6107m / 243m),
        ];

        ZeroLagExponentialMovingAverage zlema = new(5);

        Assert.Equal("ZLEMA(5)", zlema.Name);
        Assert.Equal(5, zlema.Period);
        Assert.Equal(2, zlema.Lag);
        Check.Close(1m / 3m, zlema.Alpha);

        for (int i = 0; i < prices.Length; i++)
        {
            zlema.UpdateRaw(prices[i]);
            Assert.Equal(i + 1, zlema.Count);
            Assert.True(zlema.HasInputs);
            Assert.Equal(reference[i].Initialized, zlema.IsInitialized);
            Check.Close(reference[i].Expected, zlema.Value, because: $"bar {i + 1}");
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void When_lag_is_zero_it_matches_EMA_exactly(int period)
    {
        ZeroLagExponentialMovingAverage zlema = new(period);
        ExponentialMovingAverage ema = new(period);

        Assert.Equal(0, zlema.Lag);

        foreach (Ohlcv bar in Series.Bars)
        {
            zlema.UpdateRaw(bar.Close);
            ema.UpdateRaw(bar.Close);

            Assert.Equal(ema.IsInitialized, zlema.IsInitialized);
            Assert.Equal(ema.Value, zlema.Value);
        }
    }

    [Fact]
    public void On_a_constant_series_it_equals_that_constant_exactly()
    {
        const decimal constant = 42317.75m;
        ZeroLagExponentialMovingAverage zlema = new(9);

        for (int i = 0; i < 30; i++)
        {
            zlema.UpdateRaw(constant);
        }

        Assert.True(zlema.IsInitialized);
        Assert.Equal(constant, zlema.Value);
    }

    [Fact]
    public void On_a_linear_ramp_it_converges_with_zero_phase_lag()
    {
        // For odd period N, Lag = (N - 1) / 2 equals the exact steady-state EMA lag on a linear ramp.
        // Thus adjusted_t = p_t + slope * Lag shifts the input forward by Lag, canceling EMA lag completely.
        const int period = 7;
        const decimal intercept = 100m;
        const decimal slope = 3.5m;
        ZeroLagExponentialMovingAverage zlema = new(period);
        ExponentialMovingAverage ema = new(period);

        decimal lastPrice = 0m;
        for (int t = 0; t < 200; t++)
        {
            lastPrice = intercept + slope * t;
            zlema.UpdateRaw(lastPrice);
            ema.UpdateRaw(lastPrice);
        }

        Assert.True(zlema.IsInitialized);
        Check.Close(lastPrice, zlema.Value, tolerance: 0.0000000001m, because: "ZLEMA cancels steady-state ramp lag");
        Check.Close(lastPrice - slope * zlema.Lag, ema.Value, tolerance: 0.0000000001m, because: "plain EMA lags by slope * Lag");
    }

    [Fact]
    public void Respects_affine_shift_and_scale_invariance()
    {
        const decimal shift = 5000m;
        const decimal scale = 2.5m;
        ZeroLagExponentialMovingAverage baseline = new(9);
        ZeroLagExponentialMovingAverage shifted = new(9);
        ZeroLagExponentialMovingAverage scaled = new(9);

        foreach (Ohlcv bar in Series.Bars)
        {
            baseline.UpdateRaw(bar.Close);
            shifted.UpdateRaw(bar.Close + shift);
            scaled.UpdateRaw(bar.Close * scale);

            if (baseline.IsInitialized)
            {
                Check.Close(baseline.Value + shift, shifted.Value, tolerance: 0.000000000001m);
                Check.Close(baseline.Value * scale, scaled.Value, tolerance: 0.000000000001m);
            }
        }
    }

    [Fact]
    public void Handles_large_prices_without_decimal_overflow()
    {
        // Large prices near 10^27 would overflow `2m * value` if multiplied by 2 first;
        // `value + (value - oldest)` keeps the intermediate delta small.
        const decimal basePrice = 40_000_000_000_000_000_000_000_000m; // 4e25
        ZeroLagExponentialMovingAverage zlema = new(5);

        for (int i = 0; i < 15; i++)
        {
            zlema.UpdateRaw(basePrice + i * 100m);
        }

        Assert.True(zlema.IsInitialized);
        Assert.True(zlema.Value > basePrice);
    }

    [Theory]
    [InlineData(PriceType.Bid, 99)]
    [InlineData(PriceType.Ask, 101)]
    [InlineData(PriceType.Mid, 100)]
    public void Respects_PriceType_on_quote_ticks(PriceType priceType, decimal expected)
    {
        ZeroLagExponentialMovingAverage zlema = new(1, priceType);

        zlema.Update(Make.Quote(bid: 99m, ask: 101m));

        Assert.True(zlema.IsInitialized);
        Assert.Equal(expected, zlema.Value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-10)]
    public void Rejects_non_positive_periods(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ZeroLagExponentialMovingAverage(period));
    }

    [Fact]
    public void Reset_restores_initial_state_and_replays_identically()
    {
        ZeroLagExponentialMovingAverage zlema = new(7);

        List<decimal> first = [];
        foreach (Ohlcv bar in Series.Bars)
        {
            zlema.Update(Make.Bar(bar));
            first.Add(zlema.Value);
        }

        zlema.Reset();
        Assert.False(zlema.HasInputs);
        Assert.False(zlema.IsInitialized);
        Assert.Equal(0, zlema.Count);
        Assert.Equal(0m, zlema.Value);

        List<decimal> second = [];
        foreach (Ohlcv bar in Series.Bars)
        {
            zlema.Update(Make.Bar(bar));
            second.Add(zlema.Value);
        }

        Assert.Equal(first, second);
    }
}
