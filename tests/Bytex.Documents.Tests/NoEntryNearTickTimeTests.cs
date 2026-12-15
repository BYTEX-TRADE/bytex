using System.Globalization;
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

public sealed class NoEntryNearTickTimeTests
{
    private const string Recorder = "test.eventRecorder";

    private sealed record RecordedFrame(
        FrameTrigger Trigger,
        UnixNanos ClockTime,
        UnixNanos BarTime,
        bool? BoolOut,
        decimal? MinutesToNext,
        decimal? Count);

    private sealed class FrameRecorderNode : INodeEvaluator
    {
        private readonly List<RecordedFrame> _frames;

        public FrameRecorderNode(List<RecordedFrame> frames) => _frames = frames;

        public void Evaluate(EvalContext ctx)
        {
            object? flag = ctx.Input("flag");
            _frames.Add(new RecordedFrame(
                ctx.Trigger,
                ctx.Services.Clock.Timestamp,
                ctx.Bar.EventTime,
                flag as bool?,
                ctx.Dec("minutesToNext"),
                ctx.Dec("count")));
            ctx.Set("out", false);
        }
    }

    private static NodeCatalog CatalogWith(List<RecordedFrame> frames)
    {
        NodeCatalog catalog = new(NodeCatalog.Default.Types);
        catalog.Register(new NodeTypeDescriptor
        {
            Type = Recorder,
            Kind = NodeKind.Custom,
            DisplayName = "Frame recorder",
            FaceTemplate = "Records event and risk node outputs per frame",
            Inputs =
            [
                new PortSpec("flag", ValueKind.Bool),
                new PortSpec("minutesToNext", ValueKind.Series),
                new PortSpec("count", ValueKind.Series),
            ],
            Outputs = [new PortSpec("out", ValueKind.Bool)],
            Factory = _ => new FrameRecorderNode(frames),
        });
        return catalog;
    }

    private static CurrencyPair Instrument() => Fixtures.BtcUsdt();

