using Bytex.Core.Model;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

public class TrueStrengthIndexTests
{
    [Fact]
    public void Matches_exact_rational_reference_values_on_mixed_price_series()
    {
        // Independent exact rational derivation for TSI(long=3, short=2, signal=2)
        // on prices [100, 102, 101, 104, 103, 106, 105, 108]:
        //   alpha_long   = 2 / (3 + 1) = 1/2
        //   alpha_short  = 2 / (2 + 1) = 2/3
        //   alpha_signal = 2 / (2 + 1) = 2/3
        // Warm-up completes on bar 3 + 2 + 2 - 1 = 6.
        TrueStrengthIndex tsi = new(longPeriod: 3, shortPeriod: 2, signalPeriod: 2);
        decimal[] prices = [100m, 102m, 101m, 104m, 103m, 106m, 105m, 108m];

        for (int i = 0; i < 4; i++)
        {
            tsi.UpdateRaw(prices[i]);
            Assert.True(tsi.HasInputs);
            Assert.False(tsi.IsInitialized);
            Assert.Equal(0m, tsi.Value);
            Assert.Equal(0m, tsi.Signal);
            Assert.Equal(0m, tsi.Histogram);
        }

        // Bar 5: double-smoothed momentum is initialized (TSI = 500/11), signal has 1 sample so not yet initialized.
        tsi.UpdateRaw(prices[4]);
        Assert.False(tsi.IsInitialized);
        Check.Close(500m / 11m, tsi.Value, because: "bar 5 TSI");
        Check.Close(500m / 11m, tsi.Signal, because: "bar 5 Signal");
        Check.Close(0m, tsi.Histogram, because: "bar 5 Histogram");

        // Bar 6: signal line completes warm-up.
        tsi.UpdateRaw(prices[5]);
        Assert.True(tsi.IsInitialized);
        Check.Close(2020m / 31m, tsi.Value, because: "bar 6 TSI");
        Check.Close(19980m / 341m, tsi.Signal, because: "bar 6 Signal");
        Check.Close(2240m / 341m, tsi.Histogram, because: "bar 6 Histogram");

        // Bar 7: pullback reduces TSI below Signal (negative Histogram).
        tsi.UpdateRaw(prices[6]);
        Assert.True(tsi.IsInitialized);
        Check.Close(30100m / 787m, tsi.Value, because: "bar 7 TSI");
        Check.Close(36252460m / 805101m, tsi.Signal, because: "bar 7 Signal");
        Check.Close(-5460160m / 805101m, tsi.Histogram, because: "bar 7 Histogram");

        // Bar 8: rebound lifts TSI back above Signal (positive Histogram).
        tsi.UpdateRaw(prices[7]);
        Assert.True(tsi.IsInitialized);
        Check.Close(349100m / 5597m, tsi.Value, because: "bar 8 TSI");
        Check.Close(765026536820m / 13518450891m, tsi.Signal, because: "bar 8 Signal");
        Check.Close(78155740480m / 13518450891m, tsi.Histogram, because: "bar 8 Histogram");
    }

    [Fact]
    public void Monotonic_uptrend_converges_to_positive_100()
    {
        TrueStrengthIndex tsi = new(longPeriod: 5, shortPeriod: 3, signalPeriod: 3);

        for (int i = 0; i < 20; i++)
        {
            tsi.UpdateRaw(100m + i * 2.5m);
        }

        Assert.True(tsi.IsInitialized);
        Check.Close(100m, tsi.Value);
        Check.Close(100m, tsi.Signal);
        Check.Close(0m, tsi.Histogram);
    }

    [Fact]
    public void Monotonic_downtrend_converges_to_negative_100()
    {
        TrueStrengthIndex tsi = new(longPeriod: 5, shortPeriod: 3, signalPeriod: 3);

        for (int i = 0; i < 20; i++)
        {
            tsi.UpdateRaw(500m - i * 3m);
        }

        Assert.True(tsi.IsInitialized);
        Check.Close(-100m, tsi.Value);
        Check.Close(-100m, tsi.Signal);
        Check.Close(0m, tsi.Histogram);
    }

    [Fact]
    public void Flat_prices_produce_zero_without_division_by_zero()
    {
        TrueStrengthIndex tsi = new(longPeriod: 4, shortPeriod: 3, signalPeriod: 2);

        for (int i = 0; i < 15; i++)
        {
            tsi.UpdateRaw(42.5m);
        }

        Assert.True(tsi.IsInitialized);
        Assert.Equal(0m, tsi.Value);
        Assert.Equal(0m, tsi.Signal);
        Assert.Equal(0m, tsi.Histogram);
    }

