using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

public sealed class TrueStrengthIndexTests
{
    // TSI = 100 * EMA(short, EMA(long, price change)) /
    //               EMA(short, EMA(long, absolute price change)).
    // The reference below evaluates each EMA recurrence from the formula, independently of the indicator classes.
    [Fact]
    public void Matches_the_double_ema_definition()
    {
        const int longPeriod = 3;
        const int shortPeriod = 2;
        decimal[] prices = [100m, 101m, 99m, 102m, 100m, 101m, 97m];
        TrueStrengthIndex tsi = new(longPeriod, shortPeriod);

        foreach (decimal price in prices)
        {
            tsi.UpdateRaw(price);
        }

        Assert.True(tsi.IsInitialized);
        Assert.InRange(tsi.Value, -100m, 100m);
        Check.Close(Reference(prices, longPeriod, shortPeriod), tsi.Value);
    }

    [Fact]
    public void Waits_for_the_longer_smoothing_period_and_resets()
    {
        TrueStrengthIndex tsi = new(longPeriod: 3, shortPeriod: 2);

        tsi.UpdateRaw(10m);
        tsi.UpdateRaw(11m);
        tsi.UpdateRaw(12m);
        Assert.False(tsi.IsInitialized);

        tsi.UpdateRaw(13m);
        Assert.True(tsi.IsInitialized);

        tsi.Reset();

        Assert.False(tsi.HasInputs);
        Assert.False(tsi.IsInitialized);
        Assert.Equal(0m, tsi.Value);

        tsi.UpdateRaw(10m);
        Assert.True(tsi.HasInputs);
        Assert.False(tsi.IsInitialized);
    }

    [Fact]
    public void Flat_prices_produce_zero_after_warmup()
    {
        TrueStrengthIndex tsi = new(longPeriod: 3, shortPeriod: 2);

        for (int i = 0; i < 4; i++)
        {
            tsi.UpdateRaw(42m);
        }

        Assert.True(tsi.IsInitialized);
        Assert.Equal(0m, tsi.Value);
    }

    [Fact]
    public void Monotonic_price_changes_reach_the_signed_limits()
    {
        TrueStrengthIndex rising = new(longPeriod: 2, shortPeriod: 2);
        TrueStrengthIndex falling = new(longPeriod: 2, shortPeriod: 2);
        foreach (decimal price in new[] { 10m, 11m, 12m })
        {
            rising.UpdateRaw(price);
        }

        foreach (decimal price in new[] { 12m, 11m, 10m })
        {
            falling.UpdateRaw(price);
        }

        Assert.Equal(100m, rising.Value);
        Assert.Equal(-100m, falling.Value);
    }

