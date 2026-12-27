using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;

namespace Bytex.Backtest.Tests;

// Why: most spot venues take the fee out of the asset the trade delivers, so a buy pays its fee in the base currency
// and only the coins that arrive are held. A position booked at the gross fill size is larger than the wallet, and
// a close that sells the wallet leaves the fee behind as an open position that can never be sold.
public sealed class BaseCurrencyFeeTests
{
    [Fact]
    public void A_spot_close_after_a_buy_fee_in_the_base_currency_leaves_the_position_flat()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions
        {
            StartingBalances = [new Money(1000m, Currencies.USDT)],
            FeeModel = new ReceivedAssetFeeModel(0.001m),
        });
        sim.Quote(1000, 100.00m, 100.10m)
            .At(1500, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m))))
            .Quote(2000, 100.00m, 100.10m)
            .At(2500, s => s.CloseAll(sim.Id))
            .Quote(3000, 100.00m, 100.10m)
            .Run();

        // The buy delivers 1 BTC less the 0.001 BTC fee, so 0.999 BTC is held and the close sells exactly that.
        Position position = Assert.Single(sim.Positions);
        Assert.Equal(0m, sim.Balance(Currencies.BTC));
        Assert.Equal(0m, position.Quantity.Value);
        Assert.Equal(PositionSide.Flat, position.Side);
        Assert.False(position.IsOpen);
    }

    /// <summary>A rate charged in whatever the fill delivers: base currency on a buy, quote currency on a sell.</summary>
    private sealed class ReceivedAssetFeeModel(decimal rate) : FeeModel
    {
        public override Money Commission(Instrument instrument, Order order, Quantity lastQty, Price lastPx, LiquiditySide liquiditySide) =>
            order.IsBuy && instrument.BaseCurrency is { } baseCurrency
                ? new Money(lastQty.Value * instrument.Multiplier.Value * rate, baseCurrency)
                : new Money(Math.Abs(instrument.NotionalValue(lastQty, lastPx).Amount) * rate, instrument.QuoteCurrency);
    }
}
