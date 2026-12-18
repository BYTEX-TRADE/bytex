using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Why: an indicator's Name is its public identity (ToString returns it, the
// factory tests pin "BB(10,2.5)"), and the comma is also the parameter
// separator. A name built with the current culture reads "BB(10,2,5)" on a
// comma-decimal machine, which no longer says which number is which.
// CONTRIBUTING: a bare decimal in interpolation is not safe; output that
// leaves the process is written invariantly and gets a hostile-culture test.
public class CultureTests
{
    [Fact]
    public void Decimal_parameters_in_indicator_names_read_the_same_under_a_comma_decimal_culture()
    {
        using CommaDecimalCulture culture = new();

        Assert.Equal("BB(10,2.5)", new BollingerBands(10, 2.5m).Name);
        Assert.Equal("KC(20,1.5,10)", new KeltnerChannel(20, 1.5m, 10).Name);
        Assert.Equal("SUPERTREND(10,2.5)", new Supertrend(10, 2.5m).Name);
        // Even the defaults: PSAR's own step and maximum are fractional.
        Assert.Equal("PSAR(0.02,0.2)", new ParabolicSar().Name);
    }
}
