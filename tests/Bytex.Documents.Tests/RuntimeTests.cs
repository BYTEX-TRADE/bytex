using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.Trading;
using Bytex.Core.TradingRuntime;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Xunit;

namespace Bytex.Documents.Tests;

public sealed class RuntimeTests
{
    [Fact]
    public void Ema_cross_document_trades_and_is_deterministic()
    {
        StrategyDocument doc = Fixtures.Example("ema-cross");
        (BacktestResult first, DocumentStrategy strategy) = Fixtures.RunBacktest(doc);
        (BacktestResult second, _) = Fixtures.RunBacktest(doc);

        Assert.True(first.TotalOrders > 5, $"expected trades, got {first.TotalOrders} orders");
        Assert.True(first.TotalPositions > 2, $"expected positions, got {first.TotalPositions}");
        Assert.Equal(Fixtures.Fingerprint(first), Fixtures.Fingerprint(second));
        Assert.Contains(strategy.Decisions, d => d.Kind == "order");
        Assert.Contains(strategy.Decisions, d => d.Kind == "condition");
    }

    [Fact]
    public void Breakout_retest_places_protective_orders_and_is_deterministic()
    {
        StrategyDocument doc = Fixtures.Example("breakout-retest");
        (BacktestResult first, DocumentStrategy strategy) = Fixtures.RunBacktest(doc, bars: 4000);
        (BacktestResult second, _) = Fixtures.RunBacktest(doc, bars: 4000);

        Assert.True(first.TotalOrders > 0, "expected at least one entry");
        Assert.Contains(strategy.Decisions, d => d.Kind == "exit" && d.Message.StartsWith("protecting", StringComparison.Ordinal));
        Assert.Contains(strategy.Decisions, d => d.Kind == "transition");
        Assert.Equal(Fixtures.Fingerprint(first), Fixtures.Fingerprint(second));
    }

    [Fact]
    public void Parameter_overrides_change_the_outcome()
    {
        StrategyDocument doc = Fixtures.Example("ema-cross");
        (BacktestResult baseline, _) = Fixtures.RunBacktest(doc);
        (BacktestResult tweaked, _) = Fixtures.RunBacktest(doc, overrides: new Dictionary<string, decimal>(StringComparer.Ordinal) { ["fast"] = 5m, ["slow"] = 60m });

        Assert.NotEqual(Fixtures.Fingerprint(baseline), Fixtures.Fingerprint(tweaked));
    }

    [Fact]
    public void Fired_once_document_stops_after_the_first_position_closes()
    {
        StrategyDocument doc = Fixtures.Example("ema-cross") with { Repeat = new RepeatSettings { Enabled = false } };
        (BacktestResult result, DocumentStrategy strategy) = Fixtures.RunBacktest(doc);

        Assert.Equal("finished", strategy.StopReason);
        Assert.Equal(1, result.TotalPositions);
    }

    [Fact]
    public void Provider_creates_a_strategy_from_a_definition()
    {
        PluginRegistry registry = new();
        registry.AddPlugin(new DocumentsPlugin());
        string json = DocumentJson.Serialize(Fixtures.Example("ema-cross"));
        StrategyDefinition definition = new(DocumentStrategyProvider.ProviderId, "EMA cross", System.Text.Json.JsonDocument.Parse(json).RootElement.Clone(), new StrategyConfig { StrategyId = new StrategyId("Ema-777") });

        Strategy strategy = registry.CreateStrategy(definition);

        DocumentStrategy document = Assert.IsType<DocumentStrategy>(strategy);
        Assert.Equal("Ema-777", document.StrategyId.Value);
        Assert.Equal("EMA cross", document.Document.Name);
    }

