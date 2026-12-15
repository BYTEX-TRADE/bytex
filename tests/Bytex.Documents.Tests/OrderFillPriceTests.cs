using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;

namespace Bytex.Documents.Tests;

// Why: an order the venue fills in pieces is still one order, and the price a document reads back from it - to
// measure a stop from, to report what a trade made - is what the whole order paid. The simulated venue fills a bar
// at most a tenth of its volume by default, so any order larger than that fills in pieces across bars.
public sealed class OrderFillPriceTests
{
    private const string Nodes = """
        { "id": "go", "type": "cond.compare", "params": { "op": "gt", "value": "0" } },
        { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "2" } } }
        """;

    private const string Edges = """
        { "from": "bars:close", "to": "go:a" }, { "from": "go:out", "to": "buy:trigger" }
        """;

    private static readonly UnixNanos _start = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));

    private const long Minute = 60_000_000_000L;

    private static Bar Bar(int minute, decimal open, decimal high, decimal low, decimal close, decimal volume = 10m)
    {
        Instrument instrument = Fixtures.BtcUsdt();
        UnixNanos ts = _start.AddNanos((minute + 1) * Minute);
        return new Bar(Fixtures.MinuteBars(instrument), instrument.MakePrice(open), instrument.MakePrice(high), instrument.MakePrice(low), instrument.MakePrice(close),
            instrument.MakeQuantity(volume), ts, ts);
    }

    private static Bar Flat(int minute, decimal price, decimal volume = 10m) => Bar(minute, price, price, price, price, volume);

    /// <summary>The document runs over exactly the bars given, so every number a test expects can be worked out by hand.</summary>
    private static (BacktestResult Result, DocumentStrategy Strategy) Run(string nodes, string edges, IEnumerable<Bar> bars)
    {
        StrategyDocument document = DocumentJson.Deserialize("""
            {
              "schemaVersion": "2.0",
              "id": "fill-price",
              "name": "fill-price",
              "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
              "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
              "nodes": [ { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } }, NODES ],
              "edges": [ EDGES ],
              "repeat": { "enabled": true }
            }
            """.Replace("NODES", nodes, StringComparison.Ordinal).Replace("EDGES", edges, StringComparison.Ordinal));
        ValidationReport report = new DocumentValidator().Validate(document);
        Assert.True(report.IsValid, string.Join("; ", report.Blocks.Select(b => b.ToString())));

        Instrument instrument = Fixtures.BtcUsdt();
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "fill-price" });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(1_000_000m, Currencies.USDT), new Money(10m, Currencies.BTC)],
        });
        engine.AddData(bars.Cast<IData>());
        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = document, StrategyId = new StrategyId("Doc-001") });
        engine.AddStrategy(strategy);
        engine.Run();
        return (engine.GetResult(), strategy);
    }

    [Fact]
    public void The_fill_price_of_an_order_filled_in_pieces_is_what_the_pieces_averaged()
    {
        // Bars of volume 10 let the venue fill 1 a bar, so the order of 2 fills 1 at 100 and 1 at 110.
        (BacktestResult result, DocumentStrategy strategy) = Run(Nodes, Edges, [Flat(0, 100m), Flat(1, 110m), Flat(2, 120m), Flat(3, 130m)]);

        Assert.Equal(new[] { (1m, 100m), (1m, 110m) }, result.Fills.Select(f => (f.LastQty.Value, f.LastPx.Value)));

        // (1 x 100 + 1 x 110) / 2.
        Assert.Equal(105m, (decimal)strategy.LastValues["buy:fillPrice"]!);
    }
}
