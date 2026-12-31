using System.Globalization;
using System.Text;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.TradingRuntime;
using Bytex.Documents.Catalog;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;
using VolRegimeBrake.Nodes;

namespace VolRegimeBrake.Nodes.Tests;

public sealed class VolRegimeBrakeNodeTests
{
    private static readonly Venue Binance = new("BINANCE");
    private static readonly MarketKey BtcUsdtKey = new(new Symbol("BTCUSDT"), Binance);

    private static CurrencyPair CreateInstrument() => new(new InstrumentSpec
    {
        Id = BtcUsdtKey,
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Spot,
        QuoteCurrency = Currencies.USDT,
        BaseCurrency = Currencies.BTC,
        PricePrecision = 2,
        SizePrecision = 5,
        PriceIncrement = new Price(0.01m, 2),
        SizeIncrement = new Quantity(0.00001m, 5),
        MinQuantity = new Quantity(0.00001m, 5),
        MakerFee = 0m,
        TakerFee = 0m,
    });

    private static CandleSeries CreateHourlySeries(Instrument instrument) =>
        new(instrument.Id, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));

    private static NodeCatalog CreateCatalog() => NodeCatalogComposer.Compose([new VolRegimeBrakePlugin()]);

    private static Bar MakeBar(Instrument instrument, CandleSeries series, int hourOffset, decimal open, decimal high, decimal low, decimal close)
    {
        UnixNanos ts = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero).AddHours(hourOffset));
        return new Bar(
            series,
            instrument.MakePrice(open),
            instrument.MakePrice(high),
            instrument.MakePrice(low),
            instrument.MakePrice(close),
            instrument.MakeQuantity(100m),
            ts,
            ts);
    }

    private static (BacktestResult Result, DocumentStrategy Strategy) RunDocument(
        StrategyDocument document,
        IReadOnlyList<Bar> bars,
        decimal startingUsdt = 100_000m,
        IDictionary<string, byte[]>? savedState = null)
    {
        Instrument instrument = CreateInstrument();
        using BacktestEngine engine = new(new BacktestEngineConfig
        {
            RunId = savedState is null ? "vrb-test" : "vrb-restart",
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
            Venue = Binance,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(startingUsdt, Currencies.USDT)],
            FillSizing = FillSizing.WholeFills,
        });
        engine.AddData(bars.Cast<IData>());

        DocumentStrategy strategy = new(
            new DocumentStrategyConfig
            {
                Document = document,
                StrategyId = new StrategyId("VolRegimeBrake-Test"),
                WarmupBars = 0,
            },
            CreateCatalog());
        engine.AddStrategy(strategy);
        if (savedState is not null)
        {
            engine.TradingRuntime.Cache.SaveRuntimeModuleState(strategy.RuntimeModuleId, savedState);
        }

        engine.Run();
        return (engine.GetResult(), strategy);
    }

    [Fact]
    public void Compression_node_computes_exact_true_range_ratio_and_gates_compression()
    {
        StrategyDocument doc = DocumentJson.Deserialize("""
            {
              "schemaVersion": "2.0",
              "id": "test-compression",
              "name": "Test Compression",
              "requires": [ { "prefix": "vrb", "package": "VolRegimeBrake.Nodes", "minVersion": "1.0" } ],
              "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/BINANCE/BTCUSDT" } ],
              "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "hour", "priceType": "last", "source": "provider" } ],
              "nodes": [
                { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
                { "id": "comp", "type": "vrb.compression", "params": { "shortPeriod": 2, "lookback": 4, "maxRatio": "0.80" } },
                { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.1" }, "onlyWhenFlat": true } }
              ],
              "edges": [
                { "from": "bars:bars", "to": "comp:bars" },
                { "from": "comp:compressed", "to": "buy:trigger" }
              ]
            }
            """);

        Instrument instrument = CreateInstrument();
        CandleSeries series = CreateHourlySeries(instrument);

        // 4 bars: first two have 10% TR/close, last two compress to 5% TR/close.
        // Long avg = (10 + 10 + 5 + 5) / 4 = 7.5%, short avg = (5 + 5) / 2 = 5.0%, ratio = 5 / 7.5 = 2/3.
        Bar[] bars =
        [
            MakeBar(instrument, series, 1, 100m, 105m, 95m, 100m),
            MakeBar(instrument, series, 2, 100m, 105m, 95m, 100m),
            MakeBar(instrument, series, 3, 100m, 102.5m, 97.5m, 100m),
            MakeBar(instrument, series, 4, 100m, 102.5m, 97.5m, 100m),
        ];

        // After 3 bars (before lookback=4 fills), node must not be ready, compressed, or place orders.
        (BacktestResult rWarm, DocumentStrategy warming) = RunDocument(doc, bars[..3]);
        Assert.Equal(false, warming.LastValues["comp:ready"]);
        Assert.Equal(false, warming.LastValues["comp:compressed"]);
        Assert.Empty(rWarm.Fills);

        // On bar 4, exact fixed-point ratios hold and the compression gate triggers the entry fill.
        (BacktestResult rReady, DocumentStrategy ready) = RunDocument(doc, bars);
        Assert.Equal(true, ready.LastValues["comp:ready"]);
        Assert.Equal(true, ready.LastValues["comp:compressed"]);
        Assert.Equal(5.0m, Assert.IsType<decimal>(ready.LastValues["comp:shortVolPct"]));
        Assert.Equal(7.5m, Assert.IsType<decimal>(ready.LastValues["comp:longVolPct"]));
        Assert.Equal(2m / 3m, Assert.IsType<decimal>(ready.LastValues["comp:ratio"]));
        Assert.Single(rReady.Fills);
    }

    [Fact]
    public void Compression_node_handles_flat_zero_volatility_bars_without_dividing_by_zero()
    {
        StrategyDocument doc = DocumentJson.Deserialize("""
            {
              "schemaVersion": "2.0",
              "id": "test-compression-flat",
              "name": "Test Compression Flat",
              "requires": [ { "prefix": "vrb", "package": "VolRegimeBrake.Nodes", "minVersion": "1.0" } ],
              "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/BINANCE/BTCUSDT" } ],
              "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "hour", "priceType": "last", "source": "provider" } ],
              "nodes": [
                { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
                { "id": "comp", "type": "vrb.compression", "params": { "shortPeriod": 2, "lookback": 4, "maxRatio": "0.80" } },
                { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.1" }, "onlyWhenFlat": true } }
              ],
              "edges": [
                { "from": "bars:bars", "to": "comp:bars" },
                { "from": "comp:compressed", "to": "buy:trigger" }
              ]
            }
            """);

        Instrument instrument = CreateInstrument();
        CandleSeries series = CreateHourlySeries(instrument);
        Bar[] flatBars =
        [
            MakeBar(instrument, series, 1, 100m, 100m, 100m, 100m),
            MakeBar(instrument, series, 2, 100m, 100m, 100m, 100m),
            MakeBar(instrument, series, 3, 100m, 100m, 100m, 100m),
            MakeBar(instrument, series, 4, 100m, 100m, 100m, 100m),
        ];

        (BacktestResult result, DocumentStrategy strategy) = RunDocument(doc, flatBars);
        Assert.Equal(true, strategy.LastValues["comp:ready"]);
        Assert.Equal(0m, Assert.IsType<decimal>(strategy.LastValues["comp:shortVolPct"]));
        Assert.Equal(0m, Assert.IsType<decimal>(strategy.LastValues["comp:longVolPct"]));
        Assert.Equal(1m, Assert.IsType<decimal>(strategy.LastValues["comp:ratio"]));
        Assert.Equal(false, strategy.LastValues["comp:compressed"]);
        Assert.Empty(result.Fills);
    }

    [Fact]
    public void Drawdown_brake_resets_consecutive_loss_counter_after_a_winner_and_reanchors_episode_peak()
    {
        // Part A: Loss -> Winner -> Loss with maxConsecutiveLosses = 2 must NOT trip.
        StrategyDocument winResetDoc = CreateBrakeTestDocument(
            episodeDrawdownPct: "20.0",
            hardStopDrawdownPct: "40.0",
            maxConsecutiveLosses: 2,
            cooldownBars: 3,
            tradeSize: "1");

        Instrument instrument = CreateInstrument();
        CandleSeries series = CreateHourlySeries(instrument);
        Bar[] lossWinLoss =
        [
            MakeBar(instrument, series, 1, 990m, 995m, 985m, 990m),
            MakeBar(instrument, series, 2, 1005m, 1015m, 1000m, 1010m), // entry #1 @ 1010
            MakeBar(instrument, series, 3, 1000m, 1000m, 940m, 950m),   // stop #1 (-50.50, loss streak = 1)
            MakeBar(instrument, series, 4, 1005m, 1015m, 1000m, 1010m), // entry #2 @ 1010 (target @ 1212)
            MakeBar(instrument, series, 5, 1010m, 1250m, 1005m, 990m),  // target #2 (+202, loss streak resets to 0!)
            MakeBar(instrument, series, 6, 1005m, 1015m, 1000m, 1010m), // entry #3 @ 1010
            MakeBar(instrument, series, 7, 1000m, 1000m, 940m, 950m),   // stop #3 (-50.50, loss streak = 1)
        ];

        (BacktestResult rA, DocumentStrategy sA) = RunDocument(winResetDoc, lossWinLoss);
        Assert.Equal(3, rA.Trades.ClosedPositions);
        Assert.Equal(true, sA.LastValues["brake:allowed"]);
        Assert.Equal(0m, Assert.IsType<decimal>(sA.LastValues["brake:trips"]));
        Assert.Equal(1m, Assert.IsType<decimal>(sA.LastValues["brake:consecutiveLosses"]));

        // Part B: Episode drawdown trips cooldown independently of consecutive losses, then re-anchors so
        // it does NOT permanently deadlock once cooldown expires.
        StrategyDocument episodeDoc = CreateBrakeTestDocument(
            episodeDrawdownPct: "2.0",
            hardStopDrawdownPct: "20.0",
            maxConsecutiveLosses: 10,
            cooldownBars: 2,
            tradeSize: "50");

        Bar[] episodeBars =
        [
            MakeBar(instrument, series, 1, 990m, 995m, 985m, 990m),
            MakeBar(instrument, series, 2, 1005m, 1010m, 1000m, 1010m), // entry @ 1010 -> 50 BTC
            MakeBar(instrument, series, 3, 1000m, 1000m, 940m, 950m),   // stop @ 959.50 -> -2525 USDT (2.525% >= 2.0% -> trips 2-bar cooldown)
            MakeBar(instrument, series, 4, 990m, 995m, 985m, 990m),     // cooldown bar 1 (barsLeft = 1)
            MakeBar(instrument, series, 5, 990m, 995m, 985m, 990m),     // cooldown bar 2 (barsLeft = 0 -> re-enabled!)
            MakeBar(instrument, series, 6, 1005m, 1010m, 1000m, 1010m), // must allow fresh entry #2 without deadlocking!
        ];

        (BacktestResult rB, DocumentStrategy sB) = RunDocument(episodeDoc, episodeBars);
        Assert.Equal(1m, Assert.IsType<decimal>(sB.LastValues["brake:trips"]));
        Assert.Equal(true, sB.LastValues["brake:allowed"]);
        Assert.Equal(0m, Assert.IsType<decimal>(sB.LastValues["brake:barsLeft"]));
        Assert.Equal(2, rB.Trades.TotalPositions);
    }

    private static StrategyDocument CreateBrakeTestDocument(
        string episodeDrawdownPct = "10.0",
        string hardStopDrawdownPct = "25.0",
        int maxConsecutiveLosses = 2,
        int cooldownBars = 3,
        string tradeSize = "1") =>
        DocumentJson.Deserialize(string.Format(
            CultureInfo.InvariantCulture,
            """
            {{
              "schemaVersion": "2.0",
              "id": "test-brake",
              "name": "Test Brake",
              "requires": [ {{ "prefix": "vrb", "package": "VolRegimeBrake.Nodes", "minVersion": "1.0" }} ],
              "instruments": [ {{ "ref": "primary", "marketKey": "bx-market:v2/BINANCE/BTCUSDT" }} ],
              "candleSeriesDefinitions": [ {{ "ref": "main", "instrument": "primary", "step": 1, "aggregation": "hour", "priceType": "last", "source": "provider" }} ],
              "nodes": [
                {{ "id": "bars", "type": "data.bars", "params": {{ "candleSeries": "main" }} }},
                {{
                  "id": "brake",
                  "type": "vrb.drawdownBrake",
                  "params": {{
                    "episodeDrawdownPct": "{0}",
                    "hardStopDrawdownPct": "{1}",
                    "maxConsecutiveLosses": {2},
                    "cooldownBars": {3},
                    "referenceCapital": 100000
                  }}
                }},
                {{ "id": "isEntryBar", "type": "cond.compare", "params": {{ "op": "gt", "value": "1000" }} }},
                {{ "id": "gate", "type": "cond.all" }},
                {{
                  "id": "buy",
                  "type": "act.order",
                  "params": {{
                    "side": "buy",
                    "orderType": "market",
                    "sizing": {{ "mode": "fixed", "value": "{4}" }},
                    "onlyWhenFlat": true
                  }}
                }},
                {{
                  "id": "protect",
                  "type": "risk.exit",
                  "params": {{
                    "stop": {{ "anchor": "percent", "offset": {{ "value": "5" }} }},
                    "target": {{ "unit": "percent", "value": "20" }},
                    "trail": {{ "enabled": false }},
                    "timeStopBars": 0
                  }}
                }}
              ],
              "edges": [
                {{ "from": "bars:close", "to": "isEntryBar:a" }},
                {{ "from": "isEntryBar:out", "to": "gate:a" }},
                {{ "from": "brake:allowed", "to": "gate:b" }},
                {{ "from": "gate:out", "to": "buy:trigger" }},
                {{ "from": "buy:position", "to": "protect:position" }}
              ],
              "repeat": {{ "enabled": true }}
            }}
            """,
            episodeDrawdownPct,
            hardStopDrawdownPct,
            maxConsecutiveLosses,
            cooldownBars,
            tradeSize));

    [Fact]
    public void Drawdown_brake_trips_on_consecutive_losses_and_survives_full_engine_restart_mid_cooldown()
    {
        StrategyDocument doc = CreateBrakeTestDocument(
            episodeDrawdownPct: "20.0",
            hardStopDrawdownPct: "40.0",
            maxConsecutiveLosses: 2,
            cooldownBars: 3,
            tradeSize: "1");

        Instrument instrument = CreateInstrument();
        CandleSeries series = CreateHourlySeries(instrument);

        // Bar 1: close=990 (below 1000 -> prime rising edge).
        // Bar 2: close=1010 -> entry #1 (buy 1 @ 1010, stop @ 959.50).
        // Bar 3: low=940, close=950 -> stop #1 fills (-50.50 USDT, loss #1).
        // Bar 4: close=1010 -> entry #2 (buy 1 @ 1010, stop @ 959.50).
        // Bar 5: low=940, close=950 -> stop #2 fills (-50.50 USDT, loss #2 -> trips 3-bar cooldown!).
        // Bar 6: close=1010 -> 1st cooldown bar (2 bars left, entry blocked!).
        Bar[] phase1 =
        [
            MakeBar(instrument, series, 1, 990m, 995m, 985m, 990m),
            MakeBar(instrument, series, 2, 1005m, 1015m, 1000m, 1010m),
            MakeBar(instrument, series, 3, 1000m, 1000m, 940m, 950m),
            MakeBar(instrument, series, 4, 1005m, 1015m, 1000m, 1010m),
            MakeBar(instrument, series, 5, 1000m, 1000m, 940m, 950m),
            MakeBar(instrument, series, 6, 1005m, 1015m, 1000m, 1010m),
        ];

        (BacktestResult r1, DocumentStrategy before) = RunDocument(doc, phase1);
        Assert.Equal(2, r1.Trades.ClosedPositions);
        Assert.Contains(before.Decisions, d => d.Kind == "brake" && d.NodeId == "brake" && d.Message.Contains("2 consecutive losing trades", StringComparison.Ordinal));
        Assert.Equal(false, before.LastValues["brake:allowed"]);
        Assert.Equal(2m, Assert.IsType<decimal>(before.LastValues["brake:barsLeft"]));
        Assert.Equal(1m, Assert.IsType<decimal>(before.LastValues["brake:trips"]));

        IDictionary<string, byte[]> saved = before.Save();

        // Restart mid-cooldown with fresh engine (Frame.Index resets to 0!):
        // Replay bar 6 (must NOT decrement barsLeft below 2!), then bar 7 (barsLeft=1, blocked),
        // then bar 8 (barsLeft=0 -> cooldown expired, entries re-enabled!), then bar 9 triggers new entry.
        Bar[] phase2 =
        [
            MakeBar(instrument, series, 6, 1005m, 1015m, 1000m, 1010m),
            MakeBar(instrument, series, 7, 990m, 995m, 985m, 990m),
            MakeBar(instrument, series, 8, 990m, 995m, 985m, 990m),
            MakeBar(instrument, series, 9, 1005m, 1015m, 1000m, 1010m),
        ];

        // First verify replay + bar 7 alone keeps entries blocked (0 orders placed).
        (BacktestResult rMid, DocumentStrategy mid) = RunDocument(doc, phase2[..2], savedState: saved);
        Assert.Empty(rMid.Fills);
        Assert.Equal(false, mid.LastValues["brake:allowed"]);
        Assert.Equal(1m, Assert.IsType<decimal>(mid.LastValues["brake:barsLeft"]));

        // Full phase 2 expires cooldown on bar 8 and places entry #3 on bar 9.
        (BacktestResult r2, DocumentStrategy after) = RunDocument(doc, phase2, savedState: saved);
        Assert.Contains(after.Decisions, d => d.Kind == "brake" && d.NodeId == "brake" && d.Message.Contains("cooldown expired", StringComparison.Ordinal));
        Assert.Equal(true, after.LastValues["brake:allowed"]);
        Assert.Equal(0m, Assert.IsType<decimal>(after.LastValues["brake:barsLeft"]));
        Assert.Single(r2.Fills);
    }

    [Fact]
    public void Drawdown_brake_engages_hard_stop_and_uses_actual_venue_balance_even_after_restart()
    {
        // Account holds 50,000 USDT while referenceCapital is 100,000 USDT.
        // Buying 49 BTC @ 1010 (49,490 notional -> stopped at 959.50 -> -2,474.50 USDT) is 4.95% of actual 50,000 USDT
        // (would only be 2.47% if it wrongly latched referenceCapital=100,000).
        // With hardStopDrawdownPct=4.5%, only the real venue balance triggers the hard stop!
        StrategyDocument doc = CreateBrakeTestDocument(
            episodeDrawdownPct: "20.0",
            hardStopDrawdownPct: "4.5",
            maxConsecutiveLosses: 10,
            cooldownBars: 2,
            tradeSize: "49");

        Instrument instrument = CreateInstrument();
        CandleSeries series = CreateHourlySeries(instrument);

        Bar[] phase1 =
        [
            MakeBar(instrument, series, 1, 990m, 995m, 985m, 990m),
            MakeBar(instrument, series, 2, 1005m, 1010m, 1000m, 1010m),
            MakeBar(instrument, series, 3, 1000m, 1000m, 940m, 950m),
        ];

        (BacktestResult r1, DocumentStrategy before) = RunDocument(doc, phase1, startingUsdt: 50_000m);
        Assert.Equal(1, r1.Trades.ClosedPositions);
        Assert.Contains(before.Decisions, d => d.Kind == "brake" && d.Message.Contains("hard drawdown stop engaged", StringComparison.Ordinal));
        Assert.Equal(false, before.LastValues["brake:allowed"]);
        Assert.True(Assert.IsType<decimal>(before.LastValues["brake:drawdownPct"]) >= 4.5m);

        IDictionary<string, byte[]> saved = before.Save();

        // After restart across 6 subsequent breakout bars, hard stop stays latched with 0 fills.
        Bar[] phase2 =
        [
            MakeBar(instrument, series, 4, 990m, 995m, 985m, 990m),
            MakeBar(instrument, series, 5, 1010m, 1015m, 1005m, 1010m),
            MakeBar(instrument, series, 6, 990m, 995m, 985m, 990m),
            MakeBar(instrument, series, 7, 1010m, 1015m, 1005m, 1010m),
            MakeBar(instrument, series, 8, 990m, 995m, 985m, 990m),
            MakeBar(instrument, series, 9, 1010m, 1015m, 1005m, 1010m),
        ];

        (BacktestResult r2, DocumentStrategy after) = RunDocument(doc, phase2, startingUsdt: 47_500m, savedState: saved);
        Assert.Empty(r2.Fills);
        Assert.Equal(false, after.LastValues["brake:allowed"]);
        Assert.Equal(true, after.LastValues["brake:inCooldown"]);
    }

    [Fact]
    public void Drawdown_brake_emits_and_persists_invariantly_under_comma_decimal_culture()
    {
        StrategyDocument doc = CreateBrakeTestDocument(
            episodeDrawdownPct: "2.0",
            hardStopDrawdownPct: "15.0",
            maxConsecutiveLosses: 10,
            cooldownBars: 4,
            tradeSize: "50");

        Instrument instrument = CreateInstrument();
        CandleSeries series = CreateHourlySeries(instrument);
        Bar[] bars =
        [
            MakeBar(instrument, series, 1, 990m, 995m, 985m, 990m),
            MakeBar(instrument, series, 2, 1005m, 1010m, 1000m, 1010m),
            MakeBar(instrument, series, 3, 1000m, 1000m, 940m, 950m),
        ];

        CultureInfo previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo comma = (CultureInfo)CultureInfo.InvariantCulture.Clone();
            comma.NumberFormat.NumberDecimalSeparator = ",";
            CultureInfo.CurrentCulture = comma;

            Assert.Equal("2,5", 2.5m.ToString(CultureInfo.CurrentCulture));

            (_, DocumentStrategy strategy) = RunDocument(doc, bars, startingUsdt: 100_000m);

            StrategyEvent brakeEvent = Assert.Single(strategy.Decisions, d => d.Kind == "brake" && d.NodeId == "brake");
            Assert.Contains(".", brakeEvent.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(",", brakeEvent.Message, StringComparison.Ordinal);
            Assert.Contains(".", brakeEvent.Values["drawdownPct"], StringComparison.Ordinal);
            Assert.DoesNotContain(",", brakeEvent.Values["drawdownPct"], StringComparison.Ordinal);

            IDictionary<string, byte[]> saved = strategy.Save();
            string stateJson = Encoding.UTF8.GetString(saved["document"]);
            Assert.Contains("2525", stateJson, StringComparison.Ordinal);
            Assert.DoesNotContain("2,5", stateJson, StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void Strategy_document_requires_vrb_plugin_and_validates_with_zero_warnings_when_loaded()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "strategy.json")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        string strategyPath = Path.Combine(dir!.FullName, "strategy.json");

        StrategyDocument document = DocumentJson.Deserialize(File.ReadAllText(strategyPath));

        ValidationReport withoutPlugin = new DocumentValidator(NodeCatalog.Default).Validate(document);
        Assert.False(withoutPlugin.IsValid);
        Assert.Contains(withoutPlugin.Blocks, b => b.Code == Codes.NodeProviderMissing
            && b.Message.Contains("VolRegimeBrake.Nodes (vrb) 1.0 or later", StringComparison.Ordinal));

        ValidationReport withPlugin = new DocumentValidator(CreateCatalog()).Validate(document);
        Assert.True(withPlugin.IsValid, string.Join("; ", withPlugin.Findings.Select(f => $"{f.Level}:{f.Code}:{f.Message}")));
        Assert.Empty(withPlugin.Warnings);
    }
}
