using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Bollinger bands depend on this square root; a double-precision result would show up in the 16th digit.
public class DecimalMathTests
{
    [Theory]
    [InlineData("0", "0")]
    [InlineData("1", "1")]
    [InlineData("4", "2")]
    [InlineData("2.25", "1.5")]
    [InlineData("0.0001", "0.01")]
    [InlineData("152399025", "12345")]
    [InlineData("100000000000000000000", "10000000000")]
    public void Perfect_squares_have_exact_roots(string value, string expected)
    {
        Assert.Equal(Series.Parse(expected)[0], DecimalMath.Sqrt(Series.Parse(value)[0]));
    }

    [Fact]
    public void The_root_of_two_is_correct_well_beyond_double_precision()
    {
        // sqrt(2) = 1.41421356237309504880168872420969807856967... (OEIS A002193)
        Check.Close(1.4142135623730950488016887242m, DecimalMath.Sqrt(2m), 0.0000000000000000000000001m);
    }

    [Theory]
    [InlineData("0.0000000000000000000000000001")]
    [InlineData("0.000000000003")]
    [InlineData("7")]
    [InlineData("98765.4321")]
    [InlineData("12345678901234567890.123456789")]
    public void Squaring_the_root_gives_the_value_back(string text)
    {
        decimal value = Series.Parse(text)[0];

        decimal root = DecimalMath.Sqrt(value);

        // Relative error of 1e-24: the absolute error of root * root scales with the value.
        Check.Close(value, root * root, Math.Max(value, 1m) * 0.000000000000000000000001m);
    }

    [Fact]
    public void It_agrees_with_an_independent_bisection()
    {
        foreach (decimal value in new[] { 0.5m, 3m, 10m, 1234.5678m })
        {
            Check.Close(Reference.SqrtByBisection(value), DecimalMath.Sqrt(value), 0.0000000000000000000000001m);
        }
    }

    [Fact]
    public void A_negative_value_is_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => DecimalMath.Sqrt(-0.0001m));
    }

    [Fact]
    public void Natural_log_of_one_is_exact_zero()
    {
        Assert.Equal(0m, DecimalMath.Ln(1m));
    }

    [Fact]
    public void Natural_log_of_two_and_ten_are_accurate_beyond_double_precision()
    {
        // ln(2)  = 0.693147180559945309417232121458176568...
        // ln(10) = 2.302585092994045684017991454684364207...
        Check.Close(0.6931471805599453094172321215m, DecimalMath.Ln(2m), 0.0000000000000000000000001m);
        Check.Close(2.3025850929940456840179914547m, DecimalMath.Ln(10m), 0.0000000000000000000000001m);
    }

    [Theory]
    [InlineData("0.0000000000000000000000000001", "10000000000000000000000000000")]
    [InlineData("0.25", "4")]
    [InlineData("1.5", "3.2")]
    [InlineData("7", "19")]
    [InlineData("123456.789", "0.000987654")]
    public void Natural_log_satisfies_product_identity_across_extreme_scales(string leftText, string rightText)
    {
        decimal left = Series.Parse(leftText)[0];
        decimal right = Series.Parse(rightText)[0];

        Check.Close(DecimalMath.Ln(left * right), DecimalMath.Ln(left) + DecimalMath.Ln(right), 0.000000000000000000000001m);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-0.0001")]
    [InlineData("-100")]
    public void Natural_log_rejects_non_positive_values(string text)
    {
        decimal value = Series.Parse(text)[0];
        Assert.Throws<ArgumentOutOfRangeException>(() => DecimalMath.Ln(value));
    }
}
