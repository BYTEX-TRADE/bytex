using System.Text.Json;
using Bytex.Documents.Catalog;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;

namespace Bytex.Documents.Tests;

// Why: cond.time.session in its "close" phase is "true for the last bars of the session, counting back from the end".
// Asked for the last two bars, a strategy that flattens or stops entering before the session ends has to be told on
// exactly two bars - one more is a bar of the session taken away from it, which on an hourly session is an hour.
public sealed class SessionPhaseTests
{
    private const string Recorder = "test.recorder";

    /// <summary>Records what the condition said on every frame, against the time of the bar it said it on.</summary>
    private sealed class RecorderNode : INodeEvaluator
    {
        private readonly List<(DateTimeOffset Time, bool Out)> _seen;

        public RecorderNode(List<(DateTimeOffset Time, bool Out)> seen) => _seen = seen;

        public void Evaluate(EvalContext ctx) => _seen.Add((ctx.Bar.EventTime.ToDateTimeOffset(), ctx.Bool("in")));
    }

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static List<(DateTimeOffset Time, bool Out)> Run(string phase, int bars, string start, string end, int count)
    {
        List<(DateTimeOffset Time, bool Out)> seen = new();
        NodeCatalog catalog = new(NodeCatalog.Default.Types);
        catalog.Register(new NodeTypeDescriptor
        {
            Type = Recorder,
            Kind = NodeKind.Custom,
            DisplayName = "Recorder",
            FaceTemplate = "Records the condition",
            Inputs = [new PortSpec("in", ValueKind.Bool)],
            Factory = _ => new RecorderNode(seen),
        });

        StrategyDocument document = new()
        {
            Id = "session-phase",
            Name = "Session phase",
            Instruments = [new InstrumentRef { Ref = "primary", MarketKey = Fixtures.BtcUsdt().Id.Value }],
            CandleSeriesDefinitions = [new CandleSeriesRef { Ref = "main", Instrument = "primary", Step = 1, Aggregation = "minute" }],
            Nodes =
            [
                new NodeDef { Id = "bars", Type = "data.bars", Params = Json("""{ "candleSeries": "main" }""") },
                new NodeDef { Id = "session", Type = "cond.time.session", Params = Json($$"""{ "start": "{{start}}", "end": "{{end}}", "phase": "{{phase}}", "bars": {{bars}} }""") },
                new NodeDef { Id = "seen", Type = Recorder },
                new NodeDef { Id = "buy", Type = "act.order", Params = Json("""{ "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.01" } }""") },
            ],
            Edges = [new EdgeDef { From = "session:out", To = "seen:in" }, new EdgeDef { From = "session:out", To = "buy:trigger" }],
        };

        Fixtures.RunBacktest(document, bars: count, catalog: catalog);
        return seen;
    }

    // The fixture's one-minute bars are stamped 00:01, 00:02, ... on 2025-01-01. The session runs 00:00 to 00:10, so
    // its last bar is the one stamped 00:10, the one before it 00:09, and so on back.
    // The open phase counts its bars from the start, and asked for two it holds on two: the first two bars inside.
    [Fact]
    public void The_open_phase_holds_on_exactly_the_first_bars_of_the_session()
    {
        DateTimeOffset day = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);

        List<(DateTimeOffset Time, bool Out)> seen = Run("open", 2, "00:00", "00:10", count: 12);

        Assert.Equal([day.AddMinutes(1), day.AddMinutes(2)], seen.Where(s => s.Out).Select(s => s.Time));
    }

    // And the close phase, counting back from the end, has to hold on as many: asked for N, the last N bars.
    [Theory]
    [InlineData(1, new[] { 10 })]
    [InlineData(2, new[] { 9, 10 })]
    [InlineData(3, new[] { 8, 9, 10 })]
    public void The_close_phase_holds_on_exactly_the_last_bars_of_the_session(int bars, int[] minutes)
    {
        DateTimeOffset day = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);

        List<(DateTimeOffset Time, bool Out)> seen = Run("close", bars, "00:00", "00:10", count: 12);

        Assert.Equal(12, seen.Count);
        Assert.Equal(minutes.Select(m => day.AddMinutes(m)), seen.Where(s => s.Out).Select(s => s.Time));
    }
}
