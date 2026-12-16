using Bytex.Core.Model;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using static Bytex.Core.Tests.Model.ModelFixtures;

namespace Bytex.Core.Tests.Model;

public class PositionSizePrecisionTests
{
    [Fact]
    public void A_partial_close_keeps_the_remaining_exposure_at_execution_precision()
    {
        CryptoPerpetual perp = EthPerp();
        Position position = new(perp, Fill(perp, OrderSide.Buy, "1.000", "2000.00", "T-1"));

        position.Apply(Fill(perp, OrderSide.Sell, "0.9996", "2100.00", "T-2"));

        // Of the original ETH, 0.9996 earned 100 each and 0.0004 is still at risk.
        Assert.Equal(Usdt("99.96"), position.RealizedPnl);
        Assert.Equal(0.0004m, position.SignedQuantity);
        Assert.Equal(Usdt("0.04"), position.UnrealizedPnl(Price.Parse("2100.00")));
        Assert.Equal(Usdt("0.84"), position.NotionalValue(Price.Parse("2100.00")));
        Assert.Equal(Quantity.Parse("0.0004"), position.Quantity);
        Assert.Equal(Quantity.Parse("0.9996"), position.SellQuantity);
    }

    [Fact]
    public void A_reversal_keeps_the_new_long_and_the_original_short_peak()
    {
        CryptoPerpetual perp = EthPerp();
        Position position = new(perp, Fill(perp, OrderSide.Sell, "0.2504", "2100.00", "T-1"));

        position.Apply(Fill(perp, OrderSide.Buy, "0.300", "2000.00", "T-2"));

        // The first 0.2504 closes the short for 25.04. The other 0.0496 gains 50 each.
        Assert.Equal(Usdt("25.04"), position.RealizedPnl);
        Assert.Equal(Usdt("2.48"), position.UnrealizedPnl(Price.Parse("2050.00")));
        Assert.Equal(Quantity.Parse("0.0496"), position.Quantity);
        Assert.Equal(Quantity.Parse("0.2504"), position.PeakQuantity);
    }

    [Fact]
    public void A_size_back_on_the_instrument_grid_can_be_used_for_a_close_order()
    {
        CryptoPerpetual perp = EthPerp();
        Position position = new(perp, Fill(perp, OrderSide.Buy, "0.1005", "2000.00", "T-1"));
        position.Apply(Fill(perp, OrderSide.Buy, "0.1005", "2000.00", "T-2"));

        Assert.Equal(Quantity.Parse("0.201"), position.Quantity);
        Assert.Equal(Quantity.Parse("0.201"), position.PeakQuantity);
        Assert.Equal(Quantity.Parse("0.201"), position.BuyQuantity);
    }

    [Fact]
    public void Small_executions_accumulate_on_both_sides_without_rounding_each_fill()
    {
        CryptoPerpetual perp = EthPerp();
        Position position = new(perp, Fill(perp, OrderSide.Buy, "0.1005", "2000.00", "T-1"));
        position.Apply(Fill(perp, OrderSide.Buy, "0.1005", "2000.00", "T-2"));
        position.Apply(Fill(perp, OrderSide.Sell, "0.201", "2010.00", "T-3"));

        Assert.True(position.IsClosed);
        Assert.Equal(0.201m, position.BuyQuantity.Value);
        Assert.Equal(0.201m, position.SellQuantity.Value);
        Assert.Equal(Usdt("2.01"), position.RealizedPnl);
    }
}
