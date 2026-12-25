using System.Globalization;
using Xunit;

namespace Bytex.Community.BasisFundingRegime.Tests;

public sealed class RollingDecimalStatsTests
{
    [Fact]
    public void DecimalSqrt_matches_independent_analytical_values()
    {
        Assert.Equal(0m, DecimalMath.Sqrt(0m));
        Assert.Equal(1m, DecimalMath.Sqrt(1m));
        Assert.Equal(2m, DecimalMath.Sqrt(4m));
        Assert.Equal(15m, DecimalMath.Sqrt(225m));
        Assert.True(Math.Abs(DecimalMath.Sqrt(2m) - 1.4142135623730950488m) < 0.000000000000001m);
        Assert.True(Math.Abs(DecimalMath.Sqrt(0.0004m) - 0.02m) < 0.000000000000001m);
    }

    [Fact]
    public void DecimalSqrt_throws_on_negative_input()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => DecimalMath.Sqrt(-0.01m));
    }

    [Fact]
    public void RollingDecimalStats_computes_exact_mean_std_and_zscore_across_eviction()
    {
        // Window of 4: [2, 4, 4, 6] => mean = 4, variance = (4+0+0+4)/4 = 2, std = sqrt(2).
        RollingDecimalStats stats = new(4);
        stats.Add(100m); // Will be evicted after 4 more adds.
        stats.Add(2m);
        stats.Add(4m);
        stats.Add(4m);
        stats.Add(6m);

        Assert.True(stats.IsFull);
        Assert.Equal(4, stats.Count);
        Assert.Equal(4m, stats.Mean);
        Assert.Equal(2m, stats.Variance);
        decimal expectedStd = DecimalMath.Sqrt(2m);
        Assert.Equal(expectedStd, stats.StandardDeviation);
        Assert.True(Math.Abs(stats.ZScore(6m) - (2m / expectedStd)) < 0.000000000001m);
    }

    [Fact]
    public void RollingDecimalStats_returns_zero_zscore_on_constant_series_and_resets_cleanly()
    {
        RollingDecimalStats stats = new(3);
        stats.Add(5m);
        stats.Add(5m);
        stats.Add(5m);

        Assert.Equal(0m, stats.StandardDeviation);
        Assert.Equal(0m, stats.ZScore(10m));

        stats.Reset();
        Assert.Equal(0, stats.Count);
        Assert.False(stats.IsFull);
        Assert.Equal(0m, stats.Mean);
    }

    [Fact]
    public void FloorToStep_never_rounds_up_past_limit()
    {
        Assert.Equal(1.230m, DecimalMath.FloorToStep(1.2399m, 0.01m));
        Assert.Equal(0m, DecimalMath.FloorToStep(0.0009m, 0.001m));
        Assert.Equal(0m, DecimalMath.FloorToStep(-5m, 0.01m));
    }

    [Fact]
    public void FormatFixed_stays_invariant_under_comma_decimal_culture()
    {
        CultureInfo original = CultureInfo.CurrentCulture;
        CultureInfo originalUi = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo commaCulture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
            commaCulture.NumberFormat.NumberDecimalSeparator = ",";
            commaCulture.NumberFormat.NumberGroupSeparator = ".";
            CultureInfo.CurrentCulture = commaCulture;
            CultureInfo.CurrentUICulture = commaCulture;

            Assert.Equal("1234.56", DecimalMath.FormatFixed(1234.564m, 2));
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
            CultureInfo.CurrentUICulture = originalUi;
        }
    }
}
