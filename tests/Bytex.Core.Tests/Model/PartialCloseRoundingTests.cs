using Bytex.Core.Model;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using static Bytex.Core.Tests.Model.ModelFixtures;

namespace Bytex.Core.Tests.Model;

public class PartialCloseRoundingTests
{
    private static readonly Equity _stock = new(EsFutureSpec() with
    {
        Id = MarketKey.Parse("bx-market:v2/SIM/ABC"),
        PriceIncrement = Price.Parse("0.01"),
        Multiplier = Quantity.Parse("1"),
    });

    [Theory]
    [InlineData(OrderSide.Buy, "100.00", "-0.01")]
    [InlineData(OrderSide.Sell, "100.00", "0.01")]
    public void Two_partial_closes_settle_the_full_cent_between_entry_prices(OrderSide entry, string exit, string net)
    {
        Position position = new(_stock, Fill(_stock, entry, "1", "100.00", "T-1"));
        position.Apply(Fill(_stock, entry, "1", "100.01", "T-2"));

        // The two shares cost 200.01 and close for 200.00. Each close accounts for half a cent.
        position.Apply(Fill(_stock, entry.Opposite(), "1", exit, "T-3"));
        Assert.Equal(Money.Zero(Currencies.USD), position.RealizedPnl);
        position.Apply(Fill(_stock, entry.Opposite(), "1", exit, "T-4"));

        Assert.True(position.IsClosed);
        Assert.Equal(new Money(D(net), Currencies.USD), position.RealizedPnl);
    }

    [Fact]
    public void A_reversal_settles_the_remaining_fraction_without_counting_fees_twice()
    {
        Money fee = new(0.01m, Currencies.USD);
        Position position = new(_stock, Fill(_stock, OrderSide.Buy, "1", "100.00", "T-1", fee));
        position.Apply(Fill(_stock, OrderSide.Buy, "1", "100.01", "T-2"));
        position.Apply(Fill(_stock, OrderSide.Sell, "1", "100.01", "T-3"));
        position.Apply(Fill(_stock, OrderSide.Sell, "2", "100.01", "T-4", fee));

        // The two closed shares earned 200.02 - 200.01 = 0.01 gross, less 0.02 in fees.
        Assert.Equal(-1m, position.SignedQuantity);
        Assert.Equal(new Money(-0.01m, Currencies.USD), position.RealizedPnl);

        position.Apply(Fill(_stock, OrderSide.Buy, "1", "100.00", "T-5"));
        Assert.Equal(Money.Zero(Currencies.USD), position.RealizedPnl);
    }
}
