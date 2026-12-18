using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;

namespace Bytex.Documents.Tests;

// Why: cond.cross remembers which side of the reference the value was on the last time it was evaluated. A node in a
// phase is not evaluated while that phase is inactive, so on the first bar after the phase is entered again it compared
// the value with what it had seen before the phase was left - any number of bars earlier - and reported a crossing on a
// bar where the value had not crossed anything.
public sealed class CrossPhaseTests
{
    private const long Minute = 60_000_000_000L;

    private static readonly UnixNanos _start = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));

    // The cross watches the close against a pinned 100 in the "watch" phase. The bar volume moves the phase: above 50
    // leaves for "away", below 5 comes back, so the price path and the phase path are written independently.
    private static StrategyDocument Document() => DocumentJson.Deserialize("""
        {
          "schemaVersion": "2.0",
          "id": "cross-phase",
          "name": "Cross in a phase",
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute" } ],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "level", "type": "level.pinned", "params": { "price": "100" } },
            { "id": "leave", "type": "cond.compare", "params": { "op": "gt", "value": "50" } },
            { "id": "back", "type": "cond.compare", "params": { "op": "lt", "value": "5" } },
            { "id": "cross", "type": "cond.cross", "params": { "direction": "above" } },
            { "id": "entry", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.01" }, "onlyWhenFlat": false } }
          ],
          "edges": [
            { "from": "bars:volume", "to": "leave:a" },
            { "from": "bars:volume", "to": "back:a" },
            { "from": "bars:close", "to": "cross:value" },
            { "from": "level:price", "to": "cross:reference" },
            { "from": "cross:out", "to": "entry:trigger" }
          ],
          "phases": [
            { "id": "watch", "nodes": [ "cross" ], "initial": true },
            { "id": "away", "nodes": [] }
          ],
          "transitions": [
            { "from": "watch", "to": "away", "on": "leave:out" },
            { "from": "away", "to": "watch", "on": "back:out" }
          ]
        }
        """);

    private static Bar Bar(Instrument instrument, CandleSeries series, int minute, decimal close, decimal volume)
    {
        UnixNanos ts = _start.AddNanos(minute * Minute);
        Price price = instrument.MakePrice(close);
        return new Bar(series, price, price, price, price, instrument.MakeQuantity(volume), ts, ts);
    }

    [Fact]
    public void A_cross_does_not_fire_on_entering_its_phase_when_the_value_did_not_cross_on_that_bar()
    {
        StrategyDocument document = Document();
        ValidationReport report = new DocumentValidator().Validate(document);
        Assert.True(report.IsValid, string.Join("; ", report.Findings.Select(f => f.Code + " " + f.Message)));

        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries series = Fixtures.MinuteBars(instrument);
        IData[] bars =
        [
            Bar(instrument, series, 1, 90m, 10m),   // watch: below the reference
            Bar(instrument, series, 2, 90m, 100m),  // watch: still below; the volume leaves for "away"
            Bar(instrument, series, 3, 150m, 10m),  // away: the close goes above while nobody watches
            Bar(instrument, series, 4, 150m, 1m),   // away: still above; the volume comes back to "watch"
            Bar(instrument, series, 5, 150m, 10m),  // watch: 150 after 150 - no crossing on this bar
            Bar(instrument, series, 6, 150m, 10m),  // watch: still above
            Bar(instrument, series, 7, 90m, 10m),   // watch: back below
            Bar(instrument, series, 8, 150m, 10m),  // watch: a real crossing, 90 to 150
        ];

        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "cross-phase" });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(1_000_000m, Currencies.USDT), new Money(10m, Currencies.BTC)],
        });
        engine.AddData(bars);
        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = document, StrategyId = new StrategyId("Doc-001") });
        engine.AddStrategy(strategy);
        engine.Run();

        // The phase path happened as written: watch, away on bar 2, watch again on bar 4.
        Assert.Contains(strategy.Decisions, d => d.Kind == "transition" && d.Message.Contains("watch → away", StringComparison.Ordinal));
        Assert.Contains(strategy.Decisions, d => d.Kind == "transition" && d.Message.Contains("away → watch", StringComparison.Ordinal));

        // Only bar 8 goes from below the reference to above it while the node is watching.
        long[] fired = strategy.Decisions
            .Where(d => d.Kind == "condition" && d.NodeId == "cross")
            .Select(d => (d.EventTime.Value - _start.Value) / Minute)
            .ToArray();
        Assert.Equal([8L], fired);
    }
}
