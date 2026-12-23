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

// Why: cond.pattern.divergence buffers _price and _osc in Evaluate() rather than OnBar(). Without IStatefulNode,
// restarting a strategy clears both histories and misses an immediate divergence signal on the next bar.
public sealed class DivergenceNodeStateTests
{
    private const string Document = """
        {
          "schemaVersion": "2.0",
          "id": "divergence-state-test",
          "name": "Divergence state",
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
          "parameters": [],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "div", "type": "cond.pattern.divergence", "params": { "lookback": 3, "type": "bullish" } },
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": 0.01 } } }
          ],
          "edges": [
            { "from": "bars:close", "to": "div:price" },
            { "from": "bars:low", "to": "div:oscillator" },
            { "from": "div:out", "to": "buy:trigger" }
          ],
          "repeat": { "enabled": true }
        }
        """;

    private static Bar MakeBar(Instrument instrument, CandleSeries series, int index, decimal close, decimal oscProxyLow)
    {
        UnixNanos ts = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 1, 0, index, 0, TimeSpan.Zero));
        return new Bar(
            series,
            instrument.MakePrice(close),
            instrument.MakePrice(close),
            instrument.MakePrice(oscProxyLow),
            instrument.MakePrice(close),
            instrument.MakeQuantity(1m),
            ts,
            ts);
    }

    private static DocumentStrategy RunSegment(StrategyDocument doc, IEnumerable<Bar> bars, IDictionary<string, byte[]>? savedState = null)
    {
        Instrument instrument = Fixtures.BtcUsdt();
        using BacktestEngine engine = new(new BacktestEngineConfig
        {
            RunId = "divergence-state",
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
        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = doc, StrategyId = new StrategyId("Doc-Div") });
        engine.AddStrategy(strategy);
        if (savedState is not null)
        {
            engine.TradingRuntime.Cache.SaveRuntimeModuleState(strategy.RuntimeModuleId, savedState);
        }

        engine.Run();
        return strategy;
    }

    [Fact]
    public void Divergence_node_preserves_price_and_oscillator_histories_across_restart()
    {
        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries series = Fixtures.MinuteBars(instrument);
        List<Bar> bars =
        [
            MakeBar(instrument, series, 1, 110m, 20m),
            MakeBar(instrument, series, 2, 105m, 15m),
            MakeBar(instrument, series, 3, 100m, 10m),
            MakeBar(instrument, series, 4, 95m, 15m),
        ];
        StrategyDocument doc = DocumentJson.Deserialize(Document);

        DocumentStrategy first = RunSegment(doc, bars.Take(3));
        Assert.Equal("false", first.LastFrame!.Values["div:out"]);
        IDictionary<string, byte[]> saved = first.Save();

        DocumentStrategy resumed = RunSegment(doc, bars.Skip(3).Take(1), saved);
        Assert.Equal("true", resumed.LastFrame!.Values["div:out"]);
    }
}
