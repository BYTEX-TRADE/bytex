using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;

namespace Bytex.Documents.Tests;

// Why: a document may declare several instruments, and a node trades the one whose bars reach it. The frame is started
// by the primary instrument's bar, so a node trading another one has to size, price and trail at that one's price: at
// the primary's, an order for ether is sized as if ether cost what bitcoin does.
public sealed class SecondInstrumentTests
{
    private static readonly CurrencyPair Btc = Pair("BTCUSDT", Currencies.BTC);
    private static readonly CurrencyPair Eth = Pair("ETHUSDT", Currencies.ETH);

    private static CurrencyPair Pair(string symbol, Currency currency) => new(new InstrumentSpec
    {
        Id = new MarketKey(new Symbol(symbol), Fixtures.Sim),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Spot,
        QuoteCurrency = Currencies.USDT,
        BaseCurrency = currency,
        PricePrecision = 2,
        SizePrecision = 3,
        PriceIncrement = new Price(0.01m, 2),
        SizeIncrement = new Quantity(0.001m, 3),
    });

    /// <summary>Bitcoin is the primary instrument and does nothing but start the frames; everything else reads ether.</summary>
    private static string Document(string sizing, string exitNode = "", string exitEdge = "") => $$"""
        {
          "schemaVersion": "2.0", "id": "two", "name": "Two instruments",
          "instruments": [ { "ref": "btc", "marketKey": "{{Btc.Id}}" }, { "ref": "eth", "marketKey": "{{Eth.Id}}" } ],
          "candleSeriesDefinitions": [
            { "ref": "btc1m", "instrument": "btc", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" },
            { "ref": "eth1m", "instrument": "eth", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" }
          ],
          "nodes": [
            { "id": "eth", "type": "data.bars", "params": { "candleSeries": "eth1m" } },
            { "id": "up", "type": "cond.compare", "params": { "op": "gt", "value": "1000" } },
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": {{sizing}} } }{{exitNode}}
          ],
          "edges": [ { "from": "eth:close", "to": "up:a" }, { "from": "up:out", "to": "buy:trigger" }{{exitEdge}} ]
        }
        """;

    /// <summary>One minute bar of each instrument per ether close, ether first, with bitcoin standing at 50,000.</summary>
    private static IReadOnlyList<Order> Run(string document, params decimal[] etherCloses)
    {
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "two-instruments" });
        engine.AddInstrument(Btc);
        engine.AddInstrument(Eth);
        engine.AddVenue(new SimulatedVenueConfig { Venue = Fixtures.Sim, AccountType = AccountType.Cash, StartingBalances = [new Money(1_000_000m, Currencies.USDT)] });

        UnixNanos ts = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));
        foreach (decimal close in etherCloses)
        {
            ts = ts.Add(TimeSpan.FromMinutes(1));
            engine.AddData([Flat(Eth, close, ts), Flat(Btc, 50_000m, ts)]);
        }

        engine.AddStrategy(new DocumentStrategy(new DocumentStrategyConfig { Document = DocumentJson.Deserialize(document), StrategyId = new StrategyId("Doc-001") }));
        engine.Run();
        return engine.Cache.Orders();
    }

    private static Bar Flat(Instrument instrument, decimal price, UnixNanos ts) =>
        new(Fixtures.MinuteBars(instrument), instrument.MakePrice(price), instrument.MakePrice(price), instrument.MakePrice(price), instrument.MakePrice(price), instrument.MakeQuantity(1_000m), ts, ts);

    [Fact]
    public void An_amount_to_spend_is_spent_at_the_price_of_the_instrument_it_buys()
    {
        IReadOnlyList<Order> orders = Run(Document("""{ "mode": "notional", "value": "1000" }"""), 2_000m, 2_000m);

        Order buy = Assert.Single(orders);
        Assert.Equal(Eth.Id, buy.MarketKey);
        Assert.Equal(0.5m, buy.FilledQuantity.Value); // 1,000 USDT at 2,000, not at bitcoin's 50,000
    }

    [Fact]
    public void A_stop_is_trailed_on_the_price_of_the_instrument_it_protects()
    {
        // In at 2,000 with the stop five percent under it at 1,900, so one R is 100. Ether at 2,010 is a tenth of an R,
        // and the stop moves to breakeven after one: it has to stay where it is, and the dip to 1,990 must not reach it.
        IReadOnlyList<Order> orders = Run(
            Document(
                """{ "mode": "fixed", "value": "1" }""",
                """, { "id": "exit", "type": "risk.exit", "params": { "stop": { "anchor": "percent", "offset": { "unit": "percent", "value": "5" } }, "target": { "unit": "none" }, "trail": { "enabled": true, "afterR": "1", "to": "breakeven" } } }""",
                """, { "from": "buy:position", "to": "exit:position" }"""),
            2_000m, 2_010m, 2_010m, 1_990m);

        Order stop = Assert.Single(orders, o => o.IsSell);
        Assert.Equal(1_900m, stop.TriggerPrice!.Value.Value);
        Assert.True(stop.IsOpen, $"the stop is {stop.Status}");
    }
}
