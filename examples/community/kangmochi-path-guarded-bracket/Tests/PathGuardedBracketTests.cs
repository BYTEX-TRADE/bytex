using System.Globalization;
using System.Text.Json.Nodes;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Kangmochi.PathGuardedBracket;
using Xunit;

namespace Kangmochi.PathGuardedBracket.Tests;

public sealed class PathGuardedBracketTests
{
    private static readonly Venue TestVenue = new("SIM");
    private static readonly MarketKey TestMarket = new(new Symbol("SOLUSDT"), TestVenue);
    private static readonly CandleSeries TestSeries = new(TestMarket, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));

    private static CurrencyPair MakeSol() => new(new InstrumentSpec
    {
        Id = TestMarket,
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

    private static Bar MakeBar(int idx, decimal o, decimal h, decimal l, decimal c, decimal vol)
    {
        UnixNanos ts = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero).AddHours(idx + 1));
        return new Bar(TestSeries, new Price(o, 2), new Price(h, 2), new Price(l, 2), new Price(c, 2), new Quantity(vol, 3), ts, ts);
    }

    /// <summary>
    /// Builds a deterministic sequence: gentle uptrend + volatility compression, followed by
    /// an ambiguous breakout bar that spans entry, stop-loss, and take-profit inside one bar.
    /// </summary>
    private static List<Bar> BuildCompressionWithAmbiguousBreakout(decimal wideBarVol = 500m, bool includePriorWideShock = false)
    {
        List<Bar> bars = [];
        decimal px = 100.00m;
        // 15 warm-up bars with moderate volatility (range ~2.00) to push slow ATR up
        for (int i = 0; i < 15; i++)
        {
            decimal next = px + 0.10m;
            bars.Add(MakeBar(i, px, px + 1.20m, px - 0.80m, next, 500m));
            px = next;
        }

        // 12 tight compression bars (range ~0.40, strictly flat highs so no premature breakout before bar 27)
        for (int i = 15; i < 27; i++)
        {
            if (includePriorWideShock && i == 25)
            {
                // Single prior shock bar with wide range (4.50) inside ContextWindow=10 to trip the causal fragility gate!
                bars.Add(MakeBar(i, px, px + 2.25m, px - 2.25m, px, 500m));
                continue;
            }

            bars.Add(MakeBar(i, px, px + 0.15m, px - 0.15m, px, 500m));
        }

        // Bar 27: triggers StopLimit entry above recent high AND sweeps both TP and SL in the same bar.
        // High is closer to Open than Low so OhlcPath visits High first (phantom price improvement vs TickSizePath),
        // while HighFirst vs LowFirst diverge sharply on the same bar!
        bars.Add(MakeBar(27, px, px + 3.00m, px - 4.00m, px - 0.10m, wideBarVol));

        // Bar 28: calm follow-up bar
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
        return (result, ex, strategy);
    }

    private static PathGuardedBracketConfig SmallTestConfig(bool gate = false, decimal? fixedQty = 10m) => new()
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
        EnableFragilityGate = gate,
        MinBracketToRecentMaxRange = 1.25m,
        MinLegToMedianRange = 1.50m,
        MaxBarVolumeFraction = 0.04m,
        FixedQuantityOverride = fixedQty,
    };

    [Fact]
    public void Five_bar_execution_modes_diverge_on_ambiguous_resting_bracket()
    {
        List<Bar> bars = BuildCompressionWithAmbiguousBreakout();
        PathGuardedBracketConfig cfg = SmallTestConfig(gate: false, fixedQty: 10m);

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
        Assert.NotEqual(pnlOhlc, pnlTick); // TickSizePath removes phantom corner-jump price improvement
        Assert.True(pnlOhlc > pnlTick); // OhlcPath corner-jump inflates TP fill vs TickSizePath exact maker TP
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

        // Bar 27 triggers entry StopLimit above recent high without hitting SL or TP yet
        bars.Add(MakeBar(27, px, px + 0.30m, px - 0.05m, px + 0.25m, 500m));
        // Bar 28 spans BOTH TakeProfit above and StopLoss below -> pure HighFirst vs LowFirst divergence!
        bars.Add(MakeBar(28, px + 0.25m, px + 3.00m, px - 3.00m, px + 0.20m, 500m));
        bars.Add(MakeBar(29, px + 0.20m, px + 0.25m, px + 0.15m, px + 0.20m, 500m));

        PathGuardedBracketConfig cfg = SmallTestConfig(gate: false, fixedQty: 10m);
        var (highFirst, _, _) = RunTest(bars, cfg, BarExecutionMode.HighFirst, FillSizing.WholeFills, null);
        var (lowFirst, _, _) = RunTest(bars, cfg, BarExecutionMode.LowFirst, FillSizing.WholeFills, null);

        decimal pnlHigh = highFirst.Currencies.First(c => c.Currency == Currencies.USDT).TotalPnl;
        decimal pnlLow = lowFirst.Currencies.First(c => c.Currency == Currencies.USDT).TotalPnl;

        Assert.True(pnlHigh > 0m);
        Assert.True(pnlLow < 0m);
        Assert.NotEqual(pnlHigh, pnlLow);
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

        // Enter on bar 27, get stopped out sharply on bar 28, then calm uptrend again
        bars.Add(MakeBar(27, px, px + 0.30m, px - 0.05m, px + 0.25m, 500m));
        bars.Add(MakeBar(28, px + 0.25m, px + 0.30m, px - 5.00m, px - 4.50m, 500m));
        for (int i = 29; i < 40; i++)
        {
            bars.Add(MakeBar(i, px + 0.50m, px + 0.60m, px + 0.40m, px + 0.55m, 500m));
        }

        // Ultra-tight 0.01% max drawdown triggers halt immediately after first stop-out loss
        PathGuardedBracketConfig cfg = SmallTestConfig(gate: false, fixedQty: 50m) with { MaxDrawdownFraction = 0.0001m };
        var (_, _, strat) = RunTest(bars, cfg, BarExecutionMode.LowFirst, FillSizing.WholeFills, null);

        Assert.True(strat.DrawdownHaltedBars >= 1);
    }

    [Fact]
    public void Tight_max_bar_walk_steps_reports_bars_not_walked_and_applied_capability()
    {
        List<Bar> bars = BuildCompressionWithAmbiguousBreakout();
        PathGuardedBracketConfig cfg = SmallTestConfig(gate: false, fixedQty: 10m);

        var (bounded, ex, _) = RunTest(bars, cfg, BarExecutionMode.TickSizePath, FillSizing.WholeFills, null, maxWalkSteps: 50);

        Assert.True(ex.BarsNotWalked > 0);
        Assert.Contains(SimulationCapabilities.BarWalkBounded, bounded.Applied);
    }

    [Fact]
    public void Single_bar_volume_share_bounds_same_bar_bracket_fills()
    {
        // Bar 25 has volume=100; BarVolumeShare=0.10 => 10 SOL total bar budget.
        // Trade qty=8 SOL consumes 8 SOL on entry, leaving only 2 SOL for same-bar exit -> BoundedFills >= 1.
        List<Bar> bars = BuildCompressionWithAmbiguousBreakout(wideBarVol: 100m);
        PathGuardedBracketConfig cfg = SmallTestConfig(gate: false, fixedQty: 8m);

        var (whole, _, _) = RunTest(bars, cfg, BarExecutionMode.HighFirst, FillSizing.WholeFills, null);
        var (bounded, _, _) = RunTest(bars, cfg, BarExecutionMode.HighFirst, FillSizing.AvailableSize, 0.10m);

        Assert.Equal(0, whole.Participation.BoundedFills);
        Assert.True(bounded.Participation.BoundedFills >= 1);
        Assert.Contains(SimulationCapabilities.PartialFills, bounded.Applied);
    }

    [Fact]
    public void Causal_fragility_gate_skips_setup_after_prior_wide_shock_bar()
    {
        List<Bar> bars = BuildCompressionWithAmbiguousBreakout(includePriorWideShock: true);

        var (control, _, ctrlStrat) = RunTest(bars, SmallTestConfig(gate: false, fixedQty: 10m), BarExecutionMode.TickSizePath);
        var (guarded, _, guardStrat) = RunTest(bars, SmallTestConfig(gate: true, fixedQty: 10m), BarExecutionMode.TickSizePath);

        Assert.True(ctrlStrat.BracketsSubmitted >= 1);
        Assert.True(guardStrat.SkippedByFragilityGate >= 1);
        Assert.True(guarded.Fills.Count < control.Fills.Count);
    }

    [Fact]
    public void Causal_volume_guard_caps_order_size_using_only_prior_median_volume()
    {
        List<Bar> bars = BuildCompressionWithAmbiguousBreakout(wideBarVol: 500m);
        // Median prior bar volume is 500 -> 4% cap = 20 SOL. Ask for fixed 50 SOL -> must be capped to 20 SOL.
        var (res, _, strat) = RunTest(bars, SmallTestConfig(gate: true, fixedQty: 50m), BarExecutionMode.TickSizePath, FillSizing.WholeFills, null);

        Assert.True(strat.CappedByVolumeGuard >= 1);
        Assert.All(res.Orders, o => Assert.True(o.Quantity.Value <= 20m));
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

        for (int i = 15; i < 25; i++)
        {
            bars.Add(MakeBar(i, px, px + 0.2m, px - 0.15m, px + 0.02m, 500m));
            px += 0.02m;
        }

        // Trigger entry on bar 25 without hitting SL or TP, then drift sideways for 15 bars
        bars.Add(MakeBar(25, px, px + 0.55m, px - 0.05m, px + 0.45m, 500m));
        px += 0.45m;
        for (int i = 26; i < 42; i++)
        {
            bars.Add(MakeBar(i, px, px + 0.10m, px - 0.10m, px, 500m));
        }

        PathGuardedBracketConfig cfg = SmallTestConfig(gate: false, fixedQty: 5m) with { MaxHoldBars = 4, StopAtrMultiple = 5m, TargetAtrMultiple = 5m };
        var (_, _, strat) = RunTest(bars, cfg, BarExecutionMode.TickSizePath, FillSizing.WholeFills, null);

        Assert.True(strat.TimeStoppedPositions >= 1);
    }

    [Fact]
    public void Custom_performance_statistics_are_populated_in_result_and_json()
    {
        List<Bar> bars = BuildCompressionWithAmbiguousBreakout();
        var (res, _, _) = RunTest(bars, SmallTestConfig(gate: false, fixedQty: 10m), BarExecutionMode.TickSizePath, FillSizing.WholeFills, null);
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
            engine.AddStrategy(new PathGuardedBracketStrategy(SmallTestConfig(gate: false, fixedQty: 10m)));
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
            var (res, _, strat) = RunTest(bars, SmallTestConfig(gate: false, fixedQty: 10m), BarExecutionMode.TickSizePath);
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
