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

// Why: cond.time.session in its "open" phase is "true for the first bars of the session, counting from the start". The
// node counted only the bars it was evaluated on, and a node in an inactive phase is skipped - so a strategy that buys in
// the opening bars bought again at noon, as soon as the position it had opened in the morning was closed.
public sealed class SessionOpenPhaseTests
{
    private const string Document = """
        {
          "schemaVersion": "2.0",
          "id": "session-open-phase",
          "name": "Buys in the first three bars of the session",
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
          "parameters": [],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "opening", "type": "cond.time.session", "params": { "start": "08:00", "end": "16:00", "phase": "open", "bars": 3 } },
            { "id": "below", "type": "cond.compare", "params": { "op": "lt", "value": "100" } },
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.1" }, "onlyWhenFlat": true } },
            { "id": "closer", "type": "act.close" }
          ],
          "edges": [
            { "from": "bars:close", "to": "below:a" },
            { "from": "opening:out", "to": "buy:trigger" },
            { "from": "below:out", "to": "closer:trigger" }
          ],
          "phases": [
            { "id": "entry", "name": "Entry", "nodes": [ "opening" ], "initial": true },
            { "id": "manage", "name": "In position", "nodes": [] }
          ],
          "transitions": [
            { "from": "entry", "to": "manage", "on": "buy:filled" },
            { "from": "manage", "to": "entry", "on": "closer:done" }
          ],
          "repeat": { "enabled": true }
        }
        """;

    private static readonly DateTimeOffset _midnight = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);

    // The one close below 100 ends the position at this hour, and the next purchase belongs to the next session's open:
    // at 10:00 the node had seen this session start, at 34:00 it was inactive when the second session started.
    [Theory]
    [InlineData(10, 32)]
    [InlineData(34, 56)]
    public void The_opening_bars_are_not_still_to_come_when_the_phase_is_entered_later_in_the_session(int exitHour, int nextOpenHour)
    {
        StrategyDocument document = DocumentJson.Deserialize(Document);
        Assert.True(new DocumentValidator().Validate(document).IsValid);
        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries series = Fixtures.MinuteBars(instrument);
        List<Bar> bars = [.. Enumerable.Range(1, 60 * 60).Select(minute =>
        {
            Price p = instrument.MakePrice(minute == exitHour * 60 ? 99m : 101m);
            UnixNanos ts = UnixNanos.FromDateTimeOffset(_midnight.AddMinutes(minute));
            return new Bar(series, p, p, p, p, instrument.MakeQuantity(10m), ts, ts);
        })];

        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "session-open-phase" });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(1_000_000m, Currencies.USDT)],
        });
        engine.AddData(bars.Cast<IData>());
        engine.AddStrategy(new DocumentStrategy(new DocumentStrategyConfig { Document = document, StrategyId = new StrategyId("Open-001") }));
        engine.Run();

        Assert.Equal([_midnight.AddHours(8), _midnight.AddHours(nextOpenHour)], engine.GetResult().Positions.Select(p => p.TsOpened.ToDateTimeOffset()));
    }
}
