using Bytex.Backtest;
using Bytex.Core.Caching;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;
using Xunit;

namespace Bytex.Documents.Tests;

public sealed class ExplicitPositionRoutingTests
{
    private static CurrencyPair EthUsdt() => new(new InstrumentSpec
    {
        Id = new MarketKey(new Symbol("ETHUSDT"), Fixtures.Sim),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Spot,
        QuoteCurrency = Currencies.USDT,
        BaseCurrency = Currencies.ETH,
        PricePrecision = 2,
        SizePrecision = 6,
        PriceIncrement = new Price(0.01m, 2),
        SizeIncrement = new Quantity(0.000001m, 6),
        MinQuantity = new Quantity(0.00001m, 6),
        MakerFee = 0.001m,
        TakerFee = 0.001m,
    });

    [Fact]
    public void Required_position_input_anchors_protective_and_safety_orders()
    {
        const string json = """
        {
          "schemaVersion": "2.0",
          "id": "explicit-position-routing",
          "name": "Explicit position routing",
          "instruments": [
            { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" },
            { "ref": "secondary", "marketKey": "bx-market:v2/SIM/ETHUSDT" }
          ],
          "candleSeriesDefinitions": [
            { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" },
            { "ref": "eth", "instrument": "secondary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" }
          ],
          "nodes": [
            { "id": "btcBars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "ethBars", "type": "data.bars", "params": { "candleSeries": "eth" } },
            { "id": "btcSignal", "type": "cond.compare", "params": { "op": "gt", "value": "49999" } },
            { "id": "ethSignal", "type": "cond.compare", "params": { "op": "gt", "value": "2999" } },
            { "id": "buyBtc", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.01" }, "onlyWhenFlat": true } },
            { "id": "buyEth", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "1" }, "onlyWhenFlat": true } },
            { "id": "btcAtr", "type": "ind.atr", "params": { "period": 2 } },
            { "id": "guard", "type": "risk.exit", "params": {
                "stop": { "anchor": "percent", "offset": { "unit": "percent", "value": "4" } },
                "target": { "unit": "percent", "value": "10" },
                "trail": { "enabled": false }
              } },
            { "id": "safety", "type": "act.dca", "params": {
                "count": 2,
                "firstStep": { "unit": "percent", "value": "1" },
                "stepScale": "1.5",
                "volumeScale": "1.5",
                "firstSize": "1",
                "postOnly": false
              } }
          ],
          "edges": [
            { "from": "btcBars:close", "to": "btcSignal:a" },
            { "from": "ethBars:close", "to": "ethSignal:a" },
            { "from": "btcSignal:out", "to": "buyBtc:trigger" },
            { "from": "ethSignal:out", "to": "buyEth:trigger" },
            { "from": "btcBars:bars", "to": "btcAtr:bars" },
            { "from": "btcBars:close", "to": "guard:stopLevel" },
            { "from": "buyEth:position", "to": "guard:position" },
            { "from": "btcAtr:value", "to": "safety:atr" },
            { "from": "buyEth:filled", "to": "safety:trigger" },
            { "from": "buyEth:position", "to": "safety:position" }
          ],
          "repeat": { "enabled": true }
        }
        """;

        StrategyDocument document = DocumentJson.Deserialize(json);
        ValidationReport report = new DocumentValidator().Validate(document);
        Assert.True(report.IsValid, string.Join("; ", report.Findings.Select(f => f.Code + " " + f.Message)));

        Instrument btc = Fixtures.BtcUsdt();
        Instrument eth = EthUsdt();
        CandleSeries btcSeries = Fixtures.MinuteBars(btc);
        CandleSeries ethSeries = Fixtures.MinuteBars(eth);
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "explicit-position-routing" });
        engine.AddInstrument(btc);
        engine.AddInstrument(eth);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances =
            [
                new Money(1_000_000m, Currencies.USDT),
                new Money(10m, Currencies.BTC),
                new Money(100m, Currencies.ETH),
            ],
        });

        List<IData> data = [];
        for (int minute = 1; minute <= 3; minute++)
        {
            UnixNanos timestamp = UnixNanos.FromSeconds(1_735_689_600 + 60 * minute);
            data.Add(new Bar(ethSeries, eth.MakePrice(3000m), eth.MakePrice(3000m), eth.MakePrice(3000m),
                eth.MakePrice(3000m), eth.MakeQuantity(100m), timestamp, timestamp));
            data.Add(new Bar(btcSeries, btc.MakePrice(50000m), btc.MakePrice(50000m), btc.MakePrice(50000m),
                btc.MakePrice(50000m), btc.MakeQuantity(100m), timestamp, timestamp));
        }

        engine.AddData(data);
        DocumentStrategy strategy = new(new DocumentStrategyConfig
        {
            Document = document,
            StrategyId = new StrategyId("Routing-001"),
        });
        engine.AddStrategy(strategy);
        engine.Run();

        ICache cache = engine.TradingRuntime.Cache;
        Assert.Single(cache.PositionsOpen(marketKey: eth.Id, strategyId: strategy.StrategyId));

        List<Order> guardOrders = cache.Orders(strategyId: strategy.StrategyId)
            .Where(o => o.Tags.Contains("node:guard", StringComparer.Ordinal))
            .ToList();
        Assert.Equal(2, guardOrders.Count);
        Assert.All(guardOrders, o => Assert.Equal(eth.Id, o.MarketKey));

        List<Order> safetyOrders = cache.Orders(strategyId: strategy.StrategyId)
            .Where(o => o.Tags.Contains("node:safety", StringComparer.Ordinal))
            .OrderBy(o => o.Tags.First(t => t.StartsWith("dca:", StringComparison.Ordinal)), StringComparer.Ordinal)
            .ToList();
        Assert.Equal(2, safetyOrders.Count);
        Assert.All(safetyOrders, o => Assert.Equal(eth.Id, o.MarketKey));
        Assert.Equal([1m, 1.5m], safetyOrders.Select(o => o.Quantity.Value));
    }
}
