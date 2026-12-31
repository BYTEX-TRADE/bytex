using Bytex.Backtest;
using Bytex.Community.CarryNodes;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Catalog;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;
using Xunit;

namespace CarryNodes.Tests;

public sealed class CarryNodesTests
{
    private static readonly Venue Binance = new("BINANCE");
    private static readonly MarketKey PerpKey = MarketKey.Parse("bx-market:v2/BINANCE/BTCUSDT-PERP");
    private static readonly CandleSeries HourlySeries = new(PerpKey, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last), CandleOrigin.Provider);
    private static readonly UnixNanos StartEpoch = UnixNanos.FromMilliseconds(1_719_792_000_000L); // 2024-07-01T00:00:00Z

    private static NodeCatalog Catalog() => NodeCatalogComposer.Compose([new CarryNodesPlugin()]);

    private static CryptoPerpetual Perp() => new(new InstrumentSpec
    {
        Id = PerpKey,
        RawSymbol = new Symbol("BTCUSDT"),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Swap,
        QuoteCurrency = Currencies.USDT,
        BaseCurrency = Currencies.BTC,
        SettlementCurrency = Currencies.USDT,
        PricePrecision = 2,
        SizePrecision = 3,
        PriceIncrement = new Price(0.10m, 2),
        SizeIncrement = new Quantity(0.001m, 3),
        MinQuantity = new Quantity(0.001m, 3),
        MarginInit = 0.05m,
        MarginMaint = 0.005m,
        MaxLeverage = 20m,
        MakerFee = 0.0002m,
        TakerFee = 0.0005m,
    });

    private static string StrategyPath()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "strategy.json")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "strategy.json");
    }

    private static Bar MakeBar(int hourIndex, decimal open, decimal high, decimal low, decimal close, decimal volume = 1_000m)
    {
        UnixNanos ts = UnixNanos.FromMilliseconds(1_719_792_000_000L + (hourIndex + 1L) * 3_600_000L);
        return new Bar(
            HourlySeries,
            new Price(open, 2),
            new Price(high, 2),
            new Price(low, 2),
            new Price(close, 2),
            new Quantity(volume, 3),
            ts,
            ts);
    }

    private static FundingRateUpdate MakeFunding(int hourIndex, decimal rawRate)
    {
        long ms = 1_719_792_000_000L + (hourIndex + 1L) * 3_600_000L;
        UnixNanos ts = UnixNanos.FromMilliseconds(ms);
        UnixNanos next = UnixNanos.FromMilliseconds(ms + 8L * 3_600_000L);
        return new FundingRateUpdate(PerpKey, rawRate, next, ts, ts);
    }

    private static (BacktestResult Result, DocumentStrategy Strategy) RunSynthetic(
        StrategyDocument document,
        IEnumerable<FundingRateUpdate> funding,
        IEnumerable<Bar> bars,
        IDictionary<string, byte[]>? savedState = null,
        decimal startingUsdt = 100_000m,
        bool fundingBeforeBars = true)
    {
        using BacktestEngine engine = new(new BacktestEngineConfig
        {
            RunId = "carry-unit-test",
            TradingRuntime = new Bytex.Core.TradingRuntime.TradingRuntimeConfig
            {
                Environment = TradingEnvironment.Backtest,
                LoadState = savedState is not null,
                SaveState = false,
            },
        });
        engine.AddInstrument(Perp());
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Binance,
            AccountType = AccountType.Margin,
            StartingBalances = [new Money(startingUsdt, Currencies.USDT)],
            DefaultLeverage = 2m,
            BarExecution = BarExecutionMode.OhlcPath,
            RejectStopOrdersAtMarket = true,
        });

        if (fundingBeforeBars)
        {
            engine.AddData(funding.Cast<IData>());
            engine.AddData(bars.Cast<IData>());
        }
        else
        {
            engine.AddData(bars.Cast<IData>());
            engine.AddData(funding.Cast<IData>());
        }

        DocumentStrategy strategy = new(new DocumentStrategyConfig
        {
            Document = document,
            StrategyId = new StrategyId("CarryTest-001"),
        }, Catalog());
        engine.AddStrategy(strategy);
        if (savedState is not null)
        {
            engine.TradingRuntime.Cache.SaveRuntimeModuleState(strategy.RuntimeModuleId, savedState);
        }

        engine.Run();
        return (engine.GetResult(), strategy);
    }

    [Fact]
    public void Strategy_document_requires_carry_plugin_and_validates_with_zero_warnings()
    {
        StrategyDocument doc = DocumentJson.Deserialize(File.ReadAllText(StrategyPath()));

        RequirementDef req = Assert.Single(doc.Requires);
        Assert.Equal("carry", req.Prefix);
        Assert.Equal("Bytex.Community.CarryNodes", req.Package);

        ValidationReport withoutPlugin = new DocumentValidator(NodeCatalog.Default).Validate(doc);
        Assert.False(withoutPlugin.IsValid);
        Assert.Contains(withoutPlugin.Blocks, b => b.Code == Codes.NodeProviderMissing);

        ValidationReport withPlugin = new DocumentValidator(Catalog()).Validate(doc);
        Assert.True(withPlugin.IsValid, string.Join("; ", withPlugin.Findings));
        Assert.Empty(withPlugin.Warnings);
    }

    [Fact]
    public void FundingZScore_deduplicates_8h_settlements_and_uses_raw_cache_rate_with_stddev_floor()
    {
        // Window of 10 unique settlements: first 9 flat at +0.0001m (1.0 bp), 10th spikes to +0.0004m (4.0 bp).
        // Each settlement is repeated across 8 hourly bars; without EventTime deduplication, the window would
        // fill after 10 hourly bars instead of 10 settlements (80 hours).
        StrategyDocument doc = DocumentJson.Deserialize(File.ReadAllText(StrategyPath())) with
        {
            Parameters =
            [
                new ParameterDef { Name = "fundingWindow", Type = "int", Value = "10" },
                new ParameterDef { Name = "shortZ", Type = "decimal", Value = "1.5" },
                new ParameterDef { Name = "longZ", Type = "decimal", Value = "1.5" },
                new ParameterDef { Name = "minShortFunding", Type = "decimal", Value = "0.00008" },
                new ParameterDef { Name = "minLongFunding", Type = "decimal", Value = "-0.00002" },
                new ParameterDef { Name = "rangeLookback", Type = "int", Value = "4" },
                new ParameterDef { Name = "riskPercent", Type = "decimal", Value = "0.4" },
                new ParameterDef { Name = "maxNotional", Type = "decimal", Value = "50000" },
                new ParameterDef { Name = "maxPercentOfBalance", Type = "decimal", Value = "50" },
                new ParameterDef { Name = "targetR", Type = "decimal", Value = "2" },
                new ParameterDef { Name = "timeStopBars", Type = "int", Value = "24" },
                new ParameterDef { Name = "maxDrawdownPct", Type = "decimal", Value = "10" },
                new ParameterDef { Name = "cooldownBars", Type = "int", Value = "12" },
            ],
        };

        // 72 hourly bars cover 9 unique settlements (hours 7, 15, ..., 71) -> must NOT be ready yet.
        List<Bar> bars9 = Enumerable.Range(0, 72).Select(h => MakeBar(h, 60_000m, 60_100m, 59_900m, 60_000m)).ToList();
        List<FundingRateUpdate> fund9 = Enumerable.Range(0, 9).Select(k => MakeFunding(k * 8 + 7, 0.0001m)).ToList();
        (_, DocumentStrategy s9) = RunSynthetic(doc, fund9, bars9);
        Assert.False(Assert.IsType<bool>(s9.LastValues["carryZ:ready"]));

        // Add the 10th unique settlement at hour 79 with +0.0001m (10 identical flat prints):
        // ready becomes true, zScore must be 0 (not NaN/Overflow) thanks to minStdDev floor.
        List<Bar> bars10Flat = [.. bars9, .. Enumerable.Range(72, 8).Select(h => MakeBar(h, 60_000m, 60_100m, 59_900m, 60_000m))];
        List<FundingRateUpdate> fund10Flat = [.. fund9, MakeFunding(79, 0.0001m)];
        (_, DocumentStrategy s10Flat) = RunSynthetic(doc, fund10Flat, bars10Flat);
        Assert.True(Assert.IsType<bool>(s10Flat.LastValues["carryZ:ready"]));
        Assert.Equal(0m, Assert.IsType<decimal>(s10Flat.LastValues["carryZ:zScore"]));
        Assert.Equal(1.0m, Assert.IsType<decimal>(s10Flat.LastValues["carryZ:rateBps"]));
        Assert.False(Assert.IsType<bool>(s10Flat.LastValues["carryZ:crowdedLong"]));

        // Replace 10th settlement with +0.0004m (4.0 bps):
        // mean = (9*0.0001 + 0.0004)/10 = 0.00013, pop stdev = 0.00009 -> z = (0.0004 - 0.00013)/0.00009 = 3.0 exact!
        List<FundingRateUpdate> fund10Spike = [.. fund9, MakeFunding(79, 0.0004m)];
        (_, DocumentStrategy s10Spike) = RunSynthetic(doc, fund10Spike, bars10Flat);
        decimal z = Assert.IsType<decimal>(s10Spike.LastValues["carryZ:zScore"]);
        Assert.True(Math.Abs(z - 3m) < 1e-12m, $"expected z=3.0, got {z}");
        Assert.Equal(4.0m, Assert.IsType<decimal>(s10Spike.LastValues["carryZ:rateBps"]));
        Assert.True(Assert.IsType<bool>(s10Spike.LastValues["carryZ:crowdedLong"]));
        Assert.False(Assert.IsType<bool>(s10Spike.LastValues["carryZ:crowdedShort"]));
    }

    [Fact]
    public void A_position_opened_at_the_settlement_bar_does_not_collect_that_settlements_funding()
    {
        // Regression test for Binance calc_time ms-drift look-ahead bug:
        // When funding settles at T and is ordered before the bar at T, opening a short on bar T
        // must collect ZERO funding at T and only settle at the next funding event T + 8h.
        StrategyDocument doc = DocumentJson.Deserialize(File.ReadAllText(StrategyPath())) with
        {
            Parameters =
            [
                new ParameterDef { Name = "fundingWindow", Type = "int", Value = "10" },
                new ParameterDef { Name = "shortZ", Type = "decimal", Value = "1.5" },
                new ParameterDef { Name = "longZ", Type = "decimal", Value = "1.5" },
                new ParameterDef { Name = "minShortFunding", Type = "decimal", Value = "0.00008" },
                new ParameterDef { Name = "minLongFunding", Type = "decimal", Value = "-0.00002" },
                new ParameterDef { Name = "rangeLookback", Type = "int", Value = "4" },
                new ParameterDef { Name = "riskPercent", Type = "decimal", Value = "0.4" },
                new ParameterDef { Name = "maxNotional", Type = "decimal", Value = "50000" },
                new ParameterDef { Name = "maxPercentOfBalance", Type = "decimal", Value = "50" },
                new ParameterDef { Name = "targetR", Type = "decimal", Value = "4" },
                new ParameterDef { Name = "timeStopBars", Type = "int", Value = "24" },
                new ParameterDef { Name = "maxDrawdownPct", Type = "decimal", Value = "10" },
                new ParameterDef { Name = "cooldownBars", Type = "int", Value = "12" },
            ],
        };

        List<Bar> bars = new();
        List<FundingRateUpdate> funding = new();

        // Hours 0..78: steady range [59900, 60100], 9 normal settlements at +0.0001m.
        for (int h = 0; h < 79; h++)
        {
            bars.Add(MakeBar(h, 60_000m, 60_100m, 59_900m, 60_000m));
        }

        for (int k = 0; k < 9; k++)
        {
            funding.Add(MakeFunding(k * 8 + 7, 0.0001m));
        }

        // Hour 79 (exact settlement timestamp T): funding spikes to +0.0004m AND bar breaks below 59900 -> opens short on bar 79!
        FundingRateUpdate entrySettlement = MakeFunding(79, 0.0004m);
        funding.Add(entrySettlement);
        bars.Add(MakeBar(79, 60_000m, 60_000m, 59_600m, 59_700m));

        // Hours 80..87: price holds below stop (60100) and above target; next settlement arrives at hour 87 (T + 8h).
        for (int h = 80; h <= 87; h++)
        {
            bars.Add(MakeBar(h, 59_700m, 59_850m, 59_550m, 59_700m));
        }

        FundingRateUpdate nextSettlement = MakeFunding(87, 0.0003m);
        funding.Add(nextSettlement);

        (BacktestResult result, _) = RunSynthetic(doc, funding, bars, fundingBeforeBars: true);

        Assert.Equal(1, result.TotalPositions);
        Assert.DoesNotContain(result.Funding, f => f.Timestamp == entrySettlement.EventTime);
        var settled = Assert.Single(result.Funding);
        Assert.Equal(nextSettlement.EventTime, settled.Timestamp);
        Assert.True(settled.Amount > 0m, $"short should collect positive funding at T+8h, got {settled.Amount}");
    }

    [Fact]
    public void Mid_run_Save_and_Load_restart_matches_uninterrupted_node_state()
    {
        StrategyDocument doc = DocumentJson.Deserialize(File.ReadAllText(StrategyPath())) with
        {
            Parameters =
            [
                new ParameterDef { Name = "fundingWindow", Type = "int", Value = "10" },
                new ParameterDef { Name = "shortZ", Type = "decimal", Value = "1.5" },
                new ParameterDef { Name = "longZ", Type = "decimal", Value = "1.5" },
                new ParameterDef { Name = "minShortFunding", Type = "decimal", Value = "0.00008" },
                new ParameterDef { Name = "minLongFunding", Type = "decimal", Value = "-0.00002" },
                new ParameterDef { Name = "rangeLookback", Type = "int", Value = "4" },
                new ParameterDef { Name = "riskPercent", Type = "decimal", Value = "0.4" },
                new ParameterDef { Name = "maxNotional", Type = "decimal", Value = "50000" },
                new ParameterDef { Name = "maxPercentOfBalance", Type = "decimal", Value = "50" },
                new ParameterDef { Name = "targetR", Type = "decimal", Value = "2" },
                new ParameterDef { Name = "timeStopBars", Type = "int", Value = "24" },
                new ParameterDef { Name = "maxDrawdownPct", Type = "decimal", Value = "10" },
                new ParameterDef { Name = "cooldownBars", Type = "int", Value = "12" },
            ],
        };

        // 160 hours = 20 settlements; keep price flat so we isolate pure stateful node equivalence across restart.
        decimal[] rates =
        [
            0.00010m, 0.00008m, 0.00012m, 0.00005m, 0.00009m, 0.00011m, 0.00007m, 0.00010m, 0.00006m, 0.00014m,
            0.00009m, 0.00004m, 0.00015m, 0.00008m, 0.00010m, 0.00012m, -0.00003m, 0.00002m, 0.00007m, 0.00022m,
        ];
        List<Bar> allBars = Enumerable.Range(0, 160).Select(h => MakeBar(h, 60_000m, 60_100m, 59_900m, 60_000m)).ToList();
        List<FundingRateUpdate> allFunding = rates.Select((r, k) => MakeFunding(k * 8 + 7, r)).ToList();

        (_, DocumentStrategy uninterrupted) = RunSynthetic(doc, allFunding, allBars);

        // Split run at hour 96 (12 settlements before restart, 8 after restart).
        (_, DocumentStrategy part1) = RunSynthetic(doc, allFunding.Take(12), allBars.Take(96));
        IDictionary<string, byte[]> saved = part1.Save();

        (_, DocumentStrategy part2) = RunSynthetic(doc, allFunding.Skip(12), allBars.Skip(96), savedState: saved);

        Assert.Equal(uninterrupted.LastValues["carryZ:zScore"], part2.LastValues["carryZ:zScore"]);
        Assert.Equal(uninterrupted.LastValues["carryZ:rateBps"], part2.LastValues["carryZ:rateBps"]);
        Assert.Equal(uninterrupted.LastValues["carryZ:crowdedLong"], part2.LastValues["carryZ:crowdedLong"]);
        Assert.Equal(uninterrupted.LastValues["ddGuard:highWaterMark"], part2.LastValues["ddGuard:highWaterMark"]);
        Assert.Equal(uninterrupted.LastValues["ddGuard:halted"], part2.LastValues["ddGuard:halted"]);
        Assert.Equal(uninterrupted.LastValues["ddGuard:allowEntry"], part2.LastValues["ddGuard:allowEntry"]);
    }

    [Fact]
    public void EquityDrawdownGuard_flattens_on_breach_halts_permanently_and_survives_restart()
    {
        // Tight 0.5% max drawdown on a large fixed-loss trade: breach must flatten, latch halted=true,
        // and stay halted after Save/Load restart even when a fresh crowded signal arrives.
        StrategyDocument doc = DocumentJson.Deserialize(File.ReadAllText(StrategyPath())) with
        {
            Parameters =
            [
                new ParameterDef { Name = "fundingWindow", Type = "int", Value = "10" },
                new ParameterDef { Name = "shortZ", Type = "decimal", Value = "1.5" },
                new ParameterDef { Name = "longZ", Type = "decimal", Value = "1.5" },
                new ParameterDef { Name = "minShortFunding", Type = "decimal", Value = "0.00008" },
                new ParameterDef { Name = "minLongFunding", Type = "decimal", Value = "-0.00002" },
                new ParameterDef { Name = "rangeLookback", Type = "int", Value = "4" },
                new ParameterDef { Name = "riskPercent", Type = "decimal", Value = "2" },
                new ParameterDef { Name = "maxNotional", Type = "decimal", Value = "80000" },
                new ParameterDef { Name = "maxPercentOfBalance", Type = "decimal", Value = "80" },
                new ParameterDef { Name = "targetR", Type = "decimal", Value = "4" },
                new ParameterDef { Name = "timeStopBars", Type = "int", Value = "48" },
                new ParameterDef { Name = "maxDrawdownPct", Type = "decimal", Value = "0.5" },
                new ParameterDef { Name = "cooldownBars", Type = "int", Value = "4" },
            ],
        };

        List<Bar> bars = new();
        List<FundingRateUpdate> funding = new();
        for (int h = 0; h < 79; h++)
        {
            bars.Add(MakeBar(h, 60_000m, 60_200m, 59_800m, 60_000m));
        }

        for (int k = 0; k < 9; k++)
        {
            funding.Add(MakeFunding(k * 8 + 7, 0.0001m));
        }

        // Hour 79: crowded short entry below 59,800 (stop at 60,200).
        funding.Add(MakeFunding(79, 0.0004m));
        bars.Add(MakeBar(79, 59_900m, 59_900m, 59_600m, 59_700m));

        // Hour 80: violent reversal stops out the short for > 0.5% account loss -> trips ddGuard!
        bars.Add(MakeBar(80, 59_700m, 61_500m, 59_700m, 61_400m));
        bars.Add(MakeBar(81, 61_400m, 61_500m, 61_300m, 61_400m));

        (BacktestResult beforeResult, DocumentStrategy before) = RunSynthetic(doc, funding, bars);
        Assert.Equal(1, beforeResult.TotalPositions);
        Assert.True(Assert.IsType<bool>(before.LastValues["ddGuard:halted"]));
        Assert.False(Assert.IsType<bool>(before.LastValues["ddGuard:allowEntry"]));
        Assert.Contains(before.Decisions, d => d.Kind == "ddHalt" && d.NodeId == "ddGuard");

        // Save state and restart into a fresh bar stream with another crowded-long breakout:
        // must remain permanently halted and open ZERO new positions.
        IDictionary<string, byte[]> saved = before.Save();
        List<Bar> afterBars =
        [
            MakeBar(82, 61_400m, 61_500m, 61_300m, 61_400m),
            MakeBar(83, 61_400m, 61_500m, 61_300m, 61_400m),
            MakeBar(84, 61_400m, 61_500m, 61_300m, 61_400m),
            MakeBar(85, 61_400m, 61_500m, 61_300m, 61_400m),
            MakeBar(86, 61_400m, 61_400m, 60_500m, 60_600m),
            MakeBar(87, 60_600m, 60_600m, 60_000m, 60_100m),
        ];
        List<FundingRateUpdate> afterFunding = [MakeFunding(87, 0.0008m)];

        (BacktestResult afterResult, DocumentStrategy after) = RunSynthetic(doc, afterFunding, afterBars, savedState: saved);
        Assert.Equal(0, afterResult.TotalPositions);
        Assert.True(Assert.IsType<bool>(after.LastValues["ddGuard:halted"]));
        Assert.False(Assert.IsType<bool>(after.LastValues["ddGuard:allowEntry"]));
    }

    [Fact]
    public void EquityDrawdownGuard_post_loss_cooldown_counts_unique_bars_across_restart()
    {
        // High drawdown ceiling (20%) so only the 5-bar post-loss cooldown activates after a stop-out.
        StrategyDocument doc = DocumentJson.Deserialize(File.ReadAllText(StrategyPath())) with
        {
            Parameters =
            [
                new ParameterDef { Name = "fundingWindow", Type = "int", Value = "10" },
                new ParameterDef { Name = "shortZ", Type = "decimal", Value = "1.5" },
                new ParameterDef { Name = "longZ", Type = "decimal", Value = "1.5" },
                new ParameterDef { Name = "minShortFunding", Type = "decimal", Value = "0.00008" },
                new ParameterDef { Name = "minLongFunding", Type = "decimal", Value = "-0.00002" },
                new ParameterDef { Name = "rangeLookback", Type = "int", Value = "4" },
                new ParameterDef { Name = "riskPercent", Type = "decimal", Value = "0.4" },
                new ParameterDef { Name = "maxNotional", Type = "decimal", Value = "50000" },
                new ParameterDef { Name = "maxPercentOfBalance", Type = "decimal", Value = "50" },
                new ParameterDef { Name = "targetR", Type = "decimal", Value = "4" },
                new ParameterDef { Name = "timeStopBars", Type = "int", Value = "48" },
                new ParameterDef { Name = "maxDrawdownPct", Type = "decimal", Value = "20" },
                new ParameterDef { Name = "cooldownBars", Type = "int", Value = "5" },
            ],
        };

        List<Bar> bars = new();
        List<FundingRateUpdate> funding = new();
        for (int h = 0; h < 79; h++)
        {
            bars.Add(MakeBar(h, 60_000m, 60_200m, 59_800m, 60_000m));
        }

        for (int k = 0; k < 9; k++)
        {
            funding.Add(MakeFunding(k * 8 + 7, 0.0001m));
        }

        // Hour 79: open short; Hour 80: stopped out at a loss -> cooldown starts at 5 bars; Hour 81: 4 bars left.
        funding.Add(MakeFunding(79, 0.0004m));
        bars.Add(MakeBar(79, 59_900m, 59_900m, 59_600m, 59_700m));
        bars.Add(MakeBar(80, 59_700m, 60_500m, 59_700m, 60_400m));
        bars.Add(MakeBar(81, 60_400m, 60_500m, 60_300m, 60_400m));

        (_, DocumentStrategy before) = RunSynthetic(doc, funding, bars);
        Assert.False(Assert.IsType<bool>(before.LastValues["ddGuard:halted"]));
        Assert.Equal(4m, Assert.IsType<decimal>(before.LastValues["ddGuard:cooldownBarsLeft"]));
        Assert.False(Assert.IsType<bool>(before.LastValues["ddGuard:allowEntry"]));

        // Restart with 3 more bars (hours 82, 83, 84) -> must decrement 4 -> 1 (still blocked!).
        IDictionary<string, byte[]> saved = before.Save();
        Bar[] midBars =
        [
            MakeBar(82, 60_400m, 60_500m, 60_300m, 60_400m),
            MakeBar(83, 60_400m, 60_500m, 60_300m, 60_400m),
            MakeBar(84, 60_400m, 60_500m, 60_300m, 60_400m),
        ];
        (_, DocumentStrategy mid) = RunSynthetic(doc, [], midBars, savedState: saved);
        Assert.Equal(1m, Assert.IsType<decimal>(mid.LastValues["ddGuard:cooldownBarsLeft"]));
        Assert.False(Assert.IsType<bool>(mid.LastValues["ddGuard:allowEntry"]));

        // One final bar (hour 85) -> cooldown reaches 0 and allowEntry flips back to true!
        (_, DocumentStrategy end) = RunSynthetic(doc, [], [MakeBar(85, 60_400m, 60_500m, 60_300m, 60_400m)], savedState: mid.Save());
        Assert.Equal(0m, Assert.IsType<decimal>(end.LastValues["ddGuard:cooldownBarsLeft"]));
        Assert.True(Assert.IsType<bool>(end.LastValues["ddGuard:allowEntry"]));
    }

    [Fact]
    public void Carry_nodes_format_and_serialize_state_invariantly_under_comma_decimal_culture()
    {
        var prev = System.Globalization.CultureInfo.CurrentCulture;
        var prevUi = System.Globalization.CultureInfo.CurrentUICulture;
        try
        {
            var comma = (System.Globalization.CultureInfo)System.Globalization.CultureInfo.InvariantCulture.Clone();
            comma.NumberFormat.NumberDecimalSeparator = ",";
            comma.NumberFormat.NumberGroupSeparator = ".";
            comma.NumberFormat.NegativeSign = "~";
            System.Globalization.CultureInfo.CurrentCulture = comma;
            System.Globalization.CultureInfo.CurrentUICulture = comma;

            Assert.Equal("0,5", 0.5m.ToString(System.Globalization.CultureInfo.CurrentCulture));

            StrategyDocument doc = DocumentJson.Deserialize(File.ReadAllText(StrategyPath())) with
            {
                Parameters =
                [
                    new ParameterDef { Name = "fundingWindow", Type = "int", Value = "10" },
                    new ParameterDef { Name = "shortZ", Type = "decimal", Value = "1.5" },
                    new ParameterDef { Name = "longZ", Type = "decimal", Value = "1.5" },
                    new ParameterDef { Name = "minShortFunding", Type = "decimal", Value = "0.00008" },
                    new ParameterDef { Name = "minLongFunding", Type = "decimal", Value = "-0.00002" },
                    new ParameterDef { Name = "rangeLookback", Type = "int", Value = "4" },
                    new ParameterDef { Name = "riskPercent", Type = "decimal", Value = "2" },
                    new ParameterDef { Name = "maxNotional", Type = "decimal", Value = "80000" },
                    new ParameterDef { Name = "maxPercentOfBalance", Type = "decimal", Value = "80" },
                    new ParameterDef { Name = "targetR", Type = "decimal", Value = "4" },
                    new ParameterDef { Name = "timeStopBars", Type = "int", Value = "48" },
                    new ParameterDef { Name = "maxDrawdownPct", Type = "decimal", Value = "0.5" },
                    new ParameterDef { Name = "cooldownBars", Type = "int", Value = "4" },
                ],
            };

            List<Bar> bars = Enumerable.Range(0, 79).Select(h => MakeBar(h, 60_000m, 60_200m, 59_800m, 60_000m)).ToList();
            List<FundingRateUpdate> funding = Enumerable.Range(0, 9).Select(k => MakeFunding(k * 8 + 7, 0.0001m)).ToList();
            funding.Add(MakeFunding(79, 0.0004m));
            bars.Add(MakeBar(79, 59_900m, 59_900m, 59_600m, 59_700m));
            bars.Add(MakeBar(80, 59_700m, 61_500m, 59_700m, 61_400m));

            (_, DocumentStrategy strategy) = RunSynthetic(doc, funding, bars);
            var halt = Assert.Single(strategy.Decisions, d => d.Kind == "ddHalt");
            Assert.Contains("0.5% limit", halt.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(',', halt.Message);

            IDictionary<string, byte[]> state = strategy.Save();
            string docJson = System.Text.Encoding.UTF8.GetString(state["document"]);
            Assert.Contains("\"0.0004\"", docJson, StringComparison.Ordinal);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = prev;
            System.Globalization.CultureInfo.CurrentUICulture = prevUi;
        }
    }
}