    private static CandleSeries HourlyBars(Instrument instrument) =>
        new(instrument.Id, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));

    private static UnixNanos AtUtc(int hour, int minute = 0) =>
        UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 1, hour, minute, 0, TimeSpan.Zero));

    private static Bar HourlyBar(Instrument instrument, CandleSeries candleSeries, int hour, decimal price = 100m)
    {
        UnixNanos ts = AtUtc(hour);
        return new Bar(
            candleSeries,
            instrument.MakePrice(price),
            instrument.MakePrice(price),
            instrument.MakePrice(price),
            instrument.MakePrice(price),
            instrument.MakeQuantity(10m),
            ts,
            ts);
    }

    private static TradeTick TradeAt(Instrument instrument, int hour, int minute, decimal price = 100m)
    {
        UnixNanos ts = AtUtc(hour, minute);
        return new TradeTick(
            instrument.Id,
            instrument.MakePrice(price),
            instrument.MakeQuantity(1m),
            AggressorSide.Buyer,
            new TradeId("T-" + ts.Value.ToString(CultureInfo.InvariantCulture)),
            ts,
            ts);
    }

    private static QuoteTick QuoteAt(Instrument instrument, int hour, int minute, decimal price = 100m)
    {
        UnixNanos ts = AtUtc(hour, minute);
        return new QuoteTick(
            instrument.Id,
            instrument.MakePrice(price),
            instrument.MakePrice(price),
            instrument.MakeQuantity(5m),
            instrument.MakeQuantity(5m),
            ts,
            ts);
    }

    private static Annotation GlobalEvent(UnixNanos eventTime, UnixNanos createdTime, UnixNanos? endTime = null) =>
        new(
            Guid.NewGuid(),
            eventTime,
            createdTime,
            endTime,
            [AnnotationScope.Global],
            "calendar",
            AnnotationSeverity.Critical,
            "Scheduled announcement",
            null,
            null,
            "venue:test");

    private static BacktestResult Run(StrategyDocument document, IEnumerable<IData> data, NodeCatalog? catalog = null)
    {
        Instrument instrument = Instrument();
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "event-tick-time" });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(1_000_000m, Currencies.USDT), new Money(10m, Currencies.BTC)],
        });
        engine.AddData(data);
        DocumentStrategy strategy = new(
            new DocumentStrategyConfig { Document = document, StrategyId = new StrategyId("Doc-001") },
            catalog ?? NodeCatalog.Default);
        engine.AddStrategy(strategy);
        engine.Run();
        return engine.GetResult();
    }

    private static StrategyDocument NoEntryNearDocument(string evaluation) => DocumentJson.Deserialize($$"""
        {
          "schemaVersion": "2.0",
          "id": "no-entry-near-ticks",
          "name": "No entry near on ticks",
          "evaluation": "{{evaluation}}",
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "hour", "priceType": "last", "source": "provider" } ],
          "nodes": [
            { "id": "now", "type": "data.price" },
            { "id": "above", "type": "cond.compare", "params": { "op": "gt", "value": "105" } },
            { "id": "guard", "type": "risk.noEntryNear", "params": { "before": 30, "after": 30, "minSeverity": "critical" } },
            { "id": "rec", "type": "{{Recorder}}" },
            { "id": "gate", "type": "flow.gate" },
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.01" }, "onlyWhenFlat": true } }
          ],
          "edges": [
            { "from": "now:value", "to": "above:a" },
            { "from": "guard:ok", "to": "rec:flag" },
            { "from": "guard:minutesToNext", "to": "rec:minutesToNext" },
            { "from": "above:out", "to": "gate:in" },
            { "from": "guard:ok", "to": "gate:enable" },
            { "from": "gate:out", "to": "buy:trigger" }
          ],
          "repeat": { "enabled": true }
        }
        """);

    [Fact]
    public void Risk_noEntryNear_blocks_a_trade_tick_entry_inside_the_blackout_window()
    {
        Instrument instrument = Instrument();
        CandleSeries series = HourlyBars(instrument);
        List<RecordedFrame> frames = [];
        List<IData> data =
        [
            GlobalEvent(AtUtc(14, 0), createdTime: AtUtc(11, 0)),
            HourlyBar(instrument, series, 11, 100m),
            HourlyBar(instrument, series, 12, 100m),
            HourlyBar(instrument, series, 13, 100m),
            TradeAt(instrument, 13, 45, 110m),
            HourlyBar(instrument, series, 14, 100m),
        ];

        BacktestResult result = Run(NoEntryNearDocument(EvaluationModes.Trade), data, CatalogWith(frames));

        RecordedFrame bar13 = Assert.Single(frames, f => f.ClockTime == AtUtc(13, 0));
        Assert.Equal(FrameTrigger.BarClose, bar13.Trigger);
        Assert.True(bar13.BoolOut);
        Assert.Equal(60m, bar13.MinutesToNext);

        RecordedFrame trade1345 = Assert.Single(frames, f => f.ClockTime == AtUtc(13, 45));
        Assert.Equal(FrameTrigger.Trade, trade1345.Trigger);
        Assert.False(trade1345.BoolOut);
        Assert.Equal(15m, trade1345.MinutesToNext);

        RecordedFrame bar14 = Assert.Single(frames, f => f.ClockTime == AtUtc(14, 0));
        Assert.Equal(FrameTrigger.BarClose, bar14.Trigger);
        Assert.False(bar14.BoolOut);
        Assert.Equal(0m, bar14.MinutesToNext);

        Assert.Equal(0, result.TotalOrders);
    }

    [Fact]
    public void Risk_noEntryNear_blocks_a_quote_tick_entry_inside_the_blackout_window()
    {
        Instrument instrument = Instrument();
        CandleSeries series = HourlyBars(instrument);
        List<RecordedFrame> frames = [];
        List<IData> data =
        [
            GlobalEvent(AtUtc(14, 0), createdTime: AtUtc(11, 0)),
            HourlyBar(instrument, series, 12, 100m),
            HourlyBar(instrument, series, 13, 100m),
            QuoteAt(instrument, 13, 45, 110m),
            HourlyBar(instrument, series, 14, 100m),
        ];

        BacktestResult result = Run(NoEntryNearDocument(EvaluationModes.Quote), data, CatalogWith(frames));

        RecordedFrame quote1345 = Assert.Single(frames, f => f.ClockTime == AtUtc(13, 45));
        Assert.Equal(FrameTrigger.Quote, quote1345.Trigger);
        Assert.False(quote1345.BoolOut);
        Assert.Equal(15m, quote1345.MinutesToNext);
        Assert.Equal(0, result.TotalOrders);
    }

    [Fact]
    public void Event_proximity_uses_tick_time_to_enter_and_leave_the_event_window()
    {
        Instrument instrument = Instrument();
        CandleSeries series = HourlyBars(instrument);
        List<RecordedFrame> frames = [];
        StrategyDocument document = DocumentJson.Deserialize($$"""
            {
              "schemaVersion": "2.0",
              "id": "event-proximity-ticks",
              "name": "Event proximity on ticks",
              "evaluation": "trade",
              "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
              "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "hour", "priceType": "last", "source": "provider" } ],
              "nodes": [
                { "id": "now", "type": "data.price" },
                { "id": "above", "type": "cond.compare", "params": { "op": "gt", "value": "1000" } },
                { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.01" }, "onlyWhenFlat": true } },
                { "id": "prox", "type": "event.proximity", "params": { "before": 30, "after": 30, "minSeverity": "critical" } },
                { "id": "rec", "type": "{{Recorder}}" }
              ],
              "edges": [
                { "from": "now:value", "to": "above:a" },
                { "from": "above:out", "to": "buy:trigger" },
                { "from": "prox:near", "to": "rec:flag" },
                { "from": "prox:minutesToNext", "to": "rec:minutesToNext" },
                { "from": "prox:count", "to": "rec:count" }
              ]
            }
            """);
        List<IData> data =
        [
            GlobalEvent(AtUtc(14, 0), createdTime: AtUtc(11, 0)),
            HourlyBar(instrument, series, 13),
            TradeAt(instrument, 13, 45),
            HourlyBar(instrument, series, 14),
            TradeAt(instrument, 14, 35),
            HourlyBar(instrument, series, 15),
        ];

        Run(document, data, CatalogWith(frames));

        RecordedFrame trade1345 = Assert.Single(frames, f => f.ClockTime == AtUtc(13, 45));
        Assert.True(trade1345.BoolOut);
        Assert.Equal(1m, trade1345.Count);
        Assert.Equal(15m, trade1345.MinutesToNext);

        RecordedFrame trade1435 = Assert.Single(frames, f => f.ClockTime == AtUtc(14, 35));
        Assert.False(trade1435.BoolOut);
        Assert.Equal(0m, trade1435.Count);
    }

    [Fact]
    public void Event_active_uses_tick_time_for_windows_that_start_or_end_between_bars()
    {
        Instrument instrument = Instrument();
        CandleSeries series = HourlyBars(instrument);
        List<RecordedFrame> frames = [];
        StrategyDocument document = DocumentJson.Deserialize($$"""
            {
              "schemaVersion": "2.0",
              "id": "event-active-ticks",
              "name": "Event active on ticks",
              "evaluation": "trade",
              "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
              "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "hour", "priceType": "last", "source": "provider" } ],
              "nodes": [
                { "id": "now", "type": "data.price" },
                { "id": "above", "type": "cond.compare", "params": { "op": "gt", "value": "1000" } },
                { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.01" }, "onlyWhenFlat": true } },
                { "id": "act", "type": "event.active", "params": { "minSeverity": "critical" } },
                { "id": "rec", "type": "{{Recorder}}" }
              ],
              "edges": [
                { "from": "now:value", "to": "above:a" },
                { "from": "above:out", "to": "buy:trigger" },
                { "from": "act:active", "to": "rec:flag" }
              ]
            }
            """);
        List<IData> data =
        [
            GlobalEvent(AtUtc(14, 10), createdTime: AtUtc(13, 0), endTime: AtUtc(14, 20)),
            HourlyBar(instrument, series, 14),
            TradeAt(instrument, 14, 5),
            TradeAt(instrument, 14, 15),
            TradeAt(instrument, 14, 25),
            HourlyBar(instrument, series, 15),
        ];

        Run(document, data, CatalogWith(frames));

        Assert.False(Assert.Single(frames, f => f.ClockTime == AtUtc(14, 5)).BoolOut);
        Assert.True(Assert.Single(frames, f => f.ClockTime == AtUtc(14, 15)).BoolOut);
        Assert.False(Assert.Single(frames, f => f.ClockTime == AtUtc(14, 25)).BoolOut);
    }
}
