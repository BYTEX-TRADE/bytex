using System.Text.Json;
using Bytex.Backtest;
using Bytex.Core.Model.Data;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;

namespace Bytex.Documents.Tests;

// Why: a condition wired to this node trades on what it publishes. A window in which nothing traded has no money flow, so
// the node has to publish no value for it rather than a zero, which a condition would read as buying and selling in balance.
public sealed class ChaikinMoneyFlowNodeTests
{
    [Fact]
    public void It_publishes_the_indicator_once_the_window_is_full()
    {
        using NodeHarness h = new();
        INodeEvaluator node = h.Create("ind.cmf", new { period = 2 }, ["bars"]);

        IReadOnlyDictionary<string, object?> first = Feed(h, node, 1, open: 100m, close: 104m, volume: 3m);
        Assert.Equal(false, first["ready"]);
        Assert.Null(first.GetValueOrDefault("value"));

        // All of 3 bought, all of 1 sold: (3 - 1) / 4.
        IReadOnlyDictionary<string, object?> second = Feed(h, node, 2, open: 104m, close: 100m, volume: 1m);
        Assert.Equal(true, second["ready"]);
        Assert.Equal(0.5m, second["value"]);
    }

    [Fact]
    public void It_publishes_no_value_while_nothing_trades_and_resumes_with_the_next_volume()
    {
        using NodeHarness h = new();
        INodeEvaluator node = h.Create("ind.cmf", new { period = 1 }, ["bars"]);
        Assert.Equal(1m, Feed(h, node, 1, open: 100m, close: 104m, volume: 3m)["value"]);

        IReadOnlyDictionary<string, object?> halted = Feed(h, node, 2, open: 104m, close: 104m, volume: 0m);
        Assert.Equal(false, halted["ready"]);
        Assert.Null(halted.GetValueOrDefault("value"));

        Assert.Equal(-1m, Feed(h, node, 3, open: 104m, close: 100m, volume: 2m)["value"]);
    }

    // The whole path: a written document, the validator, a backtest that trades on the node, and the value it ends on.
    [Fact]
    public void A_document_that_trades_on_it_validates_and_runs()
    {
        const int bars = 300;
        StrategyDocument document = Document(period: 20);
        ValidationReport report = new DocumentValidator().Validate(document);
        Assert.True(report.IsValid, string.Join("; ", report.Findings.Select(f => f.Code + " " + f.Message)));

        (BacktestResult result, DocumentStrategy strategy) = Fixtures.RunBacktest(document, bars);

        decimal flow = 0m;
        decimal volume = 0m;
        foreach (Bar bar in Fixtures.RandomWalkBars(Fixtures.BtcUsdt(), Fixtures.MinuteBars(Fixtures.BtcUsdt()), bars).TakeLast(20))
        {
            decimal range = bar.High.Value - bar.Low.Value;
            flow += (2m * bar.Close.Value - bar.High.Value - bar.Low.Value) / range * bar.Volume.Value;
            volume += bar.Volume.Value;
        }

        Assert.Equal(bars, (int)result.Iterations);
        Assert.NotEmpty(result.Fills);
        Assert.Equal(flow / volume, Assert.IsType<decimal>(strategy.LastValues["cmf:value"]), 20);
    }

    [Fact]
    public void A_document_with_no_bars_in_its_period_is_refused() =>
        Assert.False(new DocumentValidator().Validate(Document(period: 0)).IsValid);

    private static StrategyDocument Document(int period)
    {
        static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();
        return new StrategyDocument
        {
            Id = "money-flow",
            Name = "Buy while money flows in",
            Instruments = [new InstrumentRef { Ref = "primary", MarketKey = Fixtures.BtcUsdt().Id.Value }],
            CandleSeriesDefinitions = [new CandleSeriesRef { Ref = "main", Instrument = "primary", Step = 1, Aggregation = "minute" }],
            Nodes =
            [
                new NodeDef { Id = "bars", Type = "data.bars", Params = Json("""{ "candleSeries": "main" }""") },
                new NodeDef { Id = "cmf", Type = "ind.cmf", Params = Json($$"""{ "period": {{period}} }""") },
                new NodeDef { Id = "gate", Type = "cond.compare", Params = Json("""{ "op": "gt", "value": "0" }""") },
                new NodeDef { Id = "entry", Type = "act.order", Params = Json("""{ "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.01" }, "onlyWhenFlat": true }""") },
            ],
            Edges =
            [
                new EdgeDef { From = "bars:bars", To = "cmf:bars" },
                new EdgeDef { From = "cmf:value", To = "gate:a" },
                new EdgeDef { From = "gate:out", To = "entry:trigger" },
            ],
        };
    }

    private static IReadOnlyDictionary<string, object?> Feed(NodeHarness h, INodeEvaluator node, int minute, decimal open, decimal close, decimal volume)
    {
        // The runtime updates a node's indicators with the closed bar before it evaluates the node.
        Bar bar = h.Candle(minute, close, volume, open);
        Assert.Single(Assert.IsAssignableFrom<IIndicatorHost>(node).Indicators).Indicator.Update(bar);
        return h.Eval(node, minute, bar: bar);
    }
}
