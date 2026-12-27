using Bytex.Core.Model;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

namespace Bytex.Documents.Tests;

public class InstrumentUpdateTests
{
    // BTCUSDT as Fixtures.BtcUsdt, after the venue moves its tick from 0.01 to 0.1 during the session.
    private static CurrencyPair Reticked() => new(new InstrumentSpec
    {
        Id = new MarketKey(new Symbol("BTCUSDT"), Fixtures.Sim),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Spot,
        QuoteCurrency = Currencies.USDT,
        BaseCurrency = Currencies.BTC,
        PricePrecision = 1,
        SizePrecision = 6,
        PriceIncrement = new Price(0.1m, 1),
        SizeIncrement = new Quantity(0.000001m, 6),
        MinQuantity = new Quantity(0.00001m, 6),
        MakerFee = 0.001m,
        TakerFee = 0.001m,
    });

    [Fact]
    public void Order_node_prices_on_the_tick_of_an_instrument_updated_after_start()
    {
        using NodeHarness h = new();
        var node = h.Create("act.order", new { orderType = "limit" }, ["trigger", "price", "quantity"]);

        // The venue republishes the instrument with a coarser tick; the cache now holds the new definition.
        h.Store.AddInstrument(Reticked());

        h.Eval(node, 1, new() { ["trigger"] = true, ["price"] = 100.07m, ["quantity"] = 0.5m });

        // 100.07 to the nearest 0.1 tick is 100.1, at the instrument's price precision of 1.
        Price price = Assert.Single(h.Orders).Price!.Value;
        Assert.Equal(new Price(100.1m, 1), price);
        Assert.Equal(1, price.Precision);
    }

    [Fact]
    public void Order_node_tick_offset_uses_the_tick_of_an_instrument_updated_after_start()
    {
        using NodeHarness h = new();
        var node = h.Create("act.order", new { orderType = "limit", offset = new { unit = "ticks", value = 5m } }, ["trigger", "price", "quantity"]);

        h.Store.AddInstrument(Reticked());

        h.Eval(node, 1, new() { ["trigger"] = true, ["price"] = 100m, ["quantity"] = 0.5m });

        // A buy limit 5 ticks below 100 on a 0.1 tick: 100 - 5 x 0.1 = 99.5.
        Assert.Equal(99.5m, Assert.Single(h.Orders).Price!.Value.Value);
    }
}
