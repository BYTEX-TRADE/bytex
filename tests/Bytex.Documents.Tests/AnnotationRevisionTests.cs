using System.Globalization;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Annotations;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;

namespace Bytex.Documents.Tests;

// Why: a calendar is not fixed. A release is moved, a maintenance window is extended, a severity is corrected, and the
// feed sends the same event again under the same id. Counting both versions kept a strategy out of the market around a
// time at which nothing happens any more.
public sealed class AnnotationRevisionTests
{
    private const string Document = """
        {
          "schemaVersion": "2.0",
          "id": "annotation-revision",
          "name": "Events",
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
          "parameters": [],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "events", "type": "event.proximity", "params": { "before": 2, "after": 2 } },
            { "id": "gate", "type": "risk.noEntryNear", "params": { "before": 2, "after": 2 } },
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": 0.05 }, "onlyWhenFlat": true } }
          ],
          "edges": [ { "from": "gate:ok", "to": "buy:trigger" } ],
          "repeat": { "enabled": true }
        }
        """;

    private static readonly Instrument _instrument = Fixtures.BtcUsdt();
    private static readonly CandleSeries _candleSeries = Fixtures.MinuteBars(_instrument);
    private static readonly Guid _event = new("6f1f0c1e-7e0f-4d0e-9a55-0b8f4b1f7c01");

    [Fact]
    public void An_event_that_was_moved_no_longer_counts_at_its_old_time()
    {
        // Announced for minute 10, moved to minute 60 before that. At minute 10 nothing is scheduled within two minutes.
        IReadOnlyDictionary<string, object?> values = Run(10, Event(_event, at: 10, sent: 1), Event(_event, at: 60, sent: 3));

        Assert.Equal(false, values["events:near"]);
        Assert.Equal(0m, values["events:count"]);
        Assert.Equal(50m, values["events:minutesToNext"]);
        Assert.Equal(true, values["gate:ok"]);
    }

    [Fact]
    public void A_corrected_severity_replaces_the_first_one()
    {
        // Sent as a warning, corrected to information, which is under the node's default threshold.
        IReadOnlyDictionary<string, object?> values = Run(10, Event(_event, at: 10, sent: 1), Event(_event, at: 10, sent: 3, AnnotationSeverity.Info));

        Assert.Equal(0m, values["events:count"]);
        Assert.Equal(true, values["gate:ok"]);
    }

    [Fact]
    public void An_event_sent_twice_is_one_event()
    {
        IReadOnlyDictionary<string, object?> values = Run(10, Event(_event, at: 10, sent: 1), Event(_event, at: 10, sent: 3));

        Assert.Equal(1m, values["events:count"]);
        Assert.Equal(false, values["gate:ok"]);
    }

    [Fact]
    public void Two_events_with_their_own_ids_both_count()
    {
        IReadOnlyDictionary<string, object?> values = Run(10, Event(_event, at: 9, sent: 1), Event(new Guid("6f1f0c1e-7e0f-4d0e-9a55-0b8f4b1f7c02"), at: 11, sent: 3));

        Assert.Equal(2m, values["events:count"]);
        Assert.Equal(false, values["gate:ok"]);
    }

    /// <summary>What the nodes published on the last of the minute bars.</summary>
    private static IReadOnlyDictionary<string, object?> Run(int minutes, params Annotation[] annotations)
    {
        StrategyDocument document = DocumentJson.Deserialize(Document);
        Assert.True(new DocumentValidator().Validate(document).IsValid);
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "annotations" });
        engine.AddInstrument(_instrument);
        engine.AddVenue(new SimulatedVenueConfig { Venue = Fixtures.Sim, AccountType = AccountType.Cash, StartingBalances = [new Money(1_000_000m, Currencies.USDT)] });
        engine.AddData(annotations);
        engine.AddData(Enumerable.Range(1, minutes).Select(i => (IData)Candle(i)));
        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = document, StrategyId = new StrategyId("Doc-001") });
        engine.AddStrategy(strategy);
        engine.Run();
        Assert.Empty(engine.GetResult().FaultedStrategies);
        return strategy.LastValues;
    }

    // Stamped the way the engine dispatches them: EventTime is when the event takes place, CreatedTime when it was sent.
    private static Annotation Event(Guid id, int at, int sent, AnnotationSeverity severity = AnnotationSeverity.Warning) =>
        new(id, Minute(at), Minute(sent), null, [AnnotationScope.Global], "calendar", severity,
            "Rate decision", null, null, "calendar:" + sent.ToString(CultureInfo.InvariantCulture));

    private static UnixNanos Minute(int minute) => UnixNanos.FromSeconds(1_735_689_600L + (60L * minute));

    private static Bar Candle(int minute)
    {
        Price price = _instrument.MakePrice(100m);
        return new Bar(_candleSeries, price, price, price, price, _instrument.MakeQuantity(100m), Minute(minute), Minute(minute));
    }
}
