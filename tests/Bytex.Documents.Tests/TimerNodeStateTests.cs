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

// Why: flow.timer fires every N bars using an internal bar counter (_count). Without IStatefulNode, restarting a node
// resets _count to zero and shifts every subsequent pulse cadence instead of continuing from the saved count.
public sealed class TimerNodeStateTests
{
    private const string Document = """
        {
          "schemaVersion": "2.0",
          "id": "timer-state-test",
          "name": "Timer state",
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
          "parameters": [],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "timer", "type": "flow.timer", "params": { "everyBars": 4, "fireImmediately": false } },
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": 0.01 } } }
          ],
          "edges": [
            { "from": "timer:tick", "to": "buy:trigger" }
          ],
          "repeat": { "enabled": true }
        }
        """;

    private static DocumentStrategy RunSegment(StrategyDocument doc, IEnumerable<Bar> bars, IDictionary<string, byte[]>? savedState = null)
    {
        Instrument instrument = Fixtures.BtcUsdt();
        using BacktestEngine engine = new(new BacktestEngineConfig
        {
            RunId = "timer-state",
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
        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = doc, StrategyId = new StrategyId("Doc-Timer") });
        engine.AddStrategy(strategy);
        if (savedState is not null)
        {
            engine.TradingRuntime.Cache.SaveRuntimeModuleState(strategy.RuntimeModuleId, savedState);
        }

        engine.Run();
        return strategy;
    }

    [Fact]
    public void Timer_node_preserves_bar_count_across_save_and_load_restart()
    {
        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries series = Fixtures.MinuteBars(instrument);
        IReadOnlyList<Bar> bars = Fixtures.RandomWalkBars(instrument, series, 6);
        StrategyDocument doc = DocumentJson.Deserialize(Document);

        // First run sees 3 bars (count becomes 3; fires when pre-eval count == 4, so bar 4 is tick=false, bar 5 is tick=true).
        DocumentStrategy first = RunSegment(doc, bars.Take(3));
        Assert.Equal("3", first.LastFrame!.Values["timer:count"]);
        Assert.Equal("false", first.LastFrame.Values["timer:tick"]);
        IDictionary<string, byte[]> saved = first.Save();

        // Resumed run sees bar 4 then bar 5: count starts at 3 -> bar 4 sets count=4 (tick=false), bar 5 fires tick=true (count=5).
        DocumentStrategy resumed = RunSegment(doc, bars.Skip(3).Take(2), saved);
        Assert.Equal("true", resumed.LastFrame!.Values["timer:tick"]);
        Assert.Equal("5", resumed.LastFrame.Values["timer:count"]);
    }
}
