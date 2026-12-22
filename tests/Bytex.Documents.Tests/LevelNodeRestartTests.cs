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

public sealed class LevelNodeRestartTests
{
    private static StrategyDocument RangeAndChannelDocument(int lookback = 5) => DocumentJson.Deserialize($$"""
    {
      "schemaVersion": "2.0",
      "id": "range-channel-restart",
      "name": "Range and channel restart",
      "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
      "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
      "nodes": [
        { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
        { "id": "range", "type": "level.range", "params": { "lookback": {{lookback}}, "excludeCurrent": true } },
        { "id": "channel", "type": "level.channel", "params": { "lookback": {{lookback}}, "k": 2 } },
        { "id": "cond", "type": "cond.compare", "params": { "op": "gt" } },
        { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.01" }, "onlyWhenFlat": true } }
      ],
      "edges": [
        { "from": "bars:bars", "to": "range:bars" },
        { "from": "bars:bars", "to": "channel:bars" },
        { "from": "bars:close", "to": "cond:a" },
        { "from": "range:high", "to": "cond:b" },
        { "from": "cond:out", "to": "buy:trigger" }
      ]
    }
    """);

    private static DocumentStrategy RunBars(StrategyDocument document, IReadOnlyList<Bar> bars, IDictionary<string, byte[]>? savedState = null)
    {
        Instrument instrument = Fixtures.BtcUsdt();
        using BacktestEngine engine = new(new BacktestEngineConfig
        {
            RunId = savedState is null ? "run" : "restart",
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
        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = document, StrategyId = new StrategyId("Doc-001") });
        engine.AddStrategy(strategy);
        if (savedState is not null)
        {
            engine.TradingRuntime.Cache.SaveRuntimeModuleState(strategy.RuntimeModuleId, savedState);
        }

        engine.Run();
        return strategy;
    }

    [Fact]
    public void Range_and_channel_histories_survive_restart_unchanged()
    {
        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries candleSeries = Fixtures.MinuteBars(instrument);
        IReadOnlyList<Bar> allBars = Fixtures.RandomWalkBars(instrument, candleSeries, 10);
        StrategyDocument doc = RangeAndChannelDocument(lookback: 5);

        DocumentStrategy uninterrupted = RunBars(doc, allBars);

        DocumentStrategy beforeRestart = RunBars(doc, allBars.Take(6).ToList());
        IDictionary<string, byte[]> saved = beforeRestart.Save();
        DocumentStrategy afterRestart = RunBars(doc, allBars.Skip(6).ToList(), saved);

        Assert.Equal(true, uninterrupted.LastValues["range:ready"]);
        Assert.Equal(true, afterRestart.LastValues["range:ready"]);
        Assert.Equal(uninterrupted.LastValues["range:high"], afterRestart.LastValues["range:high"]);
        Assert.Equal(uninterrupted.LastValues["range:low"], afterRestart.LastValues["range:low"]);
        Assert.Equal(uninterrupted.LastValues["range:mid"], afterRestart.LastValues["range:mid"]);
        Assert.Equal(uninterrupted.LastValues["range:width"], afterRestart.LastValues["range:width"]);

        Assert.Equal(true, uninterrupted.LastValues["channel:ready"]);
        Assert.Equal(true, afterRestart.LastValues["channel:ready"]);
        Assert.Equal(uninterrupted.LastValues["channel:mid"], afterRestart.LastValues["channel:mid"]);
        Assert.Equal(uninterrupted.LastValues["channel:upper"], afterRestart.LastValues["channel:upper"]);
        Assert.Equal(uninterrupted.LastValues["channel:lower"], afterRestart.LastValues["channel:lower"]);
        Assert.Equal(uninterrupted.LastValues["channel:slope"], afterRestart.LastValues["channel:slope"]);
    }
}
