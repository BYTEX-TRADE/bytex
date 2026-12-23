using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.TradingRuntime;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Xunit;

namespace Bytex.Documents.Tests;

public sealed class CrossNodeStateTests
{
    private const string Document = """
        {
          "schemaVersion": "2.0",
          "id": "cross-state-test",
          "name": "Cross state across restart",
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "level", "type": "level.pinned", "params": { "price": "100" } },
            { "id": "cross", "type": "cond.cross", "params": { "direction": "above", "confirm": "barClose" } },
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": 0.01 } } }
          ],
          "edges": [
            { "from": "bars:close", "to": "cross:value" },
            { "from": "level:price", "to": "cross:reference" },
            { "from": "cross:out", "to": "buy:trigger" }
          ]
        }
        """;

    private static DocumentStrategy RunBars(StrategyDocument doc, IDictionary<string, byte[]>? state, params decimal[] closes)
    {
        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries series = Fixtures.MinuteBars(instrument);
        using BacktestEngine engine = new(new BacktestEngineConfig
        {
            RunId = "cross-restart",
            TradingRuntime = new TradingRuntimeConfig
            {
                Environment = TradingEnvironment.Backtest,
                LoadState = state is not null,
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
        UnixNanos t0 = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero));
        List<IData> bars = [];
        for (int i = 0; i < closes.Length; i++)
        {
            UnixNanos ts = t0.AddNanos((i + 1) * UnixNanos.NanosPerMinute);
            Price px = instrument.MakePrice(closes[i]);
            bars.Add(new Bar(series, px, px, px, px, instrument.MakeQuantity(1m), ts, ts));
        }

        engine.AddData(bars);
        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = doc, StrategyId = new StrategyId("Doc-001") });
        engine.AddStrategy(strategy);
        if (state is not null)
        {
            engine.TradingRuntime.Cache.SaveRuntimeModuleState(strategy.RuntimeModuleId, state);
        }

        engine.Run();
        return strategy;
    }

    [Fact]
    public void CrossNode_detects_crossing_across_restart_boundary()
    {
        StrategyDocument document = DocumentJson.Deserialize(Document);
        DocumentStrategy before = RunBars(document, null, 95m);
        Assert.Equal(false, before.LastValues["cross:out"]);
        Assert.Equal(false, before.LastValues["cross:above"]);

        DocumentStrategy restarted = RunBars(document, before.Save(), 105m);
        Assert.Equal(true, restarted.LastValues["cross:out"]);
        Assert.Equal(true, restarted.LastValues["cross:above"]);
    }
}