    [Fact]
    public void Outputs_are_bounded_between_minus_100_and_plus_100()
    {
        TrueStrengthIndex tsi = new(longPeriod: 6, shortPeriod: 3, signalPeriod: 4);

        foreach (Ohlcv bar in Series.Bars)
        {
            tsi.Update(Make.Bar(bar));
            Assert.InRange(tsi.Value, -100m, 100m);
            Assert.InRange(tsi.Signal, -100m, 100m);
            Check.Close(tsi.Value - tsi.Signal, tsi.Histogram);
        }

        Assert.True(tsi.IsInitialized);
    }

    [Fact]
    public void Is_invariant_to_price_shift_and_positive_scaling()
    {
        TrueStrengthIndex baseline = new(longPeriod: 5, shortPeriod: 3, signalPeriod: 3);
        TrueStrengthIndex shifted = new(longPeriod: 5, shortPeriod: 3, signalPeriod: 3);
        TrueStrengthIndex scaled = new(longPeriod: 5, shortPeriod: 3, signalPeriod: 3);

        foreach (Ohlcv bar in Series.Bars)
        {
            baseline.UpdateRaw(bar.Close);
            shifted.UpdateRaw(bar.Close + 10_000m);
            scaled.UpdateRaw(bar.Close * 250m);

            if (baseline.IsInitialized)
            {
                Check.Close(baseline.Value, shifted.Value, because: "additive shift invariance");
                Check.Close(baseline.Signal, shifted.Signal, because: "additive shift signal invariance");
                Check.Close(baseline.Value, scaled.Value, because: "multiplicative scale invariance");
                Check.Close(baseline.Signal, scaled.Signal, because: "multiplicative scale signal invariance");
            }
        }

        Assert.True(baseline.IsInitialized);
    }

    [Fact]
    public void Large_prices_do_not_overflow_decimal_arithmetic()
    {
        TrueStrengthIndex tsi = new(longPeriod: 4, shortPeriod: 2, signalPeriod: 2);
        decimal basePrice = 1_000_000_000_000_000_000m;

        for (int i = 0; i < 12; i++)
        {
            tsi.UpdateRaw(basePrice + (i % 3 == 0 ? 5_000_000_000m : -2_000_000_000m) * (i + 1));
        }

        Assert.True(tsi.IsInitialized);
        Assert.InRange(tsi.Value, -100m, 100m);
        Assert.InRange(tsi.Signal, -100m, 100m);
    }

    [Fact]
    public void Respects_configured_PriceType_on_quotes()
    {
        TrueStrengthIndex bidTsi = new(longPeriod: 2, shortPeriod: 2, signalPeriod: 2, priceType: PriceType.Bid);
        TrueStrengthIndex askTsi = new(longPeriod: 2, shortPeriod: 2, signalPeriod: 2, priceType: PriceType.Ask);

        // Rising bids with falling asks must produce opposite-sign TSI readings.
        for (int i = 0; i < 8; i++)
        {
            bidTsi.Update(Make.Quote(bid: 100m + i, ask: 200m - i));
            askTsi.Update(Make.Quote(bid: 100m + i, ask: 200m - i));
        }

        Assert.True(bidTsi.IsInitialized);
        Assert.True(askTsi.IsInitialized);
        Check.Close(100m, bidTsi.Value);
        Check.Close(-100m, askTsi.Value);
    }

    [Theory]
    [InlineData(0, 13, 7)]
    [InlineData(-5, 13, 7)]
    [InlineData(25, 0, 7)]
    [InlineData(25, -1, 7)]
    [InlineData(25, 13, 0)]
    [InlineData(25, 13, -3)]
    public void Rejects_non_positive_periods(int longPeriod, int shortPeriod, int signalPeriod)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new TrueStrengthIndex(longPeriod, shortPeriod, signalPeriod));
    }

    [Fact]
    public void Exposes_configured_periods_and_resets_cleanly()
    {
        TrueStrengthIndex tsi = new(longPeriod: 10, shortPeriod: 5, signalPeriod: 4);
        Assert.Equal(10, tsi.LongPeriod);
        Assert.Equal(5, tsi.ShortPeriod);
        Assert.Equal(4, tsi.SignalPeriod);
        Assert.Equal("TSI(10,5,4)", tsi.Name);

        foreach (Ohlcv bar in Series.Bars)
        {
            tsi.Update(Make.Bar(bar));
        }

        decimal firstValue = tsi.Value;
        decimal firstSignal = tsi.Signal;
        decimal firstHistogram = tsi.Histogram;
        Assert.True(tsi.IsInitialized);

        tsi.Reset();
        Assert.False(tsi.HasInputs);
        Assert.False(tsi.IsInitialized);
        Assert.Equal(0m, tsi.Value);
        Assert.Equal(0m, tsi.Signal);
        Assert.Equal(0m, tsi.Histogram);

        foreach (Ohlcv bar in Series.Bars)
        {
            tsi.Update(Make.Bar(bar));
        }

        Assert.Equal(firstValue, tsi.Value);
        Assert.Equal(firstSignal, tsi.Signal);
        Assert.Equal(firstHistogram, tsi.Histogram);
    }
}
