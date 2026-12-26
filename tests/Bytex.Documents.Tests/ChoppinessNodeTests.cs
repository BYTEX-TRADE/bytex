using System.Text.Json;
using Bytex.Backtest;
using Bytex.Documents.Catalog;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;

namespace Bytex.Documents.Tests;

public sealed class ChoppinessNodeTests
{
    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    [Fact]
    public void Choppiness_node_validates_runs_and_publishes_bounded_value()
    {
        StrategyDocument document = new()
        {
            Id = "chop-node-smoke",
            Name = "Choppiness node smoke",
            Instruments = [new InstrumentRef { Ref = "primary", MarketKey = Fixtures.BtcUsdt().Id.Value }],
            CandleSeriesDefinitions = [new CandleSeriesRef { Ref = "main", Instrument = "primary", Step = 1, Aggregation = "minute" }],
            Nodes =
            [
                new NodeDef { Id = "bars", Type = "data.bars", Params = Json("""{ "candleSeries": "main" }""") },
                new NodeDef { Id = "chop", Type = "ind.chop", Params = Json("""{ "period": 14 }""") },
                new NodeDef { Id = "trending", Type = "cond.compare", Params = Json("""{ "op": "lt", "value": "50" }""") },
                new NodeDef { Id = "entry", Type = "act.order", Params = Json("""{ "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.01" }, "onlyWhenFlat": true }""") },
            ],
            Edges =
            [
                new EdgeDef { From = "bars:bars", To = "chop:bars" },
                new EdgeDef { From = "chop:value", To = "trending:a" },
                new EdgeDef { From = "trending:out", To = "entry:trigger" },
            ],
        };

        ValidationReport report = new DocumentValidator().Validate(document);
        Assert.True(report.IsValid, string.Join("; ", report.Findings.Select(f => f.ToString())));

        (BacktestResult first, DocumentStrategy strategy) = Fixtures.RunBacktest(document, bars: 120);
        (BacktestResult second, _) = Fixtures.RunBacktest(document, bars: 120);

        Assert.Equal(Fixtures.Fingerprint(first), Fixtures.Fingerprint(second));
        Assert.True(strategy.LastValues.TryGetValue("chop:ready", out object? ready) && ready is true);
        Assert.True(strategy.LastValues.TryGetValue("chop:value", out object? raw) && raw is decimal value && value >= 0m && value <= 100m);
    }

    [Fact]
    public void Choppiness_node_descriptor_enforces_minimum_period_two()
    {
        NodeTypeDescriptor descriptor = Assert.IsType<NodeTypeDescriptor>(NodeCatalog.Default.Find("ind.chop"));
        ParamSpec period = Assert.IsType<ParamSpec>(descriptor.Param("period"));

        Assert.Equal("2", period.Min);
        Assert.Equal("14", period.Default);
    }
}
