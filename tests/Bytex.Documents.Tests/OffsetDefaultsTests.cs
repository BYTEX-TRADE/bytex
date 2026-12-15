using Bytex.Backtest;
using Bytex.Documents.Catalog;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;
using Xunit;

namespace Bytex.Documents.Tests;

// Why: an offset object is a unit and a number, and the catalog states what each of them is when a document leaves it
// out - act.trail and act.dca read percent and 1, risk.exit's stop reads ATR multiples and 1. The validator accepts a
// document that leaves them out on the strength of those defaults, so the run has to use them: a trail distance of
// "2" that the catalog calls two percent and the run reads as two ticks puts the stop on top of the price.
public sealed class OffsetDefaultsTests
{
    [Fact]
    public void The_catalog_states_the_defaults_these_tests_rely_on()
    {
        static ParamSpec Field(string type, string obj, string field) =>
            NodeCatalog.Default.Find(type)!.Param(obj)!.Fields!.Single(f => f.Name == field);

        Assert.Equal("percent", Field("act.trail", "distance", "unit").Default);
        Assert.Equal("1", Field("act.trail", "distance", "value").Default);
        Assert.Equal("percent", Field("act.dca", "firstStep", "unit").Default);
        Assert.Equal("1", Field("act.dca", "firstStep", "value").Default);

        ParamSpec offset = NodeCatalog.Default.Find("risk.exit")!.Param("stop")!.Fields!.Single(f => f.Name == "offset");
        Assert.Equal("atr", offset.Fields!.Single(f => f.Name == "unit").Default);
        Assert.Equal("1", offset.Fields!.Single(f => f.Name == "value").Default);
    }

    [Theory(Skip = "BUG: #848 - act.trail, act.dca and risk.exit read an omitted offset unit or value as ticks and 0, not the catalog default")]
    [InlineData("""{ "value": "0.3" }""", """{ "unit": "percent", "value": "0.3" }""")]
    [InlineData("""{ "unit": "percent" }""", """{ "unit": "percent", "value": "1" }""")]
    public void A_trail_distance_that_leaves_out_its_unit_or_value_trails_by_the_catalog_default(string omitted, string spelledOut)
    {
        (BacktestResult expected, DocumentStrategy explicitRun) = Run(TrailDocument(spelledOut));
        Assert.Contains(explicitRun.Decisions, d => d.Kind == "trail");

        (BacktestResult actual, _) = Run(TrailDocument(omitted));

        Assert.Equal(Fixtures.Fingerprint(expected), Fixtures.Fingerprint(actual));
    }

    [Theory(Skip = "BUG: #848 - act.trail, act.dca and risk.exit read an omitted offset unit or value as ticks and 0, not the catalog default")]
    [InlineData("""{ "value": "1" }""", """{ "unit": "percent", "value": "1" }""")]
    [InlineData("""{ "unit": "percent" }""", """{ "unit": "percent", "value": "1" }""")]
    public void A_first_safety_step_that_leaves_out_its_unit_or_value_is_placed_at_the_catalog_default(string omitted, string spelledOut)
    {
        (BacktestResult expected, DocumentStrategy explicitRun) = Run(DcaDocument(spelledOut));
        Assert.Contains(explicitRun.Decisions, d => d.Kind == "order" && d.Message.Contains("safety", StringComparison.Ordinal));

        (BacktestResult actual, DocumentStrategy omittedRun) = Run(DcaDocument(omitted));

        Assert.DoesNotContain(omittedRun.Decisions, d => d.Kind == "skip" && d.Message.Contains("first step is zero", StringComparison.Ordinal));
        Assert.Equal(Fixtures.Fingerprint(expected), Fixtures.Fingerprint(actual));
    }

