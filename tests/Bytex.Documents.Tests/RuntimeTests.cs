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
    public void Bracket_node_ignores_new_trigger_while_previous_entry_order_is_still_working()
    {
        const string Doc = """
            {
              "schemaVersion": "2.0",
              "id": "bracket-working-guard",
              "name": "Do not submit duplicate bracket while entry is working",
              "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
              "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
              "nodes": [
                { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
                { "id": "clock", "type": "flow.timer", "params": { "everyBars": 2, "fireImmediately": true } },
                { "id": "entryPx", "type": "level.pinned", "params": { "price": "90" } },
                { "id": "stopPx", "type": "level.pinned", "params": { "price": "85" } },
                { "id": "targetPx", "type": "level.pinned", "params": { "price": "110" } },
                { "id": "bracket", "type": "act.bracket", "params": { "side": "buy", "sizing": { "mode": "fixed", "value": "0.05" }, "onlyWhenFlat": true } }
              ],
              "edges": [
                { "from": "clock:tick", "to": "bracket:trigger" },
                { "from": "entryPx:price", "to": "bracket:entry" },
                { "from": "stopPx:price", "to": "bracket:stop" },
                { "from": "targetPx:price", "to": "bracket:target" }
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

        // Price stays at 100 so bar 1's limit buy at 90 stays resting (_entry.IsWorking == true, portfolio still flat).
        // Bar 3's second timer tick must be skipped rather than submitting a second duplicate bracket.
        using Bytex.Backtest.BacktestEngine engine = new(new Bytex.Backtest.BacktestEngineConfig { RunId = "bracket-working" });
        engine.AddInstrument(instrument);
        engine.AddVenue(new Bytex.Backtest.SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = Bytex.Core.Model.AccountType.Cash,
            LatencyModel = Bytex.Backtest.LatencyModel.Uniform(TimeSpan.FromSeconds(150)),
            StartingBalances = [new Bytex.Core.Model.Primitives.Money(1_000_000m, Bytex.Core.Model.Primitives.Currencies.USDT)],
        });
        engine.AddData(new Bytex.Core.Model.Data.IData[] { MakeBar(1, 100m), MakeBar(2, 100m), MakeBar(3, 100m), MakeBar(4, 100m) });
        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = document, StrategyId = new StrategyId("Doc-001") });
        engine.AddStrategy(strategy);
        engine.Run();

        Assert.Equal(3, engine.GetResult().TotalOrders);
        Assert.Contains(strategy.Decisions, d => d.Kind == "skip" && d.Message.Contains("order already working", StringComparison.Ordinal));
    }
}
