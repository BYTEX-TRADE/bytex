using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Annotations;
using Bytex.Documents.Catalog;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;

namespace Bytex.Documents.Tests;

// risk.noEntryNear judges "now" from ctx.Bar.EventTime. On a tick frame (evaluation: trade/quote/either) the bar is the
// last CLOSED bar, so "now" is up to one whole bar interval in the past: a trade print 15 minutes before a scheduled
// event, on hourly bars, is judged as if it happened 60 minutes earlier, and the blackout says entries are fine.
public sealed class NoEntryNearTickTimeTests
{
    private const string Recorder = "test.okRecorder";

    private sealed record Seen(FrameTrigger Trigger, decimal Last, bool Ok);

    private sealed class OkRecorder : INodeEvaluator
    {
        private readonly List<Seen> _seen;

        public OkRecorder(List<Seen> seen) => _seen = seen;

        public void Evaluate(EvalContext ctx)
        {
            _seen.Add(new Seen(ctx.Trigger, ctx.Last, ctx.Bool("ok")));
            ctx.Set("out", false);
        }
    }

    private static NodeCatalog CatalogWith(List<Seen> seen)
    {
        NodeCatalog catalog = new(NodeCatalog.Default.Types);
        catalog.Register(new NodeTypeDescriptor
        {
            Type = Recorder,
            Kind = NodeKind.Custom,
            DisplayName = "Ok recorder",
            FaceTemplate = "Records ok",
            Inputs = [new PortSpec("ok", ValueKind.Bool)],
            Outputs = [new PortSpec("out", ValueKind.Bool)],
            Factory = _ => new OkRecorder(seen),
        });
        return catalog;
    }

    private static readonly DateTimeOffset Day = new(2025, 1, 6, 0, 0, 0, TimeSpan.Zero);

    private static UnixNanos At(int hour, int minute) => UnixNanos.FromDateTimeOffset(Day.AddHours(hour).AddMinutes(minute));

    private static StrategyDocument Document(
        string gate = """{ "id": "blackout", "type": "risk.noEntryNear", "params": { "before": 30, "after": 30 } }""",
        string gatePort = "blackout:ok") => DocumentJson.Deserialize($$"""
        {
          "schemaVersion": "2.0",
          "id": "news-blackout",
          "name": "News blackout",
          "evaluation": "trade",
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "hour", "priceType": "last", "source": "provider" } ],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            {{gate}},
            { "id": "rec", "type": "{{Recorder}}" },
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.01" } } }
          ],
          "edges": [
            { "from": "{{gatePort}}", "to": "rec:ok" },
            { "from": "rec:out", "to": "buy:trigger" }
          ],
          "repeat": { "enabled": true }
        }
        """);

    [Fact(Skip = "BUG: #780 - time-based document nodes read the last closed bar's time on tick frames")]
    public void A_trade_tick_fifteen_minutes_before_a_scheduled_event_is_inside_the_blackout()
    {
        CurrencyPair instrument = Fixtures.BtcUsdt();
        CandleSeries hourly = new(instrument.Id, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));

        Bar HourBar(int closeHour, decimal close) => new(hourly, instrument.MakePrice(close), instrument.MakePrice(close + 1m), instrument.MakePrice(close - 1m),
            instrument.MakePrice(close), instrument.MakeQuantity(10m), At(closeHour, 0), At(closeHour, 0));

        TradeTick Print(int hour, int minute, decimal price) => new(instrument.Id, instrument.MakePrice(price), instrument.MakeQuantity(1m), AggressorSide.Buyer,
            new TradeId($"T-{hour}-{minute}"), At(hour, minute), At(hour, minute));

        // A rate decision at 14:00 UTC, known since the start of the day.
        Annotation rateDecision = new(Guid.NewGuid(), At(14, 0), At(0, 0), null, [AnnotationScope.Global], "calendar",
            AnnotationSeverity.Critical, "Rate decision", null, null, "venue:calendar");

        List<IData> data =
        [
            rateDecision,
            HourBar(11, 100m),
            HourBar(12, 101m),
            HourBar(13, 102m),
            Print(13, 45, 102.45m), // 13:45 - fifteen minutes before the event, inside the 30-minute blackout
            HourBar(14, 103m),      // 14:00 - the event itself
        ];

