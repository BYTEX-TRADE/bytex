using System.Text.Json;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;
using Xunit;

namespace Bytex.Documents.Tests;

// Why: ind.slope with percent on divided the change by the older value itself, so on a series below zero - MACD, ROC,
// a z-score, a distance - the percentage came out with the wrong sign: -10 rising to -5 read as falling fifty percent.
// The catalog promises the slope "as a percentage of the older value", which is a share of its size, and a strategy
// gating on a rising slope traded the opposite moves.
public sealed class SlopeNodeTests
{
    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private const int Bars = 50;

    /// <summary>
    /// The smallest strategy the validator accepts, with a one-bar percent slope on the close and another on the close
    /// negated, so the second series sits below zero and moves the opposite way by the same share of its size.
    /// </summary>
    private static StrategyDocument Document() => new()
    {
        Id = "slope-percent",
        Name = "Percent slope either side of zero",
        Instruments = [new InstrumentRef { Ref = "primary", MarketKey = Fixtures.BtcUsdt().Id.Value }],
        CandleSeriesDefinitions = [new CandleSeriesRef { Ref = "main", Instrument = "primary", Step = 1, Aggregation = "minute" }],
        Nodes =
        [
            new NodeDef { Id = "bars", Type = "data.bars", Params = Json("""{ "candleSeries": "main" }""") },
            new NodeDef { Id = "avg", Type = "ind.ema", Params = Json("""{ "period": 5 }""") },
            new NodeDef { Id = "gate", Type = "cond.compare", Params = Json("""{ "op": "gt", "value": "0" }""") },
            new NodeDef { Id = "entry", Type = "act.order", Params = Json("""{ "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.01" }, "onlyWhenFlat": true }""") },
            new NodeDef { Id = "negated", Type = "ind.math", Params = Json("""{ "op": "multiply", "value": "-1" }""") },
            new NodeDef { Id = "above", Type = "ind.slope", Params = Json("""{ "lookback": 1, "percent": true }""") },
            new NodeDef { Id = "below", Type = "ind.slope", Params = Json("""{ "lookback": 1, "percent": true }""") },
        ],
        Edges =
        [
            new EdgeDef { From = "bars:bars", To = "avg:bars" },
            new EdgeDef { From = "avg:value", To = "gate:a" },
            new EdgeDef { From = "gate:out", To = "entry:trigger" },
            new EdgeDef { From = "bars:close", To = "negated:a" },
            new EdgeDef { From = "bars:close", To = "above:value" },
            new EdgeDef { From = "negated:value", To = "below:value" },
        ],
    };

    [Fact]
    public void A_percent_slope_keeps_the_direction_of_a_series_below_zero()
    {
        StrategyDocument document = Document();
        ValidationReport report = new DocumentValidator().Validate(document);
        Assert.True(report.IsValid, string.Join("; ", report.Findings.Select(f => f.Code + " " + f.Message)));

        (_, DocumentStrategy strategy) = Fixtures.RunBacktest(document, bars: Bars);

        // The expectation comes from the bars the run is fed, not from the node: the last close's change as a share
        // of the close before it.
        Instrument instrument = Fixtures.BtcUsdt();
        IReadOnlyList<Bar> bars = Fixtures.RandomWalkBars(instrument, Fixtures.MinuteBars(instrument), Bars);
        decimal last = bars[^1].Close.Value;
        decimal previous = bars[^2].Close.Value;
        decimal percent = (last - previous) / previous * 100m;
        Assert.NotEqual(0m, percent);

        Assert.Equal(percent, Published(strategy, "above:value"));

        // Negated, the series moves the other way by the same share of its size.
        Assert.Equal(-percent, Published(strategy, "below:value"));
    }

    private static decimal Published(DocumentStrategy strategy, string port) => strategy.LastValues[port] switch
    {
        Price price => price.Value,
        decimal d => d,
        var other => throw new InvalidOperationException($"{port} published {other?.GetType().Name ?? "nothing"}"),
    };
}