    [Theory]
    [InlineData(0, 2)]
    [InlineData(2, 0)]
    public void Both_periods_must_be_positive(int longPeriod, int shortPeriod)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new TrueStrengthIndex(longPeriod, shortPeriod));
    }

    [Fact]
    public void One_period_smoothing_tracks_the_latest_momentum()
    {
        TrueStrengthIndex tsi = new(longPeriod: 1, shortPeriod: 1);

        tsi.UpdateRaw(8m);
        Assert.False(tsi.IsInitialized);

        tsi.UpdateRaw(9m);
        Assert.True(tsi.IsInitialized);
        Assert.Equal(100m, tsi.Value);

        tsi.UpdateRaw(8m);
        Assert.Equal(-100m, tsi.Value);

        tsi.UpdateRaw(8m);
        Assert.Equal(0m, tsi.Value);
    }

    [Fact]
    public void Short_period_longer_than_long_period_controls_warmup()
    {
        const int longPeriod = 2;
        const int shortPeriod = 4;
        decimal[] prices = [100m, 103m, 101m, 105m, 104m];
        TrueStrengthIndex tsi = new(longPeriod, shortPeriod);

        foreach (decimal price in prices[..^1])
        {
            tsi.UpdateRaw(price);
        }

        Assert.False(tsi.IsInitialized);

        tsi.UpdateRaw(prices[^1]);

        Assert.True(tsi.IsInitialized);
        Check.Close(Reference(prices, longPeriod, shortPeriod), tsi.Value);
    }

    [Fact]
    public void Large_alternating_momentum_stays_finite_and_bounded()
    {
        const decimal jump = 1_000_000_000_000_000_000_000_000_000m;
        TrueStrengthIndex tsi = new(longPeriod: 1, shortPeriod: 1);

        foreach (decimal price in new[] { 0m, jump, 0m, jump, 0m })
        {
            tsi.UpdateRaw(price);
            if (tsi.IsInitialized)
            {
                Assert.InRange(tsi.Value, -100m, 100m);
            }
        }

        Assert.Equal(-100m, tsi.Value);
    }

    [Fact]
    public void Overflowing_changes_preserve_direction_and_the_actual_previous_price()
    {
        TrueStrengthIndex tsi = new(longPeriod: 1, shortPeriod: 1);

        tsi.UpdateRaw(decimal.MaxValue);
        tsi.UpdateRaw(-1m);
        Assert.True(tsi.IsInitialized);
        Assert.Equal(-100m, tsi.Value);

        tsi.UpdateRaw(0m);
        Assert.Equal(100m, tsi.Value);

        tsi.UpdateRaw(decimal.MinValue);
        tsi.UpdateRaw(decimal.MaxValue);
        Assert.Equal(100m, tsi.Value);

        tsi.UpdateRaw(decimal.MaxValue);
        Assert.Equal(0m, tsi.Value);
    }

    [Fact]
    public void Minimum_decimal_momentum_preserves_smoothing_across_a_reversal()
    {
        TrueStrengthIndex tsi = new(longPeriod: 3, shortPeriod: 1);

        tsi.UpdateRaw(0m);
        tsi.UpdateRaw(decimal.MinValue);
        tsi.UpdateRaw(0m);
        Assert.False(tsi.IsInitialized);

        // With alpha = 1/2 the signed EMA goes from -M to 0, -M/2 and M/4. The absolute EMA stays at M.
        tsi.UpdateRaw(decimal.MinValue);
        Assert.True(tsi.IsInitialized);
        Check.Close(-50m, tsi.Value);

        tsi.UpdateRaw(0m);
        Check.Close(25m, tsi.Value);
    }

    [Theory]
    [InlineData(116, 1)]
    [InlineData(1, 116)]
    public void Clipped_momentum_survives_ema_rounding(int longPeriod, int shortPeriod)
    {
        TrueStrengthIndex tsi = new(longPeriod, shortPeriod);

        // The first change clips to M. The next is M - 1. At period 116 the
        // two separately rounded EMA terms would sum to M + 0.5.
        tsi.UpdateRaw(decimal.MinValue);
        tsi.UpdateRaw(1m);
        tsi.UpdateRaw(decimal.MaxValue);

        for (int changes = 2; changes < 116; changes++)
        {
            Assert.False(tsi.IsInitialized);
            tsi.UpdateRaw(decimal.MaxValue);
        }

        Assert.True(tsi.IsInitialized);
        Assert.Equal(100m, tsi.Value);
        tsi.UpdateRaw(decimal.MaxValue);
        Assert.Equal(100m, tsi.Value);
    }

    [Fact]
    public void Matches_hand_calculated_value_at_different_price_scales()
    {
        // For changes +1, -2, +3, the final signed and absolute double EMAs
        // are 5/6 and 35/18. Their ratio is 3/7 at every positive scale.
        foreach (decimal scale in new[] { 0.001m, 1m, 1000m })
        {
            TrueStrengthIndex tsi = new(3, 2);
            foreach (decimal price in new[] { 100m, 101m, 99m, 102m })
            {
                tsi.UpdateRaw(price * scale);
            }

            Assert.True(tsi.IsInitialized);
            Check.Close(300m / 7m, tsi.Value);
        }
    }

    [Fact]
    public void Preserves_the_momentum_ratio_through_a_long_flat_run()
    {
        TrueStrengthIndex tsi = new(4, 1);
        tsi.UpdateRaw(50m);
        tsi.UpdateRaw(53m);

        // After +3 and -6 the signed and absolute EMAs are -0.6 and 4.2.
        // Every further flat change multiplies both by 0.6.
        for (int i = 0; i < 150; i++)
        {
            tsi.UpdateRaw(47m);
            if (i >= 2)
            {
                Assert.True(tsi.IsInitialized);
                Check.Close(-100m / 7m, tsi.Value);
            }
        }

        // A full-range change must return the averages to native units.
        tsi.UpdateRaw(decimal.MaxValue);
        Assert.Equal(100m, tsi.Value);
    }

    [Fact]
    public void Both_stages_keep_decaying_and_accept_a_tiny_move_after_rescaling()
    {
        TrueStrengthIndex tsi = new(3, 3);
        tsi.UpdateRaw(1m);
        tsi.UpdateRaw(2m);
        tsi.UpdateRaw(0m);

        const decimal tick = 1e-28m;
        decimal scaledTick = 2m * tick;

        // After +1, -2 and n flat changes, the short averages are
        // (1 - n) / (4 * 2^n) and (5 + 3n) / (4 * 2^n).
        for (int n = 1; n <= 120; n++)
        {
            tsi.UpdateRaw(0m);
            Assert.True(tsi.IsInitialized);
            Check.Close(100m * (1m - n) / (5m + 3m * n), tsi.Value);
            scaledTick *= 2m;
        }

        // The next change contributes tick / 4 to both short averages.
        // Multiply numerator and denominator by 4 * 2^121.
        tsi.UpdateRaw(tick);
        Check.Close(
            100m * (scaledTick - 120m) / (scaledTick + 368m),
            tsi.Value);
    }

    private static decimal Reference(IReadOnlyList<decimal> prices, int longPeriod, int shortPeriod)
    {
        decimal longMomentum = 0m;
        decimal longAbsoluteMomentum = 0m;
        decimal shortMomentum = 0m;
        decimal shortAbsoluteMomentum = 0m;
        decimal longAlpha = 2m / (longPeriod + 1);
        decimal shortAlpha = 2m / (shortPeriod + 1);

        for (int i = 1; i < prices.Count; i++)
        {
            decimal momentum = prices[i] - prices[i - 1];
            decimal absoluteMomentum = Math.Abs(momentum);

            if (i == 1)
            {
                longMomentum = momentum;
                longAbsoluteMomentum = absoluteMomentum;
                shortMomentum = longMomentum;
                shortAbsoluteMomentum = longAbsoluteMomentum;
                continue;
            }

            longMomentum = (longAlpha * momentum) + ((1m - longAlpha) * longMomentum);
            longAbsoluteMomentum = (longAlpha * absoluteMomentum) + ((1m - longAlpha) * longAbsoluteMomentum);
            shortMomentum = (shortAlpha * longMomentum) + ((1m - shortAlpha) * shortMomentum);
            shortAbsoluteMomentum = (shortAlpha * longAbsoluteMomentum) + ((1m - shortAlpha) * shortAbsoluteMomentum);
        }

        return shortAbsoluteMomentum == 0m ? 0m : 100m * shortMomentum / shortAbsoluteMomentum;
    }
}
