using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.Serialization;
using Bytex.Data;
using Kangmochi.PathGuardedBracket;
using Xunit;

namespace Kangmochi.PathGuardedBracket.Tests;

public sealed class PathGuardedBracketTests
{
    private static readonly Venue TestVenue = new("SIM");
    private static readonly MarketKey TestMarket = new(new Symbol("SOLUSDT"), TestVenue);
    private static readonly CandleSeries TestSeries = new(TestMarket, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));

    private static CurrencyPair MakeSol(Venue? venue = null) => new(new InstrumentSpec
    {
        Id = new MarketKey(new Symbol("SOLUSDT"), venue ?? TestVenue),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Spot,
        BaseCurrency = Currency.FromCode("SOL"),
        QuoteCurrency = Currencies.USDT,
        PricePrecision = 2,
        SizePrecision = 3,
        PriceIncrement = new Price(0.01m, 2),
        SizeIncrement = new Quantity(0.001m, 3),
        MinQuantity = new Quantity(0.001m, 3),
        MakerFee = 0.001m,
        TakerFee = 0.001m,
    });

    private static Bar MakeBar(int idx, decimal o, decimal h, decimal l, decimal c, decimal vol, bool isRevision = false, CandleSeries? series = null)
    {
        UnixNanos ts = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero).AddHours(idx + 1));
        return new Bar(series ?? TestSeries, new Price(o, 2), new Price(h, 2), new Price(l, 2), new Price(c, 2), new Quantity(vol, 3), ts, ts, isRevision);
    }

    private static List<Bar> BuildCompressionWithAmbiguousBreakout(decimal wideBarVol = 500m, decimal priorShockHalfRange = 0m)
    {
        List<Bar> bars = [];
        decimal px = 100.00m;
        for (int i = 0; i < 15; i++)
        {
            decimal next = px + 0.10m;
            bars.Add(MakeBar(i, px, px + 1.20m, px - 0.80m, next, 500m));
            px = next;
        }

        for (int i = 15; i < 27; i++)
        {
            if (priorShockHalfRange > 0m && i == 25)
            {
                bars.Add(MakeBar(i, px, px + priorShockHalfRange, px - priorShockHalfRange, px, 500m));
                continue;
            }

            bars.Add(MakeBar(i, px, px + 0.15m, px - 0.15m, px, 500m));
        }

        bars.Add(MakeBar(27, px, px + 3.00m, px - 4.00m, px - 0.10m, wideBarVol));
        bars.Add(MakeBar(28, px - 0.10m, px + 0.10m, px - 0.20m, px - 0.10m, 500m));
        return bars;
    }

    private static (BacktestResult Result, SimulatedExchange Exchange, PathGuardedBracketStrategy Strategy) RunTest(
        IReadOnlyList<Bar> bars,
        PathGuardedBracketConfig config,
        BarExecutionMode mode = BarExecutionMode.OhlcPath,
        FillSizing sizing = FillSizing.AvailableSize,
        decimal? volumeShare = 0.10m,
        int maxWalkSteps = 10_000,
        FillModel? fillModel = null)
    {
        CurrencyPair inst = MakeSol();
        using BacktestEngine engine = new(new BacktestEngineConfig
        {
            RunId = "unit-test",
            Statistics = PathFragilityStatistics.All(TimeSpan.FromHours(1)),
        });
        engine.AddInstrument(inst);
        SimulatedExchange ex = engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = TestVenue,
            AccountType = AccountType.Cash,
            OmsType = OmsType.Netting,
            StartingBalances = [new Money(100_000m, Currencies.USDT), new Money(0m, inst.BaseCurrency!)],
            BarExecution = mode,
            FillSizing = sizing,
            BarVolumeShare = volumeShare,
            MaxBarWalkSteps = maxWalkSteps,
            FillModel = fillModel ?? new FillModel(1m, 1m, 0m, FillModel.DefaultSeed),
            SupportContingentOrders = true,
        });
        engine.AddData(bars.Cast<IData>());
        PathGuardedBracketStrategy strategy = new(config);
        engine.AddStrategy(strategy);
        engine.Run();
        BacktestResult result = engine.GetResult();
        Assert.Empty(result.FaultedStrategies);
        Assert.Equal(0, result.Trades.OpenPositions);
        return (result, ex, strategy);
    }

    private static PathGuardedBracketConfig SmallTestConfig(bool rangeGate = false, bool volCap = false, decimal? fixedQty = 10m) => new()
    {
        StrategyId = new StrategyId("PGB-Test-001"),
        MarketKey = TestMarket,
        CandleSeries = TestSeries,
        TrendEmaPeriod = 10,
        FastAtrPeriod = 5,
        SlowAtrPeriod = 15,
        CompressionRatioMax = 1.35m,
        BreakoutLookback = 5,
        ContextWindow = 10,
        RecentShockWindow = 5,
        EntryBufferAtr = 0.05m,
        EntryLimitCapAtr = 0.50m,
        StopAtrMultiple = 1.00m,
        TargetAtrMultiple = 1.50m,
        EntryExpiryBars = 6,
        MaxHoldBars = 12,
        EnableRangeFragilityGate = rangeGate,
        EnableVolumeBudgetCap = volCap,
        MinStopToRecentShockRange = 1.25m,
        MinStopToMedianRange = 2.00m,
        MaxGuardedStopFraction = 0.15m,
        MaxBarVolumeFraction = 0.04m,
        FixedQuantityOverride = fixedQty,
    };

    [Fact]
    public void Five_bar_execution_modes_diverge_on_ambiguous_resting_bracket()
    {
        List<Bar> bars = BuildCompressionWithAmbiguousBreakout();
        PathGuardedBracketConfig cfg = SmallTestConfig(rangeGate: false, volCap: false, fixedQty: 10m);

        var (ohlc, _, _) = RunTest(bars, cfg, BarExecutionMode.OhlcPath, FillSizing.WholeFills, null);
        var (closeOnly, _, _) = RunTest(bars, cfg, BarExecutionMode.CloseOnly, FillSizing.WholeFills, null);
        var (tickPath, tickEx, _) = RunTest(bars, cfg, BarExecutionMode.TickSizePath, FillSizing.WholeFills, null);
        var (highFirst, _, _) = RunTest(bars, cfg, BarExecutionMode.HighFirst, FillSizing.WholeFills, null);
        var (lowFirst, _, _) = RunTest(bars, cfg, BarExecutionMode.LowFirst, FillSizing.WholeFills, null);

        decimal pnlTick = tickPath.Currencies.First(c => c.Currency == Currencies.USDT).TotalPnl;
        decimal pnlOhlc = ohlc.Currencies.First(c => c.Currency == Currencies.USDT).TotalPnl;
        decimal pnlClose = closeOnly.Currencies.First(c => c.Currency == Currencies.USDT).TotalPnl;

        Assert.Contains(SimulationCapabilities.TickSizePath, tickPath.Applied);
        Assert.Equal(0, tickEx.BarsNotWalked);
        Assert.Contains(SimulationCapabilities.StatedBarOrder, highFirst.Applied);
        Assert.Contains(SimulationCapabilities.StatedBarOrder, lowFirst.Applied);
        Assert.Empty(closeOnly.Fills);
        Assert.NotEqual(pnlClose, pnlOhlc);
        Assert.NotEqual(pnlOhlc, pnlTick);
        Assert.True(pnlOhlc > pnlTick);
    }

    [Fact]
    public void HighFirst_and_LowFirst_diverge_when_open_bracket_bar_spans_both_exits()
    {
        List<Bar> bars = [];
        decimal px = 100.00m;
        for (int i = 0; i < 15; i++)
        {
            bars.Add(MakeBar(i, px, px + 1.20m, px - 0.80m, px + 0.10m, 500m));
            px += 0.10m;
        }

        for (int i = 15; i < 27; i++)
        {
            bars.Add(MakeBar(i, px, px + 0.15m, px - 0.15m, px, 500m));
        }

        bars.Add(MakeBar(27, px, px + 0.30m, px - 0.05m, px + 0.25m, 500m));
        bars.Add(MakeBar(28, px + 0.25m, px + 3.00m, px - 3.00m, px + 0.20m, 500m));
        bars.Add(MakeBar(29, px + 0.20m, px + 0.25m, px + 0.15m, px + 0.20m, 500m));

        PathGuardedBracketConfig cfg = SmallTestConfig(rangeGate: false, volCap: false, fixedQty: 10m);
        var (highFirst, _, _) = RunTest(bars, cfg, BarExecutionMode.HighFirst, FillSizing.WholeFills, null);
        var (lowFirst, _, _) = RunTest(bars, cfg, BarExecutionMode.LowFirst, FillSizing.WholeFills, null);

        decimal pnlHigh = highFirst.Currencies.First(c => c.Currency == Currencies.USDT).TotalPnl;
        decimal pnlLow = lowFirst.Currencies.First(c => c.Currency == Currencies.USDT).TotalPnl;

        Assert.True(pnlHigh > 0m);
        Assert.True(pnlLow < 0m);
        Assert.NotEqual(pnlHigh, pnlLow);
    }

    [Fact]
    public void Partial_entry_fill_cancels_remainder_and_activates_oco_exits_at_filled_quantity()
    {
        List<Bar> bars = [];
        decimal px = 100.00m;
        for (int i = 0; i < 15; i++)
        {
            bars.Add(MakeBar(i, px, px + 1.20m, px - 0.80m, px + 0.10m, 500m));
            px += 0.10m;
        }

        for (int i = 15; i < 27; i++)
        {
            bars.Add(MakeBar(i, px, px + 0.15m, px - 0.15m, px, 500m));
        }

        bars.Add(MakeBar(27, px, px + 0.30m, px - 0.05m, px + 0.25m, 100m));
        bars.Add(MakeBar(28, px + 0.25m, px + 0.30m, px - 5.00m, px - 4.50m, 500m));
        bars.Add(MakeBar(29, px - 4.50m, px - 4.40m, px - 4.60m, px - 4.50m, 500m));

        PathGuardedBracketConfig cfg = SmallTestConfig(rangeGate: false, volCap: false, fixedQty: 20m) with { MaxHoldBars = 48 };
        var (res, _, strat) = RunTest(bars, cfg, BarExecutionMode.TickSizePath, FillSizing.AvailableSize, 0.10m);

        Assert.True(strat.PartialEntriesCanceled >= 1);
        Assert.Equal(0, strat.TimeStoppedPositions);
        Assert.True(res.Participation.BoundedFills >= 1);
        Assert.Single(res.Positions);
        Assert.Equal(10m, res.Positions[0].PeakQuantity.Value);
        Assert.Contains(res.Orders, o => o.Type == OrderType.StopMarket && o.Status == OrderStatus.Filled && o.Quantity.Value == 10m);
    }

    [Fact]
    public void Worst_case_limit_cap_sizing_keeps_stop_loss_within_risk_budget()
    {
        List<Bar> bars = [];
        decimal px = 100.00m;
        for (int i = 0; i < 15; i++)
        {
            bars.Add(MakeBar(i, px, px + 1.20m, px - 0.80m, px + 0.10m, 500m));
            px += 0.10m;
        }

        for (int i = 15; i < 27; i++)
        {
            bars.Add(MakeBar(i, px, px + 0.15m, px - 0.15m, px, 500m));
        }

        bars.Add(MakeBar(27, px + 0.28m, px + 0.32m, px + 0.22m, px + 0.25m, 500m));
        bars.Add(MakeBar(28, px + 0.25m, px + 0.28m, px - 5.00m, px - 4.50m, 500m));
        bars.Add(MakeBar(29, px - 4.50m, px - 4.40m, px - 4.60m, px - 4.50m, 500m));

        PathGuardedBracketConfig cfg = SmallTestConfig(rangeGate: false, volCap: false, fixedQty: null) with
        {
            RiskPerTradeFraction = 0.01m,
            MaxNotionalFraction = 0.90m,
        };
        var (res, _, _) = RunTest(bars, cfg, BarExecutionMode.TickSizePath, FillSizing.WholeFills, null);

        Assert.Single(res.Positions);
        decimal grossLoss = Math.Abs(res.Positions[0].RealizedPnl.Amount);
        Assert.True(grossLoss <= 1_010m, $"Expected stop loss <= $1,010, got {grossLoss}");
    }

    [Fact]
    public void FillModel_stop_slippage_only_degrades_stop_market_exit_by_one_tick()
    {
        // Proves isolated FillModel(probLimit=1, probStop=0, probSlip=0) slips StopMarket exits by exactly 1 tick ($0.01).
        List<Bar> bars = [];
        decimal px = 100.00m;
        for (int i = 0; i < 15; i++)
        {
            bars.Add(MakeBar(i, px, px + 1.20m, px - 0.80m, px + 0.10m, 500m));
            px += 0.10m;
        }

        for (int i = 15; i < 27; i++)
        {
            bars.Add(MakeBar(i, px, px + 0.15m, px - 0.15m, px, 500m));
        }

        bars.Add(MakeBar(27, px, px + 0.30m, px - 0.05m, px + 0.25m, 500m));
        bars.Add(MakeBar(28, px + 0.25m, px + 0.30m, px - 5.00m, px - 4.50m, 500m));
        bars.Add(MakeBar(29, px - 4.50m, px - 4.40m, px - 4.60m, px - 4.50m, 500m));

        PathGuardedBracketConfig cfg = SmallTestConfig(rangeGate: false, volCap: false, fixedQty: 10m);
        var (noSlip, _, _) = RunTest(bars, cfg, BarExecutionMode.TickSizePath, FillSizing.WholeFills, null, fillModel: new FillModel(1m, 1m, 0m, 42));
        var (stopSlipOnly, _, _) = RunTest(bars, cfg, BarExecutionMode.TickSizePath, FillSizing.WholeFills, null, fillModel: new FillModel(1m, 0m, 0m, 42));

        decimal noSlipExit = noSlip.Fills.Last().LastPx.Value;
        decimal stopSlipExit = stopSlipOnly.Fills.Last().LastPx.Value;
        decimal noSlipPnl = noSlip.Currencies.First(c => c.Currency == Currencies.USDT).TotalPnl;
        decimal stopSlipPnl = stopSlipOnly.Currencies.First(c => c.Currency == Currencies.USDT).TotalPnl;

        Assert.Equal(noSlipExit - 0.01m, stopSlipExit);
        Assert.True(stopSlipPnl < noSlipPnl);
    }

    [Fact]
    public void FillModel_market_slippage_exposes_bar_close_half_wick_bypass_in_engine_v1_0_1()
    {
        // Documents verified BYTEX v1.0.1 engine quirk (src/Bytex.Backtest/OrderMatchingEngine.cs:1263-1313):
        // With probSlippage=0, touchPrice == bar.Close triggers the half-wick penalty (close + (low - close)/2 = 101.90).
        // With probSlippage=1, FillMarket pre-adjusts touchPrice to close - Tick (101.94), causing touchPrice == bar.Close
        // to evaluate false and bypassing the half-wick penalty—explaining why MarketSlipOnly improves PnL on wide wicks!
        List<Bar> bars = [];
        decimal px = 100.00m;
        for (int i = 0; i < 15; i++)
        {
            bars.Add(MakeBar(i, px, px + 1.20m, px - 0.80m, px + 0.10m, 500m));
            px += 0.10m;
        }

        for (int i = 15; i < 27; i++)
        {
            bars.Add(MakeBar(i, px, px + 0.15m, px - 0.15m, px, 500m));
        }

        bars.Add(MakeBar(27, px, px + 0.55m, px - 0.05m, px + 0.45m, 500m));
        px += 0.45m;
        for (int i = 28; i < 42; i++)
        {
            bars.Add(MakeBar(i, px, px + 0.10m, px - 0.10m, px, 500m));
        }

        PathGuardedBracketConfig cfg = SmallTestConfig(rangeGate: false, volCap: false, fixedQty: 5m) with
        {
            MaxHoldBars = 4,
            StopAtrMultiple = 5m,
            TargetAtrMultiple = 5m,
        };
        var (noSlip, _, stratNoSlip) = RunTest(bars, cfg, BarExecutionMode.TickSizePath, FillSizing.WholeFills, null, fillModel: new FillModel(1m, 1m, 0m, 42));
        var (marketSlipOnly, _, stratMktSlip) = RunTest(bars, cfg, BarExecutionMode.TickSizePath, FillSizing.WholeFills, null, fillModel: new FillModel(1m, 1m, 1m, 42));

        Assert.True(stratNoSlip.TimeStoppedPositions >= 1);
        Assert.True(stratMktSlip.TimeStoppedPositions >= 1);
        decimal noSlipExit = noSlip.Fills.Last().LastPx.Value;
        decimal marketSlipExit = marketSlipOnly.Fills.Last().LastPx.Value;
        // Close = 101.95, Low = 101.85 -> half-wick = 101.90 (probSlip=0) vs close - 1 tick = 101.94 (probSlip=1)
        Assert.Equal(101.90m, noSlipExit);
        Assert.Equal(101.94m, marketSlipExit);
        Assert.True(marketSlipExit > noSlipExit);
    }

    [Fact]
    public async Task Clean_rebuild_catalog_runs_backtest_json_without_hardcoded_revision()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "pgb-clean-rebuild-" + Guid.NewGuid().ToString("N"));
        string catDir = Path.Combine(tempRoot, "catalog");
        string snapDir = Path.Combine(tempRoot, "snapshot");
        try
        {
            Venue binance = new("BINANCE");
            CurrencyPair inst = MakeSol(binance);
            CandleSeries series = new(inst.Id, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));
            List<Bar> bars = Enumerable.Range(0, 40)
                .Select(i => MakeBar(i, 100m + (i * 0.1m), 101m + (i * 0.1m), 99m + (i * 0.1m), 100.1m + (i * 0.1m), 500m, series: series))
                .ToList();

            MarketArchive archive = new(catDir);
            await archive.WriteInstrumentsAsync([inst]);
            await archive.WriteBarsAsync(bars);
            string rev = await ArchiveSnapshot.CreateAsync(catDir, snapDir);
            Assert.False(string.IsNullOrWhiteSpace(rev));

            string strategyDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
            string backtestPath = Path.Combine(strategyDir, "backtest.json");
            string json = await File.ReadAllTextAsync(backtestPath);
            BacktestRunConfig? parsed = JsonSerializer.Deserialize<BacktestRunConfig>(json, BytexJson.Options);
            Assert.NotNull(parsed);
            Assert.Null(parsed!.Data[0].CatalogRevision);

            BacktestRunConfig tempRun = parsed with
            {
                Data = [parsed.Data[0] with { CatalogPath = snapDir }],
            };
            BacktestNode node = new();
            BacktestResult result = await node.RunAsync(tempRun);
            Assert.Empty(result.FaultedStrategies);
            Assert.Equal(40, result.Iterations);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void Tight_max_bar_walk_steps_reports_bars_not_walked_and_applied_capability()
    {
        List<Bar> bars = BuildCompressionWithAmbiguousBreakout();
        PathGuardedBracketConfig cfg = SmallTestConfig(rangeGate: false, volCap: false, fixedQty: 10m);

        var (bounded, ex, _) = RunTest(bars, cfg, BarExecutionMode.TickSizePath, FillSizing.WholeFills, null, maxWalkSteps: 50);

        Assert.True(ex.BarsNotWalked > 0);
        Assert.Contains(SimulationCapabilities.BarWalkBounded, bounded.Applied);
    }

    [Fact]
    public void Single_bar_volume_share_bounds_same_bar_bracket_fills()
    {
        List<Bar> bars = BuildCompressionWithAmbiguousBreakout(wideBarVol: 100m);
        PathGuardedBracketConfig cfg = SmallTestConfig(rangeGate: false, volCap: false, fixedQty: 8m);

        var (whole, _, _) = RunTest(bars, cfg, BarExecutionMode.HighFirst, FillSizing.WholeFills, null);
        var (bounded, _, _) = RunTest(bars, cfg, BarExecutionMode.HighFirst, FillSizing.AvailableSize, 0.10m);

        Assert.Equal(0, whole.Participation.BoundedFills);
        Assert.True(bounded.Participation.BoundedFills >= 1);
        Assert.Contains(SimulationCapabilities.PartialFills, bounded.Applied);
    }

    [Fact]
    public void Adaptive_range_floor_widens_bracket_and_scales_quantity_after_recent_shock()
    {
        // A moderate recent shock bar (range = 4.00) must widen the StopLoss beyond baseline ATR and scale down risk-based qty.
        List<Bar> bars = BuildCompressionWithAmbiguousBreakout(priorShockHalfRange: 2.00m);

        var (control, _, ctrlStrat) = RunTest(bars, SmallTestConfig(rangeGate: false, volCap: false, fixedQty: null), BarExecutionMode.TickSizePath, FillSizing.WholeFills, null);
        var (guarded, _, guardStrat) = RunTest(bars, SmallTestConfig(rangeGate: true, volCap: false, fixedQty: null), BarExecutionMode.TickSizePath, FillSizing.WholeFills, null);

        Assert.True(ctrlStrat.BracketsSubmitted >= 1);
        Assert.True(guardStrat.WidenedByRangeGuard >= 1);
        Assert.True(guardStrat.BracketsSubmitted >= 1);

        OrderReportRow ctrlStop = control.Orders.First(o => o.Type == OrderType.StopMarket);
        OrderReportRow guardStop = guarded.Orders.First(o => o.Type == OrderType.StopMarket);
        // Guarded stop sits further below entry (lower trigger price) and risk-normalized quantity is strictly smaller!
        Assert.True(guardStop.TriggerPrice!.Value.Value < ctrlStop.TriggerPrice!.Value.Value);
        Assert.True(guardStop.Quantity.Value < ctrlStop.Quantity.Value);
    }

    [Fact]
    public void Adaptive_range_floor_skips_extreme_crash_shock_exceeding_max_stop_cap()
    {
        // An extreme crash bar (range = 20.00 -> 1.25 * 20 = 25.00 > 15% of ~101.5 price) must be skipped cleanly.
        List<Bar> bars = BuildCompressionWithAmbiguousBreakout(priorShockHalfRange: 10.00m);
        PathGuardedBracketConfig cfg = SmallTestConfig(rangeGate: true, volCap: false, fixedQty: 10m) with
        {
            CompressionRatioMax = 5.0m, // isolate Guard 1 crash cap from compression ratio
            MaxGuardedStopFraction = 0.15m,
        };

        var (guarded, _, guardStrat) = RunTest(bars, cfg, BarExecutionMode.TickSizePath, FillSizing.WholeFills, null);

        Assert.True(guardStrat.SkippedByRangeGate >= 1);
        Assert.DoesNotContain(guarded.Orders, o => o.CreatedTime >= bars[25].EventTime);
    }

    [Fact]
    public void Causal_volume_guard_caps_order_size_independently_of_range_gate()
    {
        List<Bar> bars = BuildCompressionWithAmbiguousBreakout(wideBarVol: 500m);
        var (res, _, strat) = RunTest(bars, SmallTestConfig(rangeGate: false, volCap: true, fixedQty: 50m), BarExecutionMode.TickSizePath, FillSizing.WholeFills, null);

        Assert.True(strat.CappedByVolumeGuard >= 1);
        Assert.All(res.Orders, o => Assert.True(o.Quantity.Value <= 20m));
    }

    [Fact]
    public void Zero_median_volume_skips_setup_when_volume_cap_enabled()
    {
        List<Bar> bars = [];
        decimal px = 100m;
        for (int i = 0; i < 15; i++)
        {
            bars.Add(MakeBar(i, px, px + 1.2m, px - 0.8m, px + 0.1m, 0m));
            px += 0.1m;
        }

        for (int i = 15; i < 28; i++)
        {
            bars.Add(MakeBar(i, px, px + 0.15m, px - 0.15m, px, 0m));
        }

        var (res, _, strat) = RunTest(bars, SmallTestConfig(rangeGate: false, volCap: true, fixedQty: 10m), BarExecutionMode.TickSizePath, FillSizing.WholeFills, null);

        Assert.True(strat.SkippedByZeroVolume >= 1);
        Assert.Empty(res.Orders);
    }

    [Fact]
    public void Revision_bars_are_ignored()
    {
        List<Bar> bars = BuildCompressionWithAmbiguousBreakout();
        List<Bar> withRevisions = new(bars.Count + 2);
        foreach (Bar b in bars)
        {
            withRevisions.Add(b);
            if (b == bars[26])
            {
                withRevisions.Add(MakeBar(26, b.Open.Value, b.High.Value + 5m, b.Low.Value - 5m, b.Close.Value, 999m, isRevision: true));
            }
        }

        var (baseRes, _, baseStrat) = RunTest(bars, SmallTestConfig(rangeGate: true, volCap: true, fixedQty: 10m), BarExecutionMode.TickSizePath, FillSizing.WholeFills, null);
        var (revRes, _, revStrat) = RunTest(withRevisions, SmallTestConfig(rangeGate: true, volCap: true, fixedQty: 10m), BarExecutionMode.TickSizePath, FillSizing.WholeFills, null);

        Assert.Equal(baseStrat.BracketsSubmitted, revStrat.BracketsSubmitted);
        Assert.Equal(baseRes.TotalOrders, revRes.TotalOrders);
    }

    [Fact]
    public void Mismatched_candle_series_market_throws_argument_exception()
    {
        MarketKey otherMarket = new(new Symbol("ETHUSDT"), TestVenue);
        CandleSeries otherSeries = new(otherMarket, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));
        PathGuardedBracketConfig bad = SmallTestConfig() with { CandleSeries = otherSeries };

        Assert.Throws<ArgumentException>(() => new PathGuardedBracketStrategy(bad));
    }

    [Fact]
    public void Time_stop_closes_open_position_after_max_hold_bars()
    {
        List<Bar> bars = [];
        decimal px = 100m;
        for (int i = 0; i < 15; i++)
        {
            bars.Add(MakeBar(i, px, px + 1.2m, px - 0.8m, px + 0.1m, 500m));
            px += 0.1m;
        }

        for (int i = 15; i < 27; i++)
        {
            bars.Add(MakeBar(i, px, px + 0.15m, px - 0.15m, px, 500m));
        }

        bars.Add(MakeBar(27, px, px + 0.55m, px - 0.05m, px + 0.45m, 500m));
        px += 0.45m;
        for (int i = 28; i < 42; i++)
        {
            bars.Add(MakeBar(i, px, px + 0.10m, px - 0.10m, px, 500m));
        }

        PathGuardedBracketConfig cfg = SmallTestConfig(rangeGate: false, volCap: false, fixedQty: 5m) with { MaxHoldBars = 4, StopAtrMultiple = 5m, TargetAtrMultiple = 5m };
        var (_, _, strat) = RunTest(bars, cfg, BarExecutionMode.TickSizePath, FillSizing.WholeFills, null);

        Assert.True(strat.TimeStoppedPositions >= 1);
    }

    [Fact]
    public void Drawdown_circuit_breaker_halts_new_entries_after_equity_drop()
    {
        List<Bar> bars = [];
        decimal px = 100.00m;
        for (int i = 0; i < 15; i++)
        {
            bars.Add(MakeBar(i, px, px + 1.20m, px - 0.80m, px + 0.10m, 500m));
            px += 0.10m;
        }

        for (int i = 15; i < 27; i++)
        {
            bars.Add(MakeBar(i, px, px + 0.15m, px - 0.15m, px, 500m));
        }

        bars.Add(MakeBar(27, px, px + 0.30m, px - 0.05m, px + 0.25m, 500m));
        bars.Add(MakeBar(28, px + 0.25m, px + 0.30m, px - 5.00m, px - 4.50m, 500m));
        for (int i = 29; i < 40; i++)
        {
            bars.Add(MakeBar(i, px + 0.50m, px + 0.60m, px + 0.40m, px + 0.55m, 500m));
        }

        PathGuardedBracketConfig cfg = SmallTestConfig(rangeGate: false, volCap: false, fixedQty: 50m) with { MaxDrawdownFraction = 0.0001m };
        var (_, _, strat) = RunTest(bars, cfg, BarExecutionMode.LowFirst, FillSizing.WholeFills, null);

        Assert.True(strat.DrawdownHaltedBars >= 1);
    }

    [Fact]
    public void Custom_performance_statistics_are_populated_in_result_and_json()
    {
        List<Bar> bars = BuildCompressionWithAmbiguousBreakout();
        var (res, _, _) = RunTest(bars, SmallTestConfig(rangeGate: false, volCap: false, fixedQty: 10m), BarExecutionMode.TickSizePath, FillSizing.WholeFills, null);
        CurrencyStatistics usdt = res.Currencies.First(c => c.Currency == Currencies.USDT);

        Assert.True(usdt.Custom.ContainsKey("CommissionDragPct"));
        Assert.True(usdt.Custom.ContainsKey("SameBarExitPct"));
        Assert.True(usdt.Custom.ContainsKey("WorstTradeReturnPct"));
        Assert.True(usdt.Custom.ContainsKey("TurnoverMultiple"));
        Assert.True(usdt.Custom.ContainsKey("NetToFeeRatio"));
        Assert.NotNull(usdt.Custom["CommissionDragPct"]);
        Assert.Contains("\"CommissionDragPct\"", ReportWriter.ToJson(res), StringComparison.Ordinal);
    }

    [Fact]
    public void Two_fresh_runs_and_reset_rerun_are_byte_identical()
    {
        List<Bar> bars = BuildCompressionWithAmbiguousBreakout();
        CurrencyPair inst = MakeSol();

        string RunNormalized(bool withReset)
        {
            using BacktestEngine engine = new(new BacktestEngineConfig
            {
                RunId = "det-test",
                Statistics = PathFragilityStatistics.All(TimeSpan.FromHours(1)),
            });
            engine.AddInstrument(inst);
            engine.AddVenue(new SimulatedVenueConfig
            {
                Venue = TestVenue,
                AccountType = AccountType.Cash,
                OmsType = OmsType.Netting,
                StartingBalances = [new Money(100_000m, Currencies.USDT), new Money(0m, inst.BaseCurrency!)],
                BarExecution = BarExecutionMode.TickSizePath,
                SupportContingentOrders = true,
            });
            engine.AddData(bars.Cast<IData>());
            engine.AddStrategy(new PathGuardedBracketStrategy(SmallTestConfig(rangeGate: false, volCap: false, fixedQty: 10m)));
            engine.Run();
            if (withReset)
            {
                engine.Reset();
                engine.Run();
            }

            JsonObject obj = JsonNode.Parse(ReportWriter.ToJson(engine.GetResult()))!.AsObject();
            obj.Remove("runStarted");
            obj.Remove("runFinished");
            obj.Remove("elapsedSeconds");
            return obj.ToJsonString();
        }

        string run1 = RunNormalized(false);
        string run2 = RunNormalized(false);
        string reset = RunNormalized(true);

        Assert.Equal(run1, run2);
        Assert.Equal(run1, reset);
    }

    [Fact]
    public void Diagnostic_output_is_invariant_under_comma_decimal_culture()
    {
        CultureInfo original = CultureInfo.CurrentCulture;
        CultureInfo commaCulture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        commaCulture.NumberFormat.NumberDecimalSeparator = ",";
        try
        {
            CultureInfo.CurrentCulture = commaCulture;
            List<Bar> bars = BuildCompressionWithAmbiguousBreakout();
            var (res, _, strat) = RunTest(bars, SmallTestConfig(rangeGate: false, volCap: false, fixedQty: 10m), BarExecutionMode.TickSizePath);
            string summary = strat.DiagnosticSummary();
            string json = ReportWriter.ToJson(res);
            Assert.Contains("setups=", summary, StringComparison.Ordinal);
            Assert.DoesNotContain(",\"0", json, StringComparison.Ordinal);
            _ = JsonNode.Parse(json);
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Fact]
    public void Readme_tables_match_certificate_csv_and_result_json()
    {
        // Cell-parsed anti-drift guard: parses Markdown table cells by column index, verifies result.json == CSV baseline,
        // verifies all 18 5-mode rows, 5 Pareto rows (+ knee semantics), 4 ablation rows, 16 stress rows, and halted status.
        string strategyDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        string readme = File.ReadAllText(Path.Combine(strategyDir, "README.md"));
        string[] csvLines = File.ReadAllLines(Path.Combine(strategyDir, "certificate.csv"));
        Assert.Equal(208, csvLines.Length); // header + 207 scenarios

        Dictionary<string, Dictionary<string, string>> rows = new(StringComparer.Ordinal);
        string[] header = csvLines[0].Split(',');
        for (int i = 1; i < csvLines.Length; i++)
        {
            string[] cols = SplitCsvLine(csvLines[i]);
            Dictionary<string, string> map = new(StringComparer.Ordinal);
            for (int c = 0; c < header.Length && c < cols.Length; c++)
            {
                map[header[c]] = cols[c];
            }

            rows[$"{map["asset"]}|{map["split"]}|{map["label"]}"] = map;
        }

        static string SignedPct(Dictionary<string, string> r)
        {
            decimal v = decimal.Parse(r["total_pnl"], CultureInfo.InvariantCulture) / 1_000m;
            return string.Create(CultureInfo.InvariantCulture, $"{(v >= 0m ? "+" : "")}{v:F2}%");
        }

        static string[] ParseCells(string line) =>
            line.Trim().Trim('|').Split('|').Select(c => c.Trim()).ToArray();

        string[] readmeLines = readme.Split(["\r\n", "\n"], StringSplitOptions.None);
        string[] FindRowCells(string prefix)
        {
            string? line = readmeLines.FirstOrDefault(l => l.StartsWith(prefix, StringComparison.Ordinal));
            Assert.False(string.IsNullOrWhiteSpace(line), $"Missing README row starting with: {prefix}");
            return ParseCells(line!);
        }

        // 1. Cross-check result.json baseline directly against CSV SOLUSDT|Full|Guarded-TickSizePath AND README Section 4
        JsonNode resultDoc = JsonNode.Parse(File.ReadAllText(Path.Combine(strategyDir, "result.json")))!;
        JsonObject usdt = resultDoc["currencies"]!.AsArray().First(n => n!["currency"]!.GetValue<string>() == "USDT")!.AsObject();
        decimal endBal = usdt["endingBalance"]!.GetValue<decimal>();
        decimal totalPnl = usdt["totalPnl"]!.GetValue<decimal>();
        decimal totalComm = usdt["totalCommissions"]!.GetValue<decimal>();
        decimal maxDdPct = usdt["maxDrawdownPercent"]!.GetValue<decimal>();
        int closedPos = resultDoc["trades"]!["closedPositions"]!.GetValue<int>();
        int fillsCount = resultDoc["fills"]!.AsArray().Count;

        Dictionary<string, string> csvBaseline = rows["SOLUSDT|Full|Guarded-TickSizePath"];
        Assert.Equal(Math.Round(totalPnl, 4), decimal.Parse(csvBaseline["total_pnl"], CultureInfo.InvariantCulture));
        Assert.Equal(closedPos, int.Parse(csvBaseline["closed_positions"], CultureInfo.InvariantCulture));
        Assert.Equal(fillsCount, int.Parse(csvBaseline["fills"], CultureInfo.InvariantCulture));
        Assert.Equal(0, int.Parse(csvBaseline["open_positions"], CultureInfo.InvariantCulture));

        Assert.Contains(string.Create(CultureInfo.InvariantCulture, $"{endBal:N8} USDT"), readme, StringComparison.Ordinal);
        Assert.Contains(string.Create(CultureInfo.InvariantCulture, $"+{totalPnl:F8} USDT"), readme, StringComparison.Ordinal);
        Assert.Contains(string.Create(CultureInfo.InvariantCulture, $"{totalComm:N8} USDT"), readme, StringComparison.Ordinal);
        Assert.Contains(string.Create(CultureInfo.InvariantCulture, $"{maxDdPct:F2}%"), readme, StringComparison.Ordinal);
        Assert.Contains(string.Create(CultureInfo.InvariantCulture, $"**`{closedPos}` closed positions**"), readme, StringComparison.Ordinal);
        Assert.Contains(string.Create(CultureInfo.InvariantCulture, $"`{fillsCount:N0}` fills"), readme, StringComparison.Ordinal);

        // 2. Table 5A: Cell-by-cell check across ALL 18 rows (SOL, ETH, BTC x Dev, Holdout, Full x Control, Guarded)
        // Columns: [0]Asset&Split [1]B&H [2]Variant [3]Ohlc [4]Tick [5]HF [6]LF [7]Close [8]Worst5 [9]Worst3 [10]Disp(Disp/Tr) [11]Trades/Exp [12]t(BootCI)
        foreach ((string rowPrefix, string asset, string split, string variant) in new[]
        {
            ("| **SOL Dev** (`22–24`) | `+10.88%` (`95.38%`) | Control |", "SOLUSDT", "Development", "Control"),
            ("| **SOL Dev** (`22–24`) | `+10.88%` (`95.38%`) | **Guarded** |", "SOLUSDT", "Development", "Guarded"),
            ("| **SOL Holdout** (`25–26`) | `-61.67%` (`78.73%`) | Control |", "SOLUSDT", "Holdout", "Control"),
            ("| **SOL Holdout** (`25–26`) | `-61.67%` (`78.73%`) | **Guarded** |", "SOLUSDT", "Holdout", "Guarded"),
            ("| **SOL Full** (`22–26`) | `-57.90%` (`95.38%`) | Control |", "SOLUSDT", "Full", "Control"),
            ("| **SOL Full** (`22–26`) | `-57.90%` (`95.38%`) | **Guarded** |", "SOLUSDT", "Full", "Guarded"),
            ("| **ETH Dev** (`22–24`) | `-10.29%` (`76.67%`) | Control |", "ETHUSDT", "Development", "Control"),
            ("| **ETH Dev** (`22–24`) | `-10.29%` (`76.67%`) | **Guarded** |", "ETHUSDT", "Development", "Guarded"),
            ("| **ETH Holdout** (`25–26`) | `-50.10%` (`69.15%`) | Control |", "ETHUSDT", "Holdout", "Control"),
            ("| **ETH Holdout** (`25–26`) | `-50.10%` (`69.15%`) | **Guarded** |", "ETHUSDT", "Holdout", "Guarded"),
            ("| **ETH Full** (`22–26`) | `-55.27%` (`76.67%`) | Control |", "ETHUSDT", "Full", "Control"),
            ("| **ETH Full** (`22–26`) | `-55.27%` (`76.67%`) | **Guarded** |", "ETHUSDT", "Full", "Guarded"),
            ("| **BTC Dev** (`22–24`, blind) | `+100.38%` (`67.38%`) | Control |", "BTCUSDT", "Development", "Control"),
            ("| **BTC Dev** (`22–24`, blind) | `+100.38%` (`67.38%`) | **Guarded** |", "BTCUSDT", "Development", "Guarded"),
            ("| **BTC Holdout** (`25–26`, blind) | `-36.29%` (`55.72%`) | Control |", "BTCUSDT", "Holdout", "Control"),
            ("| **BTC Holdout** (`25–26`, blind) | `-36.29%` (`55.72%`) | **Guarded** |", "BTCUSDT", "Holdout", "Guarded"),
            ("| **BTC Full** (`22–26`, blind) | `+27.77%` (`67.38%`) | Control |", "BTCUSDT", "Full", "Control"),
            ("| **BTC Full** (`22–26`, blind) | `+27.77%` (`67.38%`) | **Guarded** |", "BTCUSDT", "Full", "Guarded"),
        })
        {
            string[] cells = FindRowCells(rowPrefix);
            Assert.Equal(13, cells.Length);

            var oh = rows[$"{asset}|{split}|{variant}-OhlcPath"];
            var tp = rows[$"{asset}|{split}|{variant}-TickSizePath"];
            var hf = rows[$"{asset}|{split}|{variant}-HighFirst"];
            var lf = rows[$"{asset}|{split}|{variant}-LowFirst"];
            var co = rows[$"{asset}|{split}|{variant}-CloseOnly"];

            Assert.Contains(SignedPct(oh), cells[3], StringComparison.Ordinal);
            Assert.Contains(SignedPct(tp), cells[4], StringComparison.Ordinal);
            Assert.Contains(SignedPct(hf), cells[5], StringComparison.Ordinal);
            Assert.Contains(SignedPct(lf), cells[6], StringComparison.Ordinal);
            Assert.Contains(SignedPct(co), cells[7], StringComparison.Ordinal);

            decimal[] all5 = new[] { oh, tp, hf, lf, co }.Select(r => decimal.Parse(r["total_pnl"], CultureInfo.InvariantCulture) / 1_000m).ToArray();
            decimal worst5 = all5.Min();
            decimal worst3 = new[] { tp, hf, lf }.Select(r => decimal.Parse(r["total_pnl"], CultureInfo.InvariantCulture) / 1_000m).Min();
            Assert.Contains(string.Create(CultureInfo.InvariantCulture, $"{(worst5 >= 0m ? "+" : "")}{worst5:F2}%"), cells[8], StringComparison.Ordinal);
            Assert.Contains(string.Create(CultureInfo.InvariantCulture, $"{(worst3 >= 0m ? "+" : "")}{worst3:F2}%"), cells[9], StringComparison.Ordinal);

            decimal dispUsd = Math.Abs(decimal.Parse(hf["total_pnl"], CultureInfo.InvariantCulture) - decimal.Parse(lf["total_pnl"], CultureInfo.InvariantCulture));
            decimal avgTr = (decimal.Parse(hf["closed_positions"], CultureInfo.InvariantCulture) + decimal.Parse(lf["closed_positions"], CultureInfo.InvariantCulture)) / 2m;
            decimal dispPerTr = dispUsd / avgTr;
            Assert.Contains(string.Create(CultureInfo.InvariantCulture, $"{dispUsd / 1_000m:F2}%"), cells[10], StringComparison.Ordinal);
            Assert.Contains(string.Create(CultureInfo.InvariantCulture, $"${dispPerTr:F2}"), cells[10], StringComparison.Ordinal);

            decimal exp = decimal.Parse(tp["exposure_pct"], CultureInfo.InvariantCulture);
            Assert.Equal(string.Create(CultureInfo.InvariantCulture, $"`{tp["closed_positions"]}` / `{exp:F2}%`"), cells[11]);

            double tStat = double.Parse(tp["trade_t_stat"], CultureInfo.InvariantCulture);
            Assert.Contains(string.Create(CultureInfo.InvariantCulture, $"{(tStat >= 0 ? "+" : "")}{tStat:F2}"), cells[12], StringComparison.Ordinal);
        }

        // 3. Semantic halted-status check: verify all 6 Dev/Holdout HF/LF pairs are genuinely non-halted, while all 3 Full Control-HF are halted
        foreach (string asset in new[] { "SOLUSDT", "ETHUSDT", "BTCUSDT" })
        {
            foreach (string split in new[] { "Development", "Holdout" })
            {
                foreach (string variant in new[] { "Control", "Guarded" })
                {
                    Assert.Contains("ddHaltedBars=0", rows[$"{asset}|{split}|{variant}-HighFirst"]["diagnostics"], StringComparison.Ordinal);
                    Assert.Contains("ddHaltedBars=0", rows[$"{asset}|{split}|{variant}-LowFirst"]["diagnostics"], StringComparison.Ordinal);
                }
            }

            Assert.DoesNotContain("ddHaltedBars=0", rows[$"{asset}|Full|Control-HighFirst"]["diagnostics"], StringComparison.Ordinal);
        }

        // 4. Table 5B: Pareto sensitivity & empirical knee semantics (Off > 0.75 > 1.00 > 1.25 and 1.50 > 1.25)
        decimal DispPerTrade(string split, string hfLbl, string lfLbl)
        {
            var h = rows[$"SOLUSDT|{split}|{hfLbl}"];
            var l = rows[$"SOLUSDT|{split}|{lfLbl}"];
            decimal d = Math.Abs(decimal.Parse(h["total_pnl"], CultureInfo.InvariantCulture) - decimal.Parse(l["total_pnl"], CultureInfo.InvariantCulture));
            return d / ((decimal.Parse(h["closed_positions"], CultureInfo.InvariantCulture) + decimal.Parse(l["closed_positions"], CultureInfo.InvariantCulture)) / 2m);
        }

        foreach (string split in new[] { "Development", "Holdout", "Full" })
        {
            decimal dOff = DispPerTrade(split, "Control-HighFirst", "Control-LowFirst");
            decimal d075 = DispPerTrade(split, "Pareto-Floor-0.75-HF", "Pareto-Floor-0.75-LF");
            decimal d100 = DispPerTrade(split, "Pareto-Floor-1.00-HF", "Pareto-Floor-1.00-LF");
            decimal d125 = DispPerTrade(split, "Guarded-HighFirst", "Guarded-LowFirst");
            decimal d150 = DispPerTrade(split, "Pareto-Floor-1.50-HF", "Pareto-Floor-1.50-LF");
            Assert.True(dOff > d075 && d075 > d100 && d100 > d125, $"Expected monotonic drop Off->1.25 on {split}");
            Assert.True(d150 > d125, $"Expected empirical knee rebound at 1.50 on {split}");
        }

        foreach ((string rowPrefix, string tickLbl, string hfLbl, string lfLbl) in new[]
        {
            ("| `0.75` (`Pareto-Floor-0.75`) |", "Pareto-Floor-0.75", "Pareto-Floor-0.75-HF", "Pareto-Floor-0.75-LF"),
            ("| `1.00` (`Pareto-Floor-1.00`) |", "Pareto-Floor-1.00", "Pareto-Floor-1.00-HF", "Pareto-Floor-1.00-LF"),
            ("| `1.50` (`Pareto-Floor-1.50`) |", "Pareto-Floor-1.50", "Pareto-Floor-1.50-HF", "Pareto-Floor-1.50-LF"),
        })
        {
            string[] cells = FindRowCells(rowPrefix);
            Assert.Equal(7, cells.Length);
            (string Split, int TrCol, int RetCol)[] map = [("Development", 1, 2), ("Holdout", 3, 4), ("Full", 5, 6)];
            foreach (var s in map)
            {
                var r = rows[$"SOLUSDT|{s.Split}|{tickLbl}"];
                Assert.Contains($"`{r["closed_positions"]}`", cells[s.TrCol], StringComparison.Ordinal);
                Assert.Contains(SignedPct(r), cells[s.RetCol], StringComparison.Ordinal);
                Assert.Contains(string.Create(CultureInfo.InvariantCulture, $"${DispPerTrade(s.Split, hfLbl, lfLbl):F2}"), cells[s.RetCol], StringComparison.Ordinal);
            }
        }

        // 5. Table 5C: 2x2 Ablation cell-by-cell
        foreach ((string rowPrefix, string csvSuffix) in new[]
        {
            ("| Off | Off (`Control`) |", "Control-TickSizePath"),
            ("| **On** | Off (`RangeOnly`) |", "Ablation-RangeOnly"),
            ("| Off | **On** (`VolCapOnly`) |", "Ablation-VolCapOnly"),
            ("| **On** | **On** (`Guarded`) |", "Guarded-TickSizePath"),
        })
        {
            string[] cells = FindRowCells(rowPrefix);
            Assert.Equal(8, cells.Length);
            Assert.Contains(SignedPct(rows[$"SOLUSDT|Development|{csvSuffix}"]), cells[2], StringComparison.Ordinal);
            Assert.Contains(SignedPct(rows[$"SOLUSDT|Holdout|{csvSuffix}"]), cells[3], StringComparison.Ordinal);
            Assert.Contains(SignedPct(rows[$"SOLUSDT|Full|{csvSuffix}"]), cells[4], StringComparison.Ordinal);
            Assert.Contains(SignedPct(rows[$"ETHUSDT|Full|{csvSuffix}"]), cells[5], StringComparison.Ordinal);
            Assert.Contains(SignedPct(rows[$"BTCUSDT|Full|{csvSuffix}"]), cells[6], StringComparison.Ordinal);
        }

        // 6. Table 5D: Capacity, Fee-Only, Isolated & Combined FillModel Slippage, and Latency cell-by-cell
        foreach ((string rowPrefix, string csvSuffix, bool checkBounded, bool checkOpen) in new[]
        {
            ("| **Capacity** | `WholeFills` / `VolShare 0.10` |", "Guarded-WholeFills", true, false),
            ("| **Capacity** | `VolShare 0.02` |", "Guarded-VolShare-0.02", true, false),
            ("| **Capacity** | `VolShare 0.005` |", "Guarded-VolShare-0.005", true, false),
            ("| **Capacity** | `VolShare 0.001` |", "Guarded-VolShare-0.001", true, false),
            ("| **Fee-Only (0 slip)** | `5 bps`", "Guarded-FeeOnly-5bps", false, false),
            ("| **Fee-Only (0 slip)** | `10 bps`", "Guarded-TickSizePath", false, false),
            ("| **Fee-Only (0 slip)** | `20 bps`", "Guarded-FeeOnly-20bps", false, false),
            ("| **Fee-Only (0 slip)** | `30 bps`", "Guarded-FeeOnly-30bps", false, false),
            ("| **FillModel (Isolated)** | `StopSlipOnly`", "Guarded-StopSlipOnly", false, false),
            ("| **FillModel (Isolated)** | `MarketSlipOnly`", "Guarded-MarketSlipOnly", false, false),
            ("| **FillModel (Isolated)** | `StrictTouchOnly`", "Guarded-StrictTouchOnly", false, false),
            ("| **FillModel (Combined)** | `StopSlip-1Tick`", "Guarded-StopSlip-1Tick", false, false),
            ("| **FillModel (Combined)** | `StrictTouch-StopSlip`", "Guarded-StrictTouch-StopSlip", false, false),
            ("| **FillModel (Stochastic)** | `ProbStopSlip-Seed42`", "Guarded-ProbStopSlip-Seed42", false, false),
            ("| **FillModel (Stochastic)** | `ProbStopSlip-Seed101`", "Guarded-ProbStopSlip-Seed101", false, false),
            ("| **Latency** | `500 ms` / `2000 ms`", "Guarded-Latency-500ms", false, true),
        })
        {
            string[] cells = FindRowCells(rowPrefix);
            Assert.Equal(6, cells.Length);
            (string Split, int Col)[] cols = [("Development", 2), ("Holdout", 3), ("Full", 4)];
            foreach (var c in cols)
            {
                var r = rows[$"SOLUSDT|{c.Split}|{csvSuffix}"];
                Assert.Contains(SignedPct(r), cells[c.Col], StringComparison.Ordinal);
                if (checkBounded)
                {
                    Assert.Contains($"`{r["bounded_fills"]}` bnd", cells[c.Col], StringComparison.Ordinal);
                }

                if (checkOpen)
                {
                    Assert.Contains($"`{r["open_positions"]}` open", cells[c.Col], StringComparison.Ordinal);
                    // Also confirm 2000ms matches 500ms
                    var r2000 = rows[$"SOLUSDT|{c.Split}|Guarded-Latency-2000ms"];
                    Assert.Equal(SignedPct(r), SignedPct(r2000));
                }
            }
        }
    }

    private static string[] SplitCsvLine(string line)
    {
        List<string> cols = [];
        bool inQuotes = false;
        int start = 0;
        for (int i = 0; i < line.Length; i++)
        {
            if (line[i] == '"')
            {
                inQuotes = !inQuotes;
            }
            else if (line[i] == ',' && !inQuotes)
            {
                cols.Add(line[start..i].Trim('"'));
                start = i + 1;
            }
        }

        cols.Add(line[start..].Trim('"'));
        return cols.ToArray();
    }

    [Fact]
    public void Plugin_implements_IPlugin_contract_cleanly()
    {
        IPlugin plugin = new PathGuardedBracketPlugin();
        Assert.Equal("kangmochi.path-guarded-bracket", plugin.Id);
        Assert.False(string.IsNullOrWhiteSpace(plugin.Version));
    }
}
