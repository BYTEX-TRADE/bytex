using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;
using Xunit;

namespace Bytex.Documents.Tests;

// Why: flow.delay emits "N bars after each true input". A node is not evaluated while its phase is inactive, so a pulse
// that came due in the meantime waited in the queue and went out on the first bar the phase was active again - any
// number of bars late, and here as a market order on a signal long gone. A pulse arrives on its bar or not at all.
public sealed class DelayNodeTests
{
    private const int EntryBar = 5;

    // The signal is the first close above 50,050 and the entry is due three bars after it. A close above 50,300 leaves
    // the phase the delay belongs to and a close below 49,700 comes back to it.
    private const string Document = """
        {
          "schemaVersion": "2.0",
          "id": "delayed-entry",
          "name": "Enter three bars after the signal",
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "start", "type": "cond.compare", "params": { "op": "gt", "value": "50050" } },
            { "id": "signal", "type": "cond.once" },
            { "id": "high", "type": "cond.compare", "params": { "op": "gt", "value": "50300" } },
            { "id": "low", "type": "cond.compare", "params": { "op": "lt", "value": "49700" } },
            { "id": "later", "type": "flow.delay", "params": { "bars": 3 } },
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.1" } } }
          ],
          "edges": [
            { "from": "bars:close", "to": "start:a" },
            { "from": "start:out", "to": "signal:in" },
            { "from": "bars:close", "to": "high:a" },
            { "from": "bars:close", "to": "low:a" },
            { "from": "signal:out", "to": "later:in" },
            { "from": "later:out", "to": "buy:trigger" }
          ],
          "phases": [
            { "id": "watch", "name": "Watching", "nodes": [ "later" ], "initial": true },
            { "id": "rest", "name": "Standing aside", "nodes": [] }
          ],
          "transitions": [
            { "from": "watch", "to": "rest", "on": "high:out" },
            { "from": "rest", "to": "watch", "on": "low:out" }
          ]
        }
        """;

    /// <summary>The bars, counted from zero, on whose close the document bought.</summary>
    private static IReadOnlyList<int> Entries(params decimal[] closes)
    {
        StrategyDocument document = DocumentJson.Deserialize(Document);
        ValidationReport report = new DocumentValidator().Validate(document);
        Assert.True(report.IsValid, string.Join("; ", report.Findings.Select(f => f.Code + " " + f.Message)));

        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries series = Fixtures.MinuteBars(instrument);
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "delayed-entry" });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(100_000m, Currencies.USDT)],
        });
        engine.AddData(closes.Select((close, i) =>
        {
            UnixNanos time = UnixNanos.FromSeconds(60L * i);
            return (IData)new Bar(series, instrument.MakePrice(close), instrument.MakePrice(close), instrument.MakePrice(close),
                instrument.MakePrice(close), instrument.MakeQuantity(100m), time, time);
        }));
        engine.AddStrategy(new DocumentStrategy(new DocumentStrategyConfig { Document = document, StrategyId = new StrategyId("Doc-001") }));
        engine.Run();
        return [.. engine.GetResult().Fills.Select(f => (int)(f.EventTime.Value / (60L * UnixNanos.NanosPerSecond)))];
    }

    [Fact]
    public void A_pulse_that_came_due_while_its_phase_was_inactive_does_not_fire_when_the_phase_returns()
    {
        // Signal on bar 2, due on bar 5. The phase is away from bar 3 to bar 8.
        Assert.Empty(Entries(50_000m, 50_000m, 50_100m, 50_400m, 50_400m, 50_400m, 50_400m, 50_400m, 49_600m, 49_600m, 49_600m, 49_600m));
    }

    [Fact]
    public void A_pulse_still_to_come_when_its_phase_returns_fires_on_its_own_bar()
    {
        // The phase is away on bar 3 only and is back for the bar the pulse is due on.
        Assert.Equal([EntryBar], Entries(50_000m, 50_000m, 50_100m, 50_400m, 49_600m, 49_600m, 49_600m, 49_600m));
    }

    [Fact]
    public void A_pulse_whose_phase_stays_active_fires_on_its_own_bar()
    {
        Assert.Equal([EntryBar], Entries(50_000m, 50_000m, 50_100m, 50_100m, 50_100m, 50_100m, 50_100m, 50_100m));
    }
}
