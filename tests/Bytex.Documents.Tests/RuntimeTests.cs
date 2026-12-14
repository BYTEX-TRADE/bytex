using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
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

    private const string TwoPhaseLatchDocument = """
    {
      "schemaVersion": "2.0",
      "name": "Two-phase latch",
      "instruments": [{ "ref": "btc", "marketKey": "bx-market:v2/SIM/BTCUSDT" }],
      "candleSeriesDefinitions": [{ "ref": "m1", "instrument": "btc", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" }],
      "nodes": [
        { "id": "bars", "type": "data.bars", "params": { "candleSeries": "m1" } },
        { "id": "high", "type": "cond.compare", "params": { "op": "gt", "value": 150 } },
        { "id": "latch", "type": "flow.latch", "params": { "resetOnPhaseEntry": true } },
        { "id": "never", "type": "cond.compare", "params": { "op": "lt", "value": 0 } },
        { "id": "entry", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": 0.01 } } }
      ],
      "edges": [
        { "from": "bars:close", "to": "high:a" },
        { "from": "high:out", "to": "latch:set" },
        { "from": "bars:close", "to": "never:a" },
        { "from": "never:out", "to": "entry:trigger" }
      ],
      "phases": [
        { "id": "wait", "initial": true, "nodes": [] },
        { "id": "active", "nodes": ["latch", "entry"] }
      ],
      "transitions": [
        { "from": "wait", "to": "active", "on": "high:out" }
      ]
    }
    """;

    private static Bar MakeBar(Instrument instrument, CandleSeries series, int minute, decimal close)
    {
        UnixNanos ts = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 1, 0, minute, 0, TimeSpan.Zero));
        Price px = instrument.MakePrice(close);
        return new Bar(series, px, px, px, px, instrument.MakeQuantity(10m), ts, ts);
    }

    [Fact]
    public void Reloading_state_before_restarting_a_stopped_document_strategy_preserves_phase_and_node_state()
    {
        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries series = Fixtures.MinuteBars(instrument);
        StrategyDocument doc = DocumentJson.Deserialize(TwoPhaseLatchDocument);

        using BacktestEngine engine = new(new BacktestEngineConfig
        {
            RunId = "stop-restart",
            TradingRuntime = new TradingRuntimeConfig { Environment = TradingEnvironment.Backtest, LoadState = true, SaveState = true },
        });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(100_000m, Currencies.USDT)],
        });
        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = doc, StrategyId = new StrategyId("Doc-Reload-001") });
        engine.AddStrategy(strategy);

        // Bar 1: close=200 > 150 triggers transition wait -> active; Bar 2: close=200 sets latch in active; Bar 3: close=100 keeps latch on.
        engine.AddData(
        [
            MakeBar(instrument, series, 1, 200m),
            MakeBar(instrument, series, 2, 200m),
            MakeBar(instrument, series, 3, 100m),
        ]);
        engine.Run();

        Assert.Equal("active", strategy.CurrentPhase);
        Assert.Equal(3, strategy.BarIndex);
        Assert.Equal(true, strategy.LastValues["latch:out"]);

        // Second run on the same runtime: TradingRuntime.Start() calls Load() then Start() on the stopped strategy.
        engine.AddData([MakeBar(instrument, series, 4, 100m)]);
        engine.Run();

        Assert.Equal("active", strategy.CurrentPhase);
        Assert.Equal(4, strategy.BarIndex);
        Assert.Equal(true, strategy.LastValues["latch:out"]);
    }

    [Fact]
    public void Reset_clears_stale_plan_and_pending_state_so_reload_and_clean_restart_both_work()
    {
        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries series = Fixtures.MinuteBars(instrument);
        StrategyDocument doc = DocumentJson.Deserialize(TwoPhaseLatchDocument);

        using BacktestEngine engine = new(new BacktestEngineConfig
        {
            RunId = "reset-reload",
            TradingRuntime = new TradingRuntimeConfig { Environment = TradingEnvironment.Backtest, LoadState = false, SaveState = false },
        });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(100_000m, Currencies.USDT)],
        });
        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = doc, StrategyId = new StrategyId("Doc-Reset-001") });
        engine.AddStrategy(strategy);

        engine.AddData(
        [
            MakeBar(instrument, series, 1, 200m),
            MakeBar(instrument, series, 2, 200m),
        ]);
        engine.Run();
        IDictionary<string, byte[]> saved = strategy.Save();
        Assert.Equal("active", strategy.CurrentPhase);

        // Reset, then Load -> Start: must restore into the freshly compiled plan.
        strategy.Reset();
        engine.TradingRuntime.Cache.SaveRuntimeModuleState(strategy.RuntimeModuleId, saved);
        strategy.Load();
        strategy.Start();

        Assert.Equal("active", strategy.CurrentPhase);
        Assert.Equal(2, strategy.BarIndex);

        // Stop, Load (buffers pending state), then Reset -> Start without Load: Reset must clear pending state.
        strategy.Stop();
        strategy.Load();
        strategy.Reset();
        strategy.Start();

        Assert.Equal("wait", strategy.CurrentPhase);
        Assert.Equal(0, strategy.BarIndex);
        strategy.Stop();
    }

    [Fact]
    public void Reset_clears_leverage_check_so_subsequent_run_revalidates_venue_leverage()
    {
        CryptoPerpetual perp = new(new InstrumentSpec
        {
            Id = MarketKey.Parse("bx-market:v2/SIM/BTCUSDT-PERP"),
            AssetClass = AssetClass.Crypto,
            InstrumentClass = InstrumentClass.Swap,
            QuoteCurrency = Currencies.USDT,
            BaseCurrency = Currencies.BTC,
            SettlementCurrency = Currencies.USDT,
            PricePrecision = 2,
            SizePrecision = 6,
            PriceIncrement = new Price(0.01m, 2),
            SizeIncrement = new Quantity(0.000001m, 6),
            MinQuantity = new Quantity(0.00001m, 6),
            MarginInit = 0.05m,
            MarginMaint = 0.025m,
            MakerFee = 0.0002m,
            TakerFee = 0.0005m,
        });
        CandleSeries series = Fixtures.MinuteBars(perp);
        StrategyDocument doc = DocumentJson.Deserialize(TwoPhaseLatchDocument.Replace("bx-market:v2/SIM/BTCUSDT", "bx-market:v2/SIM/BTCUSDT-PERP", StringComparison.Ordinal)) with
        {
            Account = new AccountSettings { Leverage = 10m },
        };

        using BacktestEngine engine = new(new BacktestEngineConfig
        {
            RunId = "leverage-reset",
            TradingRuntime = new TradingRuntimeConfig { Environment = TradingEnvironment.Backtest, LoadState = false, SaveState = false },
        });
        engine.AddInstrument(perp);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Margin,
            DefaultLeverage = 10m,
            StartingBalances = [new Money(100_000m, Currencies.USDT)],
        });
        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = doc, StrategyId = new StrategyId("Doc-Lev-001") });
        engine.AddStrategy(strategy);

        engine.AddData([MakeBar(perp, series, 1, 100m)]);
        engine.Run();
        Assert.False(strategy.IsFaulted);

        // Reset strategy and lower granted leverage on the venue account below required 10x.
        strategy.Reset();
        MarginAccount account = Assert.IsType<MarginAccount>(engine.Cache.AccountForVenue(Fixtures.Sim));
        account.SetLeverage(perp.Id, 2m);

        engine.AddData([MakeBar(perp, series, 2, 100m)]);
        engine.Run();

        Assert.True(strategy.IsFaulted);
    }
}