    [Fact(Skip = "BUG: #848 - act.trail, act.dca and risk.exit read an omitted offset unit or value as ticks and 0, not the catalog default")]
    public void An_exit_stop_offset_that_leaves_out_its_unit_is_counted_in_atr()
    {
        (BacktestResult expected, DocumentStrategy explicitRun) = Run(ExitDocument("""{ "unit": "atr", "value": "2" }"""));
        Assert.Contains(explicitRun.Decisions, d => d.Kind == "exit" && d.Message.StartsWith("protecting", StringComparison.Ordinal));

        (BacktestResult actual, DocumentStrategy omittedRun) = Run(ExitDocument("""{ "value": "2" }"""));

        Assert.Equal(
            explicitRun.Decisions.Where(d => d.Kind == "exit").Select(d => d.Message).Take(3),
            omittedRun.Decisions.Where(d => d.Kind == "exit").Select(d => d.Message).Take(3));
        Assert.Equal(Fixtures.Fingerprint(expected), Fixtures.Fingerprint(actual));
    }

    private static (BacktestResult Result, DocumentStrategy Strategy) Run(string json)
    {
        StrategyDocument document = DocumentJson.Deserialize(json);
        ValidationReport report = new DocumentValidator().Validate(document);
        Assert.True(report.IsValid, string.Join("; ", report.Findings.Select(f => f.Code + " " + f.Message)));
        return Fixtures.RunBacktest(document, bars: 1500);
    }

    private static string Document(string nodes, string edges) => $$"""
        {
          "schemaVersion": "2.0",
          "id": "offset-defaults",
          "name": "Offset defaults",
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "fast", "type": "ind.ema", "params": { "period": 5 } },
            { "id": "slow", "type": "ind.ema", "params": { "period": 20 } },
            { "id": "atr", "type": "ind.atr", "params": { "period": 14 } },
            { "id": "crossUp", "type": "cond.cross", "params": { "direction": "above" } },
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.05" }, "onlyWhenFlat": true } },
            {{nodes}}
          ],
          "edges": [
            { "from": "bars:bars", "to": "fast:bars" },
            { "from": "bars:bars", "to": "slow:bars" },
            { "from": "bars:bars", "to": "atr:bars" },
            { "from": "fast:value", "to": "crossUp:value" },
            { "from": "slow:value", "to": "crossUp:reference" },
            { "from": "crossUp:out", "to": "buy:trigger" },
            {{edges}}
          ],
          "repeat": { "enabled": true }
        }
        """;

    // A wide fixed stop from risk.exit, then act.trail pulling it up behind the close while a position is open.
    private static string TrailDocument(string distance) => Document(
        $$"""
            { "id": "protect", "type": "risk.exit", "params": { "stop": { "anchor": "entry", "offset": { "unit": "price", "value": "2000" } }, "target": { "unit": "none" }, "trail": { "enabled": false } } },
            { "id": "pos", "type": "data.position" },
            { "id": "now", "type": "data.price" },
            { "id": "trail", "type": "act.trail", "params": { "distance": {{distance}} } }
        """,
        """
            { "from": "buy:position", "to": "protect:position" },
            { "from": "pos:open", "to": "trail:enable" },
            { "from": "now:value", "to": "trail:reference" },
            { "from": "atr:value", "to": "trail:atr" }
        """);

    private static string DcaDocument(string firstStep) => Document(
        $$"""
            { "id": "safety", "type": "act.dca", "params": { "count": 2, "firstStep": {{firstStep}}, "postOnly": false } }
        """,
        """
            { "from": "buy:filled", "to": "safety:trigger" },
            { "from": "buy:position", "to": "safety:position" },
            { "from": "atr:value", "to": "safety:atr" }
        """);

    private static string ExitDocument(string offset) => Document(
        $$"""
            { "id": "protect", "type": "risk.exit", "params": { "stop": { "anchor": "entry", "offset": {{offset}} }, "target": { "unit": "r", "value": "2" }, "trail": { "enabled": false } } }
        """,
        """
            { "from": "buy:position", "to": "protect:position" },
            { "from": "atr:value", "to": "protect:atr" }
        """);
}
