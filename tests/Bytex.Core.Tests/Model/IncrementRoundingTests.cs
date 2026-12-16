using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using static Bytex.Core.Tests.Model.ModelFixtures;

namespace Bytex.Core.Tests.Model;

public class IncrementRoundingTests
{
    [Theory]
    [InlineData("4500.3749999999999999999999999", "4500.25")]
    [InlineData("4500.1250000000000000000000001", "4500.25")]
    [InlineData("-4500.3749999999999999999999999", "-4500.25")]
    public void Prices_either_side_of_a_midpoint_round_to_the_closer_quarter_tick(string raw, string expected)
    {
        // The open interval (4500.125, 4500.375) belongs to 4500.25.
        Assert.Equal(Price.Parse(expected), EsFuture().MakePrice(D(raw)));
    }

    [Fact]
    public void A_quantity_below_one_lot_cannot_be_rounded_up_by_flooring()
    {
        Equity stock = new(EsFutureSpec() with { SizeIncrement = Quantity.Parse("25"), Multiplier = Quantity.Parse("1") });

        // 27 decimal places, one unit in the last place short of a complete lot.
        Assert.Equal(Quantity.Zero(0), stock.MakeQuantity(24.999999999999999999999999999m));
    }

    [Fact]
    public void A_quantity_above_half_a_lot_rounds_to_one_lot()
    {
        Equity stock = new(EsFutureSpec() with { SizeIncrement = Quantity.Parse("25"), Multiplier = Quantity.Parse("1") });

        Assert.Equal(Quantity.Parse("25"), stock.MakeQuantity(12.500000000000000000000000001m, roundDown: false));
    }
}
