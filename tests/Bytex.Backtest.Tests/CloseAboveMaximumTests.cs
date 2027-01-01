using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Xunit;

namespace Bytex.Backtest.Tests;

/// <summary>Stop and close on a position larger than the venue takes in one order.</summary>
public class CloseAboveMaximumTests
{
    [Fact]
    public void Stop_and_close_sends_a_position_above_the_maximum_order_quantity_in_parts()
    {
        CurrencyPair instrument = new(new InstrumentSpec
        {
            Id = new MarketKey(new Symbol("BTCUSDT"), TestInstruments.Sim),
            AssetClass = AssetClass.Crypto,
            InstrumentClass = InstrumentClass.Spot,
            QuoteCurrency = Currencies.USDT,
            BaseCurrency = Currencies.BTC,
            PricePrecision = 2,
            SizePrecision = 3,
            PriceIncrement = new Price(0.01m, 2),
            SizeIncrement = new Quantity(0.001m, 3),
            MaxQuantity = new Quantity(1m, 3),
            MakerFee = 0m,
            TakerFee = 0m,
        });
        using SimHarness h = SimHarness.For(instrument, new SimOptions());
        h.Quote(1_000, 49_999m, 50_000m, 100m).Quote(2_000, 49_999m, 50_000m, 100m).Quote(3_000, 49_999m, 50_000m, 100m);
        for (int i = 0; i < 3; i++)
        {
            h.At(1_500 + i, s => s.Submit(s.Orders.Market(instrument.Id, OrderSide.Buy, new Quantity(1m, 3))));
        }

        h.Engine.Run(streaming: true);
        Assert.Equal(new Quantity(3m, 3), Assert.Single(h.Engine.Cache.PositionsOpen()).Quantity);

        h.Engine.EndWithPaperClose();

        Assert.Empty(h.Engine.Cache.PositionsOpen());
    }
}
