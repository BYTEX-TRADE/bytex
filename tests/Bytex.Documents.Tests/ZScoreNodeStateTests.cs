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

// Why: ind.zscore buffers values in Evaluate() rather than OnBar(), so warmup during a restored restart skips it.
// Without IStatefulNode, ZScoreNode loses its window on restart and outputs ready=false.
public sealed class ZScoreNodeStateTests
{
    private const string Document = """
        {
          "schemaVersion": "2.0",
          "id": "zscore-state-test",
          "name": "ZScore state",
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
          "parameters": [],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "z", "type": "ind.zscore", "params": { "period": 4 } },
            { "id": "cond", "type": "cond.compare", "params": { "op": "gt", "value": 0 } },
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": 0.01 } } }
          ],
          "edges": [
            { "from": "bars:close", "to": "z:value" },
            { "from": "z:value", "to": "cond:a" },
            { "from": "cond:out", "to": "buy:trigger" }
          ],
          "repeat": { "enabled": true }
        }
        """;

    private static DocumentStrategy RunSegment(StrategyDocument doc, IEnumerable<Bar> bars, IDictionary<string, byte[]>? savedState = null)
    {
        Instrument instrument = Fixtures.BtcUsdt();
        using BacktestEngine engine = new(new BacktestEngineConfig
        {
            RunId = "zscore-state",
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
        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = doc, StrategyId = new StrategyId("Doc-ZScore") });
        engine.AddStrategy(strategy);
        if (savedState is not null)
        {
            engine.TradingRuntime.Cache.SaveRuntimeModuleState(strategy.RuntimeModuleId, savedState);
        }

        engine.Run();
        return strategy;
    }

    [Fact]
    public void ZScore_node_preserves_window_across_save_and_load_restart()
    {
        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries series = Fixtures.MinuteBars(instrument);
        IReadOnlyList<Bar> bars = Fixtures.RandomWalkBars(instrument, series, 6);
        StrategyDocument doc = DocumentJson.Deserialize(Document);

        DocumentStrategy first = RunSegment(doc, bars.Take(4));
        Assert.Equal("true", first.LastFrame!.Values["z:ready"]);
        IDictionary<string, byte[]> saved = first.Save();

        DocumentStrategy resumed = RunSegment(doc, bars.Skip(4).Take(1), saved);
        Assert.Equal("true", resumed.LastFrame!.Values["z:ready"]);
        Assert.True(resumed.LastFrame.Values.ContainsKey("z:value"));
    }
}
