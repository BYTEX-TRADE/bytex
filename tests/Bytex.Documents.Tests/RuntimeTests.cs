using Bytex.Backtest;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Plugins;
using Bytex.Core.Trading;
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
    public void Active_cooldown_survives_a_strategy_restart()
    {
        const string Doc = """
            {
              "schemaVersion": "2.0",
              "id": "cooldown-restart",
              "name": "Cooldown survives restart",
              "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
              "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
              "nodes": [
                { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
                { "id": "shouldBuy", "type": "cond.compare", "params": { "op": "lt", "value": 52000 } },
                { "id": "shouldClose", "type": "cond.compare", "params": { "op": "gt", "value": 55000 } },
                { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.05" }, "onlyWhenFlat": true } },
                { "id": "closer", "type": "act.close" },
                { "id": "cooldown", "type": "risk.cooldown", "params": { "bars": 12, "afterAnyClose": true } }
              ],
              "edges": [
                { "from": "bars:close", "to": "shouldBuy:a" },
                { "from": "bars:close", "to": "shouldClose:a" },
                { "from": "shouldBuy:out", "to": "buy:trigger" },
                { "from": "shouldClose:out", "to": "closer:trigger" }
              ],
              "repeat": { "enabled": true }
            }
            """;

        StrategyDocument document = DocumentJson.Deserialize(Doc);
        Bytex.Core.Model.Instruments.Instrument instrument = Fixtures.BtcUsdt();
        Bytex.Core.Model.Data.CandleSeries series = Fixtures.MinuteBars(instrument);
        Bytex.Core.Model.Primitives.UnixNanos t0 = Bytex.Core.Model.Primitives.UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));
        long step = series.Spec.IntervalNanos;
        Bytex.Core.Model.Data.Bar MakeBar(int i, decimal px)
        {
            Bytex.Core.Model.Primitives.UnixNanos ts = t0.AddNanos(step * i);
            Bytex.Core.Model.Primitives.Price p = instrument.MakePrice(px);
            return new Bytex.Core.Model.Data.Bar(series, p, p, p, p, instrument.MakeQuantity(1m), ts, ts);
        }

        IDictionary<string, byte[]> saved;
        using (Bytex.Backtest.BacktestEngine engine = new(new Bytex.Backtest.BacktestEngineConfig { RunId = "cooldown-1" }))
        {
            engine.AddInstrument(instrument);
            engine.AddVenue(new Bytex.Backtest.SimulatedVenueConfig
            {
                Venue = Fixtures.Sim,
                AccountType = Bytex.Core.Model.AccountType.Cash,
                StartingBalances = [new Bytex.Core.Model.Primitives.Money(1_000_000m, Bytex.Core.Model.Primitives.Currencies.USDT), new Bytex.Core.Model.Primitives.Money(10m, Bytex.Core.Model.Primitives.Currencies.BTC)],
            });
            engine.AddData(new Bytex.Core.Model.Data.IData[] { MakeBar(1, 50_000m), MakeBar(2, 50_000m), MakeBar(3, 60_000m), MakeBar(4, 60_000m) });
            DocumentStrategy s1 = new(new DocumentStrategyConfig { Document = document, StrategyId = new StrategyId("Doc-001") });
            engine.AddStrategy(s1);
            engine.Run();
            Assert.Equal(11m, s1.LastValues["cooldown:barsLeft"]);
            Assert.Equal(false, s1.LastValues["cooldown:ok"]);
            saved = s1.Save();
        }

        DocumentStrategy restarted = Fixtures.RunWithSavedState(document, saved, bars: 1);

        Assert.Equal(10m, restarted.LastValues["cooldown:barsLeft"]);
        Assert.Equal(false, restarted.LastValues["cooldown:ok"]);
    }
}
