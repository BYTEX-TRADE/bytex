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

    private static List<Bar> BuildCompressionWithAmbiguousBreakout(decimal wideBarVol = 500m, bool includePriorWideShock = false)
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
            if (includePriorWideShock && i == 25)
            {
                bars.Add(MakeBar(i, px, px + 2.25m, px - 2.25m, px, 500m));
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
        int maxWalkSteps = 10_000)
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
        CompressionRatioMax = 0.95m,
        BreakoutLookback = 5,
        ContextWindow = 10,
        EntryBufferAtr = 0.05m,
        EntryLimitCapAtr = 0.50m,
        StopAtrMultiple = 1.00m,
        TargetAtrMultiple = 1.50m,
        EntryExpiryBars = 6,
        MaxHoldBars = 12,
        EnableRangeFragilityGate = rangeGate,
        EnableVolumeBudgetCap = volCap,
        MinBracketToRecentMaxRange = 1.25m,
        MinLegToMedianRange = 1.50m,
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
        // P0.1 invariant test: entry requests 20 SOL, bar 27 has volume=100 & BarVolumeShare=0.10 => only 10 SOL fills.
        // Strategy MUST cancel remaining 10 SOL immediately so OCO StopLoss activates at 10 SOL and stops out on bar 28!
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

        // Bar 27: fills only 10 of 20 SOL (Vol=100 * 0.10 = 10 SOL budget)
        bars.Add(MakeBar(27, px, px + 0.30m, px - 0.05m, px + 0.25m, 100m));
        // Bar 28: sharp drop straight through SL -> MUST trigger activated StopMarket exit immediately (NOT wait 12 bars!)
        bars.Add(MakeBar(28, px + 0.25m, px + 0.30m, px - 5.00m, px - 4.50m, 500m));
        bars.Add(MakeBar(29, px - 4.50m, px - 4.40m, px - 4.60m, px - 4.50m, 500m));

        PathGuardedBracketConfig cfg = SmallTestConfig(rangeGate: false, volCap: false, fixedQty: 20m) with { MaxHoldBars = 48 };
        var (res, _, strat) = RunTest(bars, cfg, BarExecutionMode.TickSizePath, FillSizing.AvailableSize, 0.10m);

        Assert.True(strat.PartialEntriesCanceled >= 1);
        Assert.Equal(0, strat.TimeStoppedPositions); // Closed by activated SL, never left naked until time-stop!
        Assert.True(res.Participation.BoundedFills >= 1);
        Assert.Single(res.Positions);
        Assert.Equal(10m, res.Positions[0].PeakQuantity.Value);
        Assert.Contains(res.Orders, o => o.Type == OrderType.StopMarket && o.Status == OrderStatus.Filled && o.Quantity.Value == 10m);
    }

    [Fact]
    public void Worst_case_limit_cap_sizing_keeps_stop_loss_within_risk_budget()
    {
        // Verify risk sizing uses (limitCap - stopLoss) so even if entry fills at limitCap, realized stop loss <= 1% equity (+ fees).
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

        // Bar 27 gaps open above trigger but below limitCap, then bar 28 drops through SL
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
        // Gross price loss from entry to SL must stay strictly <= 1% of $100,000 ($1,000) + 1 tick rounding slack
        Assert.True(grossLoss <= 1_010m, $"Expected stop loss <= $1,010, got {grossLoss}");
    }

    [Fact]
    public async Task Clean_rebuild_catalog_runs_backtest_json_without_hardcoded_revision()
    {
        // P0.2 integration test: build a brand-new Parquet snapshot in a temp dir and load backtest.json with zero revision pin.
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

            // Read the shipped backtest.json and confirm it has NO hardcoded catalogRevision
            string strategyDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
            string backtestPath = Path.Combine(strategyDir, "backtest.json");
            string json = await File.ReadAllTextAsync(backtestPath);
            BacktestRunConfig? parsed = JsonSerializer.Deserialize<BacktestRunConfig>(json, BytexJson.Options);
            Assert.NotNull(parsed);
            Assert.Null(parsed!.Data[0].CatalogRevision);

            // Re-point catalogPath to the freshly built temp snapshot and run via BacktestNode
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
    public void Causal_range_gate_skips_setup_after_prior_wide_shock_bar()
    {
        List<Bar> bars = BuildCompressionWithAmbiguousBreakout(includePriorWideShock: true);

        var (control, _, ctrlStrat) = RunTest(bars, SmallTestConfig(rangeGate: false, volCap: false, fixedQty: 10m), BarExecutionMode.TickSizePath);
        var (guarded, _, guardStrat) = RunTest(bars, SmallTestConfig(rangeGate: true, volCap: false, fixedQty: 10m), BarExecutionMode.TickSizePath);

        Assert.True(ctrlStrat.BracketsSubmitted >= 1);
        Assert.True(guardStrat.SkippedByRangeGate >= 1);
        Assert.True(guarded.Fills.Count < control.Fills.Count);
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
    public void Plugin_implements_IPlugin_contract_cleanly()
    {
        IPlugin plugin = new PathGuardedBracketPlugin();
        Assert.Equal("kangmochi.path-guarded-bracket", plugin.Id);
        Assert.False(string.IsNullOrWhiteSpace(plugin.Version));
    }
}