    [Fact]
    public void Runtime_state_round_trips()
    {
        StrategyDocument doc = Fixtures.Example("breakout-retest");
        (_, DocumentStrategy strategy) = Fixtures.RunBacktest(doc, bars: 1500);
        IDictionary<string, byte[]> state = strategy.Save();
        Assert.True(state.ContainsKey("document"));
        string text = System.Text.Encoding.UTF8.GetString(state["document"]);
        Assert.Contains("\"index\":", text, StringComparison.Ordinal);
        Assert.Contains("\"phase\":", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Session_swing_and_prevBar_nodes_preserve_accumulated_state_across_restart()
    {
        const string Json = """
            {
              "schemaVersion": "2.0",
              "id": "stateful-levels",
              "name": "Stateful level nodes",
              "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
              "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
              "nodes": [
                { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
                { "id": "sess", "type": "level.session", "params": { "boundary": "00:00" } },
                { "id": "swing", "type": "level.swing", "params": { "strength": 1 } },
                { "id": "prev", "type": "level.prevBar", "params": { "back": 2 } },
                { "id": "gate", "type": "cond.compare", "params": { "op": "gt", "value": "999999" } },
                { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.01" }, "onlyWhenFlat": true } }
              ],
              "edges": [
                { "from": "bars:bars", "to": "sess:bars" },
                { "from": "bars:bars", "to": "swing:bars" },
                { "from": "bars:bars", "to": "prev:bars" },
                { "from": "bars:close", "to": "gate:a" },
                { "from": "gate:out", "to": "buy:trigger" }
              ]
            }
            """;

        StrategyDocument doc = DocumentJson.Deserialize(Json);
        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries series = Fixtures.MinuteBars(instrument);
        UnixNanos start = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));
        Bar MakeBar(int minute, decimal o, decimal h, decimal l, decimal c)
        {
            UnixNanos ts = start.AddNanos(minute * series.Spec.IntervalNanos);
            return new Bar(series, instrument.MakePrice(o), instrument.MakePrice(h), instrument.MakePrice(l), instrument.MakePrice(c), instrument.MakeQuantity(1m), ts, ts);
        }

        // Pre-restart bars on 2025-01-01:
        // bar 1: open=100, high=105, low=95, close=101
        // bar 2: open=101, high=120, low=99, close=115 (pivot high 120 confirmed by bar 3)
        // bar 3: open=115, high=116, low=90, close=102 (pivot low 90 confirmed by bar 4 after restart)
        List<Bar> beforeRestart =
        [
            MakeBar(1, 100m, 105m, 95m, 101m),
            MakeBar(2, 101m, 120m, 99m, 115m),
            MakeBar(3, 115m, 116m, 90m, 102m),
        ];

        DocumentStrategy RunBatch(IEnumerable<Bar> batch, IDictionary<string, byte[]>? saved)
        {
            using BacktestEngine engine = new(new BacktestEngineConfig
            {
                RunId = saved is null ? "levels-1" : "levels-2",
                TradingRuntime = new TradingRuntimeConfig
                {
                    Environment = TradingEnvironment.Backtest,
                    LoadState = saved is not null,
                    SaveState = false,
                },
            });
            engine.AddInstrument(instrument);
            engine.AddVenue(new SimulatedVenueConfig { Venue = Fixtures.Sim, AccountType = AccountType.Cash, StartingBalances = [new Money(100_000m, Currencies.USDT)] });
            engine.AddData(batch.Cast<IData>());
            DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = doc, StrategyId = new StrategyId("Doc-001") });
            engine.AddStrategy(strategy);
            if (saved is not null)
            {
                engine.TradingRuntime.Cache.SaveRuntimeModuleState(strategy.RuntimeModuleId, saved);
            }

            engine.Run();
            return strategy;
        }

        DocumentStrategy first = RunBatch(beforeRestart, null);
        IDictionary<string, byte[]> state = first.Save();

        // Single bar after restart in the same UTC session:
        // bar 4: open=103, high=108, low=101, close=106
        DocumentStrategy resumed = RunBatch([MakeBar(4, 103m, 108m, 101m, 106m)], state);

        // SessionNode keeps day's open=100, high=120, low=90, barsInSession=4, sessionStart=false.
        Assert.Equal(100m, (decimal)resumed.LastValues["sess:open"]!);
        Assert.Equal(120m, (decimal)resumed.LastValues["sess:high"]!);
        Assert.Equal(90m, (decimal)resumed.LastValues["sess:low"]!);
        Assert.Equal(4m, (decimal)resumed.LastValues["sess:barsInSession"]!);
        Assert.Equal(false, resumed.LastValues["sess:sessionStart"]);

        // SwingNode keeps confirmed swing high=120 and detects pivot low=90 using restored window.
        Assert.Equal(120m, (decimal)resumed.LastValues["swing:high"]!);
        Assert.Equal(90m, (decimal)resumed.LastValues["swing:low"]!);
        Assert.Equal(true, resumed.LastValues["swing:newLow"]);

        // PrevBarNode (back=2) immediately reads bar 2 (close=115) on the first post-restart bar.
        Assert.Equal(true, resumed.LastValues["prev:ready"]);
        Assert.Equal(115m, (decimal)resumed.LastValues["prev:close"]!);
    }
}
