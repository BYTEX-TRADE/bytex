using Bytex.Core.Model;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using static Bytex.Core.Tests.Model.ModelFixtures;

namespace Bytex.Core.Tests.Model;

public class InverseMidpointTests
{
    [Theory]
    [InlineData("18", "76800.0", "0.00023438")] // 18/76800 = 0.000234375, round up to even
    [InlineData("9", "115200.0", "0.00007812")] // 9/115200 = 0.000078125, round down to even
    public void Inverse_notional_rounds_the_full_contract_value_once(string size, string price, string expected)
    {
        Money value = XbtUsdInverse().NotionalValue(Quantity.Parse(size), Price.Parse(price));

        Assert.Equal(new Money(D(expected), Currencies.BTC), value);
    }

    [Theory]
    [InlineData(OrderSide.Buy, "0.00000938")]
    [InlineData(OrderSide.Sell, "-0.00000938")]
    public void Inverse_pnl_rounds_half_a_satoshi_to_even_for_a_single_entry(OrderSide side, string expected)
    {
        CryptoPerpetual inverse = XbtUsdInverse();
        Position position = new(inverse, Fill(inverse, side, "18", "76800.0", "T-1"));

        // 18/76800 - 18/80000 = 0.000234375 - 0.000225 = 937.5 satoshis.
        Money pnl = new(D(expected), Currencies.BTC);
        Money mark = position.UnrealizedPnl(Price.Parse("80000.0"));

        position.Apply(Fill(inverse, side.Opposite(), "18", "80000.0", "T-2"));

        Assert.Equal((pnl, pnl), (mark, position.RealizedPnl));
    }
}
