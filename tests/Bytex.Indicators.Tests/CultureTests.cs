using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

public class CultureTests
{
    [Fact]
    public void Decimal_indicator_names_are_formatted_invariantly_under_a_comma_culture()
    {
        BuiltinIndicatorFactory factory = new();

        using (new CommaDecimalCulture())
        {
            Assert.Equal("BB(20,2.5)", new BollingerBands(20, 2.5m).Name);
            Assert.Equal("KC(20,1.5,10)", new KeltnerChannel(20, 1.5m, 10).Name);
            Assert.Equal("SUPERTREND(10,2.5)", new Supertrend(10, 2.5m).Name);
            Assert.Equal("PSAR(0.02,0.2)", new ParabolicSar(0.02m, 0.2m).Name);

            Assert.Equal("BB(10,2.5)", factory.Create("BB", new Dictionary<string, string> { ["period"] = "10", ["k"] = "2.5" }).Name);
            Assert.Equal("KC(10,1.5,7)", factory.Create("KC", new Dictionary<string, string> { ["period"] = "10", ["k"] = "1.5", ["atr"] = "7" }).Name);
            Assert.Equal("SUPERTREND(10,2.5)", factory.Create("SUPERTREND", new Dictionary<string, string> { ["period"] = "10", ["multiplier"] = "2.5" }).Name);
            Assert.Equal("PSAR(0.02,0.2)", factory.Create("PSAR", new Dictionary<string, string> { ["step"] = "0.02", ["maximum"] = "0.2" }).Name);
        }
    }
}
