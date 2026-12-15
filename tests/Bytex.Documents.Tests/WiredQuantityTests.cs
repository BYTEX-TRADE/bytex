using System.Text.Json;
using Bytex.Backtest;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;

namespace Bytex.Documents.Tests;

// Why: an entry node's quantity input "overrides sizing when connected". A document wires it to say that the size is
// worked out elsewhere - by risk.sizing, which publishes nothing on a bar it cannot size (no stop yet, a size below
// the instrument's minimum). On such a bar the order has no size and must not go out: falling back to the node's own
// sizing parameter, which the document never set and which defaults to one whole unit, sends an order nobody sized.
public sealed class WiredQuantityTests
{
    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    /// <summary>
    /// Bars, a condition that holds from the fifth bar, and a risk-percent sizing whose stop is an average over more bars
    /// than the run has - so the sizing node never has a quantity to give. The entry under test reads its size from it.
    /// </summary>
    private static StrategyDocument Document(NodeDef entry, params EdgeDef[] extra)
    {
        List<NodeDef> nodes =
        [
            new NodeDef { Id = "bars", Type = "data.bars", Params = Json("""{ "candleSeries": "main" }""") },
            new NodeDef { Id = "fast", Type = "ind.ema", Params = Json("""{ "period": 5 }""") },
            new NodeDef { Id = "slow", Type = "ind.ema", Params = Json("""{ "period": 500 }""") },
            new NodeDef { Id = "gate", Type = "cond.compare", Params = Json("""{ "op": "gt", "value": "0" }""") },
            new NodeDef { Id = "size", Type = "risk.sizing", Params = Json("""{ "sizing": { "mode": "riskPercent", "value": "1" } }""") },
            new NodeDef { Id = "low", Type = "level.pinned", Params = Json("""{ "price": "40000" }""") },
            new NodeDef { Id = "high", Type = "level.pinned", Params = Json("""{ "price": "45000" }""") },
            new NodeDef { Id = "far", Type = "level.pinned", Params = Json("""{ "price": "90000" }""") },
            entry,
        ];

        return new StrategyDocument
        {
            Id = "wired-quantity",
            Name = "Wired quantity",
            Instruments = [new InstrumentRef { Ref = "primary", MarketKey = Fixtures.BtcUsdt().Id.Value }],
            CandleSeriesDefinitions = [new CandleSeriesRef { Ref = "main", Instrument = "primary", Step = 1, Aggregation = "minute" }],
            Nodes = nodes,
            Edges =
            [
                new EdgeDef { From = "bars:bars", To = "fast:bars" },
                new EdgeDef { From = "bars:bars", To = "slow:bars" },
                new EdgeDef { From = "fast:value", To = "gate:a" },
                new EdgeDef { From = "slow:value", To = "size:stop" },
                new EdgeDef { From = "gate:out", To = entry.Id + ":trigger" },
                new EdgeDef { From = "size:quantity", To = entry.Id + ":quantity" },
                .. extra,
            ],
        };
    }

    public static TheoryData<string> Entries() => new("act.order", "act.bracket", "act.ladder");

    [Theory]
    [MemberData(nameof(Entries))]
    public void An_entry_whose_wired_quantity_has_no_value_places_nothing(string type)
    {
        StrategyDocument document = type switch
        {
            "act.order" => Document(new NodeDef { Id = "entry", Type = type, Params = Json("""{ "side": "buy", "orderType": "market" }""") }),
            "act.bracket" => Document(
                new NodeDef { Id = "entry", Type = type, Params = Json("""{ "side": "buy" }""") },
                new EdgeDef { From = "low:price", To = "entry:stop" },
                new EdgeDef { From = "far:price", To = "entry:target" }),
            _ => Document(
                new NodeDef { Id = "entry", Type = type, Params = Json("""{ "side": "buy" }""") },
                new EdgeDef { From = "low:price", To = "entry:from" },
                new EdgeDef { From = "high:price", To = "entry:to" }),
        };
        ValidationReport report = new DocumentValidator().Validate(document);
        Assert.True(report.IsValid, string.Join("; ", report.Findings));

        (BacktestResult result, DocumentStrategy strategy) = Fixtures.RunBacktest(document, bars: 50);

        // The sizing node never had a quantity, so nothing was sized and nothing may be sent.
        Assert.DoesNotContain(strategy.LastValues.Keys, k => k == "size:quantity");
        Assert.True(
            result.Orders.Count == 0,
            $"{type} placed {result.Orders.Count} order(s) of {string.Join(", ", result.Orders.Select(o => o.Quantity))} although its wired quantity input never carried a value");
    }
}
