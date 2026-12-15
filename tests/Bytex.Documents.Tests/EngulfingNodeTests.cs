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

// Why: an engulfing bar is a reversal - the bar before it went one way and this one swallows it going the other. A
// bar that went nowhere, a doji, has no direction to reverse, so it cannot be the first half of either pattern; and
// whatever the answer is, it has to be the same answer for the bullish case as for its mirror image.
public sealed class EngulfingNodeTests
{
    private const string Nodes = """
        { "id": "bearish", "type": "cond.pattern.engulfing", "params": { "direction": "bearish" } },
        { "id": "bullish", "type": "cond.pattern.engulfing", "params": { "direction": "bullish" } },
        { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.01" } } }
        """;

    private const string Edges = """
        { "from": "bars:bars", "to": "bearish:bars" }, { "from": "bars:bars", "to": "bullish:bars" },
        { "from": "bullish:out", "to": "buy:trigger" }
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
              "id": "engulfing",
              "name": "engulfing",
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
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "engulfing" });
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
    public void A_doji_is_neither_an_up_bar_nor_a_down_bar_to_engulf()
    {
        // The same doji (open = close = 100), then a bar whose body covers it: down in one run, up in the mirror run.
        Bar doji = Bar(0, 100m, 101m, 99m, 100m);
        (_, DocumentStrategy down) = Run(Nodes, Edges, [doji, Bar(1, 101m, 101.5m, 98.5m, 99m)]);
        (_, DocumentStrategy up) = Run(Nodes, Edges, [doji, Bar(1, 99m, 101.5m, 98.5m, 101m)]);

        // "A down bar whose body covers the previous up bar's body": the previous bar was not an up bar.
        Assert.False((bool)down.LastValues["bearish:out"]!);

        // And the mirror image answers the same way.
        Assert.False((bool)up.LastValues["bullish:out"]!);
    }

    [Fact]
    public void A_real_reversal_is_still_an_engulfing_bar_both_ways()
    {
        (_, DocumentStrategy bearish) = Run(Nodes, Edges, [Bar(0, 99.5m, 101m, 99m, 100.5m), Bar(1, 101m, 101.5m, 98.5m, 99m)]);
        (_, DocumentStrategy bullish) = Run(Nodes, Edges, [Bar(0, 100.5m, 101m, 99m, 99.5m), Bar(1, 99m, 101.5m, 98.5m, 101m)]);

        Assert.True((bool)bearish.LastValues["bearish:out"]!);
        Assert.True((bool)bullish.LastValues["bullish:out"]!);
    }
}
