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

    [Theory]
    [InlineData("1", "0")]
    [InlineData("10", "1")]
    [InlineData("100", "2")]
    [InlineData("1000000000000", "12")]
    [InlineData("0.1", "-1")]
    [InlineData("0.0001", "-4")]
    public void Log10_of_integer_powers_of_ten_is_exact(string value, string expected)
    {
        Assert.Equal(Series.Parse(expected)[0], DecimalMath.Log10(Series.Parse(value)[0]));
    }

    [Fact]
    public void Ln_and_Log10_match_published_constants_well_beyond_double_precision()
    {
        // ln(2) = 0.693147180559945309417232121458... (OEIS A002162)
        // ln(10) = 2.302585092994045684017991454684... (OEIS A002392)
        // log10(2) = 0.301029995663981195213738894724... (OEIS A007524)
        // log10(14) = 1.146128035678238025925955153317...
        Check.Close(0.6931471805599453094172321215m, DecimalMath.Ln(2m), 0.0000000000000000000000001m);
        Check.Close(2.3025850929940456840179914547m, DecimalMath.Ln(10m), 0.0000000000000000000000001m);
        Check.Close(0.3010299956639811952137388947m, DecimalMath.Log10(2m), 0.0000000000000000000000001m);
        Check.Close(1.1461280356782380259259551533m, DecimalMath.Log10(14m), 0.0000000000000000000000001m);
    }

    [Theory]
    [InlineData("0.00000000000000000000000001")]
    [InlineData("0.125")]
    [InlineData("0.75")]
    [InlineData("1.5")]
    [InlineData("7")]
    [InlineData("12345.6789")]
    [InlineData("10000000000000000000000000")]
    public void Ln_satisfies_inverse_and_product_identities(string text)
    {
        decimal value = Series.Parse(text)[0];
        decimal lnVal = DecimalMath.Ln(value);
        decimal lnRecip = DecimalMath.Ln(1m / value);
        Check.Close(0m, lnVal + lnRecip, 0.000000000000000000000001m);

        decimal lnDouble = DecimalMath.Ln(value * 2m);
        Check.Close(lnVal + DecimalMath.Ln(2m), lnDouble, 0.000000000000000000000001m);
    }

    [Fact]
    public void Ln_agrees_with_independent_bisection()
    {
        foreach (decimal value in new[] { 0.25m, 1.37m, 2m, 3.5m, 14m, 250m })
        {
            Check.Close(Reference.LnByBisection(value), DecimalMath.Ln(value), 0.000000000000000000000001m);
        }
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("-0.0001")]
    public void Non_positive_values_are_rejected_by_logarithms(string text)
    {
        decimal value = Series.Parse(text)[0];
        Assert.Throws<ArgumentOutOfRangeException>(() => DecimalMath.Ln(value));
        Assert.Throws<ArgumentOutOfRangeException>(() => DecimalMath.Log10(value));
    }
}
