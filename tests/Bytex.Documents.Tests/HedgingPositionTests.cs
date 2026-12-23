using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;
using Xunit;

namespace Bytex.Documents.Tests;

// Why: on a hedging venue a fill belongs to the position its order names, and an order that names none opens one of
// its own (docs/concepts/backtesting.md). A document node that closes, reduces, protects or adds to a position used to
// name nothing, so its "exit" left the position open and opened an opposite one beside it. The same documents run on a
// netting venue here as well: how the venue keeps its book must not decide whether a strategy gets out.
public sealed class HedgingPositionTests
{
    private const decimal Size = 0.1m;

    private static readonly CryptoPerpetual Perp = new(new InstrumentSpec
    {
        Id = Fixtures.BtcUsdt().Id,
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Swap,
        QuoteCurrency = Currencies.USDT,
        BaseCurrency = Currencies.BTC,
        SettlementCurrency = Currencies.USDT,
        PricePrecision = 2,
        SizePrecision = 6,
        PriceIncrement = new Price(0.01m, 2),
        SizeIncrement = new Quantity(0.000001m, 6),
        MarginInit = 0.1m,
        MarginMaint = 0.05m,
    });

    /// <summary>
    /// Buys 0.1 when the close passes 50,050, and gives the nodes under test two later moments to act on:
    /// "high" once the close passes 50,300 and "low" once it is under 49,700.
    /// </summary>
    private static string Document(string nodes, string edges, string? entry = null) => $$"""
        {
          "schemaVersion": "2.0",
          "id": "hedging",
          "name": "Act on the position that is open",
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "start", "type": "cond.compare", "params": { "op": "gt", "value": "50050" } },
            { "id": "high", "type": "cond.compare", "params": { "op": "gt", "value": "50300" } },
            { "id": "low", "type": "cond.compare", "params": { "op": "lt", "value": "49700" } },
            { "id": "once", "type": "cond.once" },
            {{entry ?? """{ "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.1" } } }"""}},
            {{nodes}}
          ],
          "edges": [
            { "from": "bars:close", "to": "start:a" },
            { "from": "bars:close", "to": "high:a" },
            { "from": "bars:close", "to": "low:a" },
            { "from": "start:out", "to": "once:in" },
            {{edges}}
          ]
        }
        """;

    private const string Enter = """{ "from": "once:out", "to": "buy:trigger" }""";

    private static IReadOnlyList<Position> Run(OmsType oms, string json, params decimal[] closes)
    {
        StrategyDocument document = DocumentJson.Deserialize(json);
        ValidationReport report = new DocumentValidator().Validate(document);
        Assert.True(report.IsValid, string.Join("; ", report.Findings.Select(f => f.Code + " " + f.Message)));

        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "hedging" });
        engine.AddInstrument(Perp);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            OmsType = oms,
            AccountType = AccountType.Margin,
            StartingBalances = [new Money(100_000m, Currencies.USDT)],
        });

        CandleSeries series = Fixtures.MinuteBars(Perp);
        List<IData> bars = [];
        decimal open = closes[0];
        for (int i = 0; i < closes.Length; i++)
        {
            UnixNanos time = UnixNanos.FromSeconds(60L * (i + 1));
            decimal close = closes[i];
            bars.Add(new Bar(series, Perp.MakePrice(open), Perp.MakePrice(Math.Max(open, close)), Perp.MakePrice(Math.Min(open, close)),
                Perp.MakePrice(close), Perp.MakeQuantity(100m), time, time));
            open = close;
        }

        engine.AddData(bars);
        engine.AddStrategy(new DocumentStrategy(new DocumentStrategyConfig { Document = document, StrategyId = new StrategyId("Doc-001") }));
        engine.Run();
        return engine.TradingRuntime.Cache.Positions().ToList();
    }

    [Theory]
    [InlineData(OmsType.Netting)]
    [InlineData(OmsType.Hedging)]
    public void Closing_the_position_leaves_nothing_open(OmsType oms)
    {
        string document = Document("""{ "id": "exit", "type": "act.close" }""", Enter + """, { "from": "high:out", "to": "exit:trigger" }""");

        Position position = Assert.Single(Run(oms, document, 50_000m, 50_100m, 50_200m, 50_400m, 50_400m, 50_400m));

        Assert.True(position.IsClosed, $"the position is still open for {position.SignedQuantity}");
    }

    [Fact]
    public void Closing_the_instrument_closes_a_long_and_a_short_held_side_by_side()
    {
        // They net to nothing, which is not the same as holding nothing.
        string document = Document(
            """{ "id": "short", "type": "act.order", "params": { "side": "sell", "orderType": "market", "onlyWhenFlat": false, "sizing": { "mode": "fixed", "value": "0.1" } } }, { "id": "exit", "type": "act.close" }""",
            Enter + """, { "from": "buy:filled", "to": "short:trigger" }, { "from": "high:out", "to": "exit:trigger" }""");

        IReadOnlyList<Position> positions = Run(OmsType.Hedging, document, 50_000m, 50_100m, 50_200m, 50_400m, 50_400m, 50_400m);

        Assert.Equal(2, positions.Count);
        Assert.All(positions, p => Assert.True(p.IsClosed, $"{p.Id} is still open for {p.SignedQuantity}"));
    }

    [Theory]
    [InlineData(OmsType.Netting)]
    [InlineData(OmsType.Hedging)]
    public void Scaling_out_reduces_the_open_position(OmsType oms)
    {
        string document = Document("""{ "id": "part", "type": "act.scaleOut", "params": { "fraction": "50" } }""",
            Enter + """, { "from": "high:out", "to": "part:trigger" }""");

        Position position = Assert.Single(Run(oms, document, 50_000m, 50_100m, 50_200m, 50_400m, 50_400m, 50_400m));

        Assert.Equal(Size / 2m, position.SignedQuantity);
    }

    [Theory]
    [InlineData(OmsType.Netting)]
    [InlineData(OmsType.Hedging)]
    public void A_reduce_only_order_takes_from_the_open_position(OmsType oms)
    {
        string document = Document(
            """{ "id": "sell", "type": "act.order", "params": { "side": "sell", "orderType": "market", "reduceOnly": true, "onlyWhenFlat": false, "sizing": { "mode": "fixed", "value": "0.04" } } }""",
            Enter + """, { "from": "high:out", "to": "sell:trigger" }""");

        Position position = Assert.Single(Run(oms, document, 50_000m, 50_100m, 50_200m, 50_400m, 50_400m, 50_400m));

        Assert.Equal(0.06m, position.SignedQuantity);
    }

    [Theory]
    [InlineData(OmsType.Netting, true)]
    [InlineData(OmsType.Netting, false)]
    [InlineData(OmsType.Hedging, true)]
    [InlineData(OmsType.Hedging, false)]
    public void The_stop_and_the_target_close_the_position_they_protect(OmsType oms, bool target)
    {
        string document = Document(
            """{ "id": "guard", "type": "risk.exit", "params": { "stop": { "anchor": "percent", "offset": { "value": "1" } }, "target": { "unit": "percent", "value": "1" }, "trail": { "enabled": false } } }""",
            Enter + """, { "from": "buy:position", "to": "guard:position" }""");
        decimal last = target ? 51_000m : 49_000m;

        Position position = Assert.Single(Run(oms, document, 50_000m, 50_100m, 50_100m, last, last, last));

        Assert.True(position.IsClosed, $"the position is still open for {position.SignedQuantity}");
        Assert.Equal(target ? 1 : -1, Math.Sign(position.RealizedPnl.Amount));
    }

    [Theory]
    [InlineData(OmsType.Netting)]
    [InlineData(OmsType.Hedging)]
    public void A_safety_order_averages_into_the_position_it_was_placed_for(OmsType oms)
    {
        string document = Document(
            """{ "id": "safety", "type": "act.dca", "params": { "count": 1, "firstStep": { "unit": "percent", "value": "1" }, "firstSize": "1", "postOnly": false } }""",
            Enter + """, { "from": "buy:filled", "to": "safety:trigger" }, { "from": "buy:position", "to": "safety:position" }""");

        Position position = Assert.Single(Run(oms, document, 50_000m, 50_100m, 50_100m, 49_000m, 49_000m));

        Assert.Equal(2m * Size, position.SignedQuantity);
    }

    [Theory]
    [InlineData(OmsType.Netting)]
    [InlineData(OmsType.Hedging)]
    public void A_grid_level_that_turns_over_is_flat_again(OmsType oms)
    {
        // Levels at 49,000 and 49,500, one percent of profit each: the fall enters both and the rise takes both out.
        string document = Document(
            """{ "id": "floor", "type": "cond.compare", "params": { "op": "gt", "value": "0" } }, { "id": "from", "type": "level.pinned", "params": { "price": "49000" } }, { "id": "to", "type": "level.pinned", "params": { "price": "49500" } }""",
            """{ "from": "bars:close", "to": "floor:a" }, { "from": "floor:out", "to": "grid:enable" }, { "from": "from:price", "to": "grid:from" }, { "from": "to:price", "to": "grid:to" }""",
            """{ "id": "grid", "type": "act.grid", "params": { "levels": 2, "profitPerGrid": "1", "sizePerLevel": "0.1" } }""");

        IReadOnlyList<Position> positions = Run(oms, document, 50_000m, 50_000m, 48_900m, 48_900m, 50_040m, 50_040m);

        Assert.NotEmpty(positions);
        Assert.All(positions, p => Assert.True(p.IsClosed, $"{p.Id} is still open for {p.SignedQuantity}"));
    }
}