        List<Seen> seen = [];
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "blackout" });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(1_000_000m, Currencies.USDT)],
        });
        engine.AddData(data);
        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = Document(), StrategyId = new StrategyId("Doc-001") }, CatalogWith(seen));
        engine.AddStrategy(strategy);
        engine.Run();

        // Control: the annotation reached the node - the bar that closes at 14:00 is (correctly) inside the blackout.
        Seen atEvent = Assert.Single(seen, s => s.Trigger == FrameTrigger.BarClose && s.Last == 103m);
        Assert.False(atEvent.Ok);

        // The bug: the 13:45 print is judged at 13:00 (the last closed bar's time), so the blackout reports ok = true.
        Seen print = Assert.Single(seen, s => s.Trigger == FrameTrigger.Trade);
        Assert.Equal(102.45m, print.Last);
        Assert.False(print.Ok, "a trade at 13:45 is 15 minutes before a 14:00 event with a 30-minute blackout, but risk.noEntryNear said ok");
    }

    // The same frame-time bug in the event nodes: a tick frame judged them at the last closed bar's time.
    private static List<Seen> RunHourlyWithPrintAt1345(StrategyDocument document, Annotation annotation)
    {
        CurrencyPair instrument = Fixtures.BtcUsdt();
        CandleSeries hourly = new(instrument.Id, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));

        Bar HourBar(int closeHour, decimal close) => new(hourly, instrument.MakePrice(close), instrument.MakePrice(close + 1m), instrument.MakePrice(close - 1m),
            instrument.MakePrice(close), instrument.MakeQuantity(10m), At(closeHour, 0), At(closeHour, 0));

        List<IData> data =
        [
            annotation,
            HourBar(11, 100m),
            HourBar(12, 101m),
            HourBar(13, 102m),
            new TradeTick(instrument.Id, instrument.MakePrice(102.45m), instrument.MakeQuantity(1m), AggressorSide.Buyer, new TradeId("T-13-45"), At(13, 45), At(13, 45)),
            HourBar(14, 103m),
        ];

        List<Seen> seen = [];
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "event-tick-time" });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(1_000_000m, Currencies.USDT)],
        });
        engine.AddData(data);
        engine.AddStrategy(new DocumentStrategy(new DocumentStrategyConfig { Document = document, StrategyId = new StrategyId("Doc-002") }, CatalogWith(seen)));
        engine.Run();
        return seen;
    }

    [Fact(Skip = "BUG: #780 - time-based document nodes read the last closed bar's time on tick frames")]
    public void Event_proximity_on_a_trade_tick_fifteen_minutes_before_an_event_is_near()
    {
        Annotation rateDecision = new(Guid.NewGuid(), At(14, 0), At(0, 0), null, [AnnotationScope.Global], "calendar",
            AnnotationSeverity.Critical, "Rate decision", null, null, "venue:calendar");
        StrategyDocument document = Document(
            """{ "id": "prox", "type": "event.proximity", "params": { "before": 30, "after": 30 } }""", "prox:near");

        List<Seen> seen = RunHourlyWithPrintAt1345(document, rateDecision);

        // Control: the 13:00 bar is an hour before the event, outside the window; the 14:00 bar is on it.
        Assert.False(Assert.Single(seen, s => s.Trigger == FrameTrigger.BarClose && s.Last == 102m).Ok);
        Assert.True(Assert.Single(seen, s => s.Trigger == FrameTrigger.BarClose && s.Last == 103m).Ok);

        Seen print = Assert.Single(seen, s => s.Trigger == FrameTrigger.Trade);
        Assert.True(print.Ok, "a trade at 13:45 is 15 minutes before a 14:00 event with a 30-minute window, but event.proximity said not near");
    }

    [Fact(Skip = "BUG: #780 - time-based document nodes read the last closed bar's time on tick frames")]
    public void Event_active_on_a_trade_tick_inside_a_window_that_opened_after_the_last_bar_is_active()
    {
        // Maintenance 13:30 to 13:50: it opens after the 13:00 bar and is over by the 14:00 bar, so only the print is inside it.
        Annotation maintenance = new(Guid.NewGuid(), At(13, 30), At(0, 0), At(13, 50), [AnnotationScope.Global], "maintenance",
            AnnotationSeverity.Warning, "Venue maintenance", null, null, "venue:calendar");
        StrategyDocument document = Document("""{ "id": "maint", "type": "event.active" }""", "maint:active");

        List<Seen> seen = RunHourlyWithPrintAt1345(document, maintenance);

        Assert.All(seen.Where(s => s.Trigger == FrameTrigger.BarClose), s => Assert.False(s.Ok));
        Seen print = Assert.Single(seen, s => s.Trigger == FrameTrigger.Trade);
        Assert.True(print.Ok, "a trade at 13:45 is inside a 13:30-13:50 maintenance window, but event.active said inactive");
    }
}
