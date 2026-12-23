using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.TradingRuntime;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;

namespace Bytex.Documents.Tests;

// Why: cond.time.session in "open" phase tracks _day and _barsSinceStart across bars in a session. Without
// IStatefulNode, restarting mid-session resets _barsSinceStart to zero and keeps the "open" phase active past the
// configured opening bar count.
public sealed class SessionPhaseStateTests
{
    private const string Document = """
        {
          "schemaVersion": "2.0",
          "id": "session-phase-state-test",
          "name": "Session open state",
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
          "parameters": [],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "openPhase", "type": "cond.time.session", "params": { "start": "09:00", "end": "17:00", "phase": "open", "bars": 2 } },
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": 0.01 } } }
          ],
          "edges": [
            { "from": "openPhase:out", "to": "buy:trigger" }
          ],
          "repeat": { "enabled": true }
        }
        """;

    private static List<Bar> SessionBars(Instrument instrument, CandleSeries series, int count)
    {
        List<Bar> bars = new(count);
        UnixNanos ts = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 2, 9, 0, 0, TimeSpan.Zero));
        for (int i = 0; i < count; i++)
        {
            Price p = instrument.MakePrice(50_000m);
            bars.Add(new Bar(series, p, p, p, p, instrument.MakeQuantity(1m), ts, ts));
            ts = ts.AddNanos(series.Spec.IntervalNanos);
        }

        return bars;
    }

    private static DocumentStrategy RunSegment(StrategyDocument doc, IEnumerable<Bar> bars, IDictionary<string, byte[]>? savedState = null)
    {
        Instrument instrument = Fixtures.BtcUsdt();
        using BacktestEngine engine = new(new BacktestEngineConfig
        {
            RunId = "session-state",
            TradingRuntime = new TradingRuntimeConfig
            {
                Environment = TradingEnvironment.Backtest,
                LoadState = savedState is not null,
                SaveState = false,
            },
        });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(1_000_000m, Currencies.USDT), new Money(10m, Currencies.BTC)],
        });
        engine.AddData(bars.Cast<IData>());
        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = doc, StrategyId = new StrategyId("Doc-Session") });
        engine.AddStrategy(strategy);
        if (savedState is not null)
        {
            engine.TradingRuntime.Cache.SaveRuntimeModuleState(strategy.RuntimeModuleId, savedState);
        }

        engine.Run();
        return strategy;
    }

    [Fact]
    public void Session_open_phase_preserves_bar_count_across_save_and_load_restart()
    {
        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries series = Fixtures.MinuteBars(instrument);
        List<Bar> bars = SessionBars(instrument, series, 4);
        StrategyDocument doc = DocumentJson.Deserialize(Document);

        // First 2 bars consume the 2-bar opening window (09:00 and 09:01).
        DocumentStrategy first = RunSegment(doc, bars.Take(2));
        Assert.Equal("true", first.LastFrame!.Values["openPhase:out"]);
        IDictionary<string, byte[]> saved = first.Save();

        // Bar 3 (09:02) after restart is the 3rd bar of the same session, so "open" (bars: 2) must now be false.
        DocumentStrategy resumed = RunSegment(doc, bars.Skip(2).Take(1), saved);
        Assert.Equal("false", resumed.LastFrame!.Values["openPhase:out"]);
    }
}
