using Xunit;

namespace Bytex.Community.VolatilityRegimeBreakout.Tests;

public sealed class YangZhangVolatilityEstimatorTests
{
    private const decimal Tol = 0.000000000000000001m;

    private static void Close(decimal expected, decimal actual, decimal tol = Tol) =>
        Assert.True(Math.Abs(expected - actual) <= tol, $"Expected {expected} +/- {tol}, got {actual}.");

    [Fact]
    public void Warmup_requires_period_plus_one_bars()
    {
        YangZhangVolatilityEstimator yz = new(4);
        Assert.False(yz.HasInputs);
        Assert.False(yz.IsInitialized);

        for (int i = 0; i < 4; i++)
        {
            yz.Update(100m + i, 102m + i, 99m + i, 101m + i);
            Assert.True(yz.HasInputs);
            Assert.False(yz.IsInitialized);
        }

        yz.Update(104m, 106m, 103m, 105m);
        Assert.True(yz.IsInitialized);
        Assert.True(yz.Value > 0m);
    }

    [Fact]
    public void Optimal_k_matches_Yang_Zhang_2000_formula()
    {
        // k = 0.34 / (1.34 + (N + 1) / (N - 1))
        // For N = 14: (14 + 1) / (14 - 1) = 15 / 13
        decimal expected = 0.34m / (1.34m + 15m / 13m);
        YangZhangVolatilityEstimator yz = new(14);
        Close(expected, yz.OptimalK);
    }

    [Fact]
    public void Pure_overnight_gaps_with_flat_intraday_bars_yield_JumpShare_one()
    {
        // Every bar has O = H = L = C (zero intraday range, c = u = d = 0),
        // while alternating gaps create non-zero overnight variance sigma_o^2 > 0.
        YangZhangVolatilityEstimator yz = new(3);
        decimal[] levels = [100m, 105m, 100m, 105m];
        foreach (decimal p in levels)
        {
            yz.Update(p, p, p, p);
        }

        Assert.True(yz.IsInitialized);
        Assert.Equal(0m, yz.OpenCloseVariance);
        Assert.Equal(0m, yz.RogersSatchellVariance);
        Assert.True(yz.OvernightVariance > 0m);
        Assert.Equal(yz.OvernightVariance, yz.Variance);
        Assert.Equal(1m, yz.JumpShare);
    }

    [Fact]
    public void Pure_intraday_movement_with_zero_interbar_gaps_yields_JumpShare_zero()
    {
        // Open always equals previous close -> overnight return o_i = 0 identically.
        YangZhangVolatilityEstimator yz = new(3);
        (decimal O, decimal H, decimal L, decimal C)[] bars =
        [
            (100m, 102m, 99m, 101m),
            (101m, 104m, 100m, 103m),
            (103m, 105m, 101m, 102m),
            (102m, 106m, 101m, 105m),
        ];

        foreach ((decimal o, decimal h, decimal l, decimal c) in bars)
        {
            yz.Update(o, h, l, c);
        }

        Assert.True(yz.IsInitialized);
        Assert.Equal(0m, yz.OvernightVariance);
        Assert.Equal(0m, yz.JumpShare);
        Assert.True(yz.OpenCloseVariance > 0m);
        Assert.True(yz.RogersSatchellVariance > 0m);
        Close(yz.OptimalK * yz.OpenCloseVariance + (1m - yz.OptimalK) * yz.RogersSatchellVariance, yz.Variance);
    }

    [Theory]
    [InlineData("0.01")]
    [InlineData("7.5")]
    [InlineData("5000")]
    public void Property_positive_multiplicative_scale_invariance(string factorText)
    {
        decimal factor = decimal.Parse(factorText, System.Globalization.CultureInfo.InvariantCulture);
        YangZhangVolatilityEstimator a = new(5);
        YangZhangVolatilityEstimator b = new(5);

        (decimal O, decimal H, decimal L, decimal C)[] bars =
        [
            (100m, 103m, 99m, 102m),
            (102.5m, 106m, 101m, 105m),
            (104m, 107m, 103m, 104.5m),
            (106m, 109m, 105m, 108m),
            (107m, 108.5m, 104m, 105m),
            (105.5m, 110m, 105m, 109m),
        ];

        foreach ((decimal o, decimal h, decimal l, decimal c) in bars)
        {
            a.Update(o, h, l, c);
            b.Update(o * factor, h * factor, l * factor, c * factor);
        }

        Assert.True(a.IsInitialized);
        Close(a.Value, b.Value);
        Close(a.OvernightVariance, b.OvernightVariance);
        Close(a.OpenCloseVariance, b.OpenCloseVariance);
        Close(a.RogersSatchellVariance, b.RogersSatchellVariance);
        Close(a.JumpShare, b.JumpShare);
    }

    [Fact]
    public void Property_drift_independence_constant_geometric_trend_has_zero_volatility()
    {
        // A noiseless deterministic geometric trend where every bar advances by exactly 2% open-to-close
        // with zero gap and H = C, L = O has:
        // o_i = 0, c_i = ln(1.02) constant -> var(c_i) = 0, u_i = c_i and d_i = 0 -> RS_i = 0!
        YangZhangVolatilityEstimator yz = new(5);
        decimal price = 100m;
        for (int i = 0; i < 10; i++)
        {
            decimal next = price * 1.02m;
            yz.Update(price, next, price, next);
            price = next;
        }

        Assert.True(yz.IsInitialized);
        Close(0m, yz.Value, 0.0000000000001m);
    }

    [Fact]
    public void Invalid_prices_and_inconsistent_bars_are_rejected()
    {
        YangZhangVolatilityEstimator yz = new(3);
        Assert.Throws<ArgumentOutOfRangeException>(() => new YangZhangVolatilityEstimator(1));
        Assert.Throws<ArgumentOutOfRangeException>(() => yz.Update(0m, 10m, 1m, 5m));
        Assert.Throws<ArgumentOutOfRangeException>(() => yz.Update(10m, 9m, 8m, 9m));
        Assert.Throws<NotSupportedException>(() => yz.UpdateRaw(100m));
    }

    [Fact]
    public void Reset_restores_initial_state_and_replays_identically()
    {
        YangZhangVolatilityEstimator yz = new(3);
        (decimal O, decimal H, decimal L, decimal C)[] bars =
        [
            (100m, 102m, 99m, 101m),
            (102m, 105m, 101m, 104m),
            (103m, 106m, 102m, 103m),
            (104m, 107m, 103m, 106m),
        ];

        foreach ((decimal o, decimal h, decimal l, decimal c) in bars)
        {
            yz.Update(o, h, l, c);
        }

        decimal firstVal = yz.Value;
        decimal firstJump = yz.JumpShare;

        yz.Reset();
        Assert.False(yz.HasInputs);
        Assert.False(yz.IsInitialized);
        Assert.Equal(0m, yz.Value);

        foreach ((decimal o, decimal h, decimal l, decimal c) in bars)
        {
            yz.Update(o, h, l, c);
        }

        Assert.Equal(firstVal, yz.Value);
        Assert.Equal(firstJump, yz.JumpShare);
    }
}
