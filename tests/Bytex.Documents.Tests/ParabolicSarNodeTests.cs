using System.Text.Json;
using Bytex.Backtest;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;
using Xunit;

namespace Bytex.Documents.Tests;

// Why: a parabolic SAR's acceleration starts at its step and grows to its maximum, and the indicator refuses a maximum
// below the step when the strategy builds the node. The catalog bounds each number on its own - the step from 0.001,
// the maximum from 0.01 - so a maximum of 0.01 beside the default step of 0.02 passed validation and the strategy then
// faulted before its first bar.
public sealed class ParabolicSarNodeTests
{
    private const string Subject = "sar";

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static StrategyDocument Document(decimal step, decimal maximum) => new()
    {
        Id = "sar",
        Name = "Parabolic SAR",
        Instruments = [new InstrumentRef { Ref = "primary", MarketKey = Fixtures.BtcUsdt().Id.Value }],
        CandleSeriesDefinitions = [new CandleSeriesRef { Ref = "main", Instrument = "primary", Step = 1, Aggregation = "minute" }],
        Nodes =
        [
            new NodeDef { Id = "bars", Type = "data.bars", Params = Json("""{ "candleSeries": "main" }""") },
            new NodeDef { Id = Subject, Type = "ind.psar", Params = JsonSerializer.SerializeToElement(new Dictionary<string, decimal> { ["step"] = step, ["maximum"] = maximum }) },
            new NodeDef { Id = "gate", Type = "cond.compare", Params = Json("""{ "op": "gt", "value": "0" }""") },
            new NodeDef { Id = "entry", Type = "act.order", Params = Json("""{ "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.01" }, "onlyWhenFlat": true }""") },
        ],
        Edges =
        [
            new EdgeDef { From = "bars:bars", To = Subject + ":bars" },
            new EdgeDef { From = Subject + ":direction", To = "gate:a" },
            new EdgeDef { From = "gate:out", To = "entry:trigger" },
        ],
    };

    [Fact]
    public void A_maximum_below_the_step_is_refused_by_the_validator_because_the_run_cannot_build_it()
    {
        // Both numbers are inside their own bounds; together they describe an acceleration that starts above its cap.
        ValidationReport report = new DocumentValidator().Validate(Document(0.02m, 0.01m));
        Assert.True(
            report.Findings.Any(f => f.Code == Codes.ParamOutOfRange && f.NodeId == Subject),
            "a maximum of 0.01 below the step of 0.02 passed validation, and the run then faults building the node: "
            + (report.IsValid ? "valid" : string.Join("; ", report.Findings)));

        // A maximum equal to the step is an acceleration that never grows, which the indicator accepts: it validates,
        // runs, and publishes a stop.
        Assert.True(new DocumentValidator().Validate(Document(0.02m, 0.02m)).IsValid);
        (BacktestResult result, DocumentStrategy strategy) = Fixtures.RunBacktest(Document(0.02m, 0.02m), bars: 20);
        Assert.Empty(result.FaultedStrategies);
        Assert.True(strategy.LastValues.ContainsKey(Subject + ":value"));
    }
}
