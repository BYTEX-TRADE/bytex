using System.Text.Json;
using Bytex.Backtest;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;
using Xunit;

namespace Bytex.Documents.Tests;

// Why: a least-squares line needs two points, and the regression indicator refuses a period of one when the strategy
// builds the node. The catalog described the period with the default lower bound of one, so the validator passed a
// document the engine cannot start: the strategy faulted before its first bar and the run reported nothing else.
public sealed class LinearRegressionNodeTests
{
    private const string Subject = "fit";

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static StrategyDocument Document(int period) => new()
    {
        Id = "regression",
        Name = "Regression over a period",
        Instruments = [new InstrumentRef { Ref = "primary", MarketKey = Fixtures.BtcUsdt().Id.Value }],
        CandleSeriesDefinitions = [new CandleSeriesRef { Ref = "main", Instrument = "primary", Step = 1, Aggregation = "minute" }],
        Nodes =
        [
            new NodeDef { Id = "bars", Type = "data.bars", Params = Json("""{ "candleSeries": "main" }""") },
            new NodeDef { Id = Subject, Type = "ind.linreg", Params = JsonSerializer.SerializeToElement(new Dictionary<string, int> { ["period"] = period }) },
            new NodeDef { Id = "gate", Type = "cond.compare", Params = Json("""{ "op": "gt", "value": "0" }""") },
            new NodeDef { Id = "entry", Type = "act.order", Params = Json("""{ "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.01" }, "onlyWhenFlat": true }""") },
        ],
        Edges =
        [
            new EdgeDef { From = "bars:bars", To = Subject + ":bars" },
            new EdgeDef { From = Subject + ":slope", To = "gate:a" },
            new EdgeDef { From = "gate:out", To = "entry:trigger" },
        ],
    };

    [Fact]
    public void A_period_of_one_is_refused_by_the_validator_because_the_run_cannot_build_it()
    {
        // One bar is not a line. The indicator refuses it when the node is built, so a document that passes validation
        // with it starts a strategy that faults before its first bar. The validator has to refuse it by the bound.
        ValidationReport report = new DocumentValidator().Validate(Document(1));
        Assert.True(
            report.Findings.Any(f => f.Code == Codes.ParamOutOfRange && f.NodeId == Subject),
            "a period of 1 passed validation, and the run then faults building the node: " + (report.IsValid ? "valid" : string.Join("; ", report.Findings)));

        // Two points is the shortest line there is: it validates, runs, and publishes a slope.
        Assert.True(new DocumentValidator().Validate(Document(2)).IsValid);
        (BacktestResult result, DocumentStrategy strategy) = Fixtures.RunBacktest(Document(2), bars: 20);
        Assert.Empty(result.FaultedStrategies);
        Assert.True(strategy.LastValues.ContainsKey(Subject + ":slope"));
    }
}
