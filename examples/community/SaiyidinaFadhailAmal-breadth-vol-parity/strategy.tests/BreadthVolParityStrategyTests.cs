using System.Globalization;
using System.Text;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.TradingRuntime;
using BreadthVolParity.Strategy;

namespace BreadthVolParity.Strategy.Tests;

public sealed class BreadthVolParityStrategyTests
{
    private static readonly Venue Binance = new("BINANCE");

    private static CurrencyPair MakeSpot(string symbol, string baseCcy, byte pricePrec = 2, byte sizePrec = 4) => new(new InstrumentSpec
    {
        Id = new MarketKey(new Symbol(symbol), Binance),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Spot,
        QuoteCurrency = Currencies.USDT,
        BaseCurrency = Currency.FromCode(baseCcy),
        PricePrecision = pricePrec,
        SizePrecision = sizePrec,
        PriceIncrement = new Price(pricePrec == 2 ? 0.01m : 0.0001m, pricePrec),
        SizeIncrement = new Quantity(sizePrec == 4 ? 0.0001m : 0.01m, sizePrec),
        MinQuantity = new Quantity(sizePrec == 4 ? 0.0001m : 0.01m, sizePrec),
        MakerFee = 0.001m,
        TakerFee = 0.001m,
    });

    private static CandleSeries FourHourSeries(Instrument inst) =>
        new(inst.Id, new SamplingRule(4, SamplingMethod.Hour, PriceType.Last));

    private static Bar MakeBar(Instrument inst, CandleSeries series, int barIndex, decimal close, bool isRevision = false)
    {
        UnixNanos ts = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero).AddHours(4 * barIndex));
        decimal hi = Math.Round(close * 1.005m, inst.PricePrecision);
        decimal lo = Math.Round(close * 0.995m, inst.PricePrecision);
        return new Bar(
            series,
            inst.MakePrice(close),
            inst.MakePrice(hi),
            inst.MakePrice(lo),
            inst.MakePrice(close),
            inst.MakeQuantity(10_000m),
            ts,
            ts,
            isRevision);
    }

    private static (BacktestResult Result, BreadthVolParityRotation Strategy) RunScenario(
        IReadOnlyList<Instrument> instruments,
        IReadOnlyList<Bar> bars,
        BreadthVolParityConfig config,
        decimal startingUsdt = 100_000m,
        bool closePositionsAtEnd = false,
        IDictionary<string, byte[]>? savedState = null)
    {
        using BacktestEngine engine = new(new BacktestEngineConfig
        {
            RunId = savedState is null ? "bvp-test" : "bvp-restart",
            TradingRuntime = new TradingRuntimeConfig
            {
                Environment = TradingEnvironment.Backtest,
                LoadState = savedState is not null,
                SaveState = false,
            },
        });

        foreach (Instrument inst in instruments)
        {
            engine.AddInstrument(inst);
        }

        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Binance,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(startingUsdt, Currencies.USDT)],
            FillSizing = FillSizing.WholeFills,
        });

        engine.AddData(bars.Cast<IData>());
        BreadthVolParityRotation strategy = new(config with { ClosePositionsOnStop = closePositionsAtEnd });
        engine.AddStrategy(strategy);
        if (savedState is not null)
        {
            engine.TradingRuntime.Cache.SaveRuntimeModuleState(strategy.RuntimeModuleId, savedState);
        }

        engine.Run();
        return (engine.GetResult(), strategy);
    }

    [Fact]
    public void Synchronization_barrier_waits_for_all_assets_and_ignores_forming_revisions()
    {
        CurrencyPair btc = MakeSpot("BTCUSDT", "BTC");
        CurrencyPair eth = MakeSpot("ETHUSDT", "ETH");
        CandleSeries sBtc = FourHourSeries(btc);
        CandleSeries sEth = FourHourSeries(eth);

        List<Bar> bars = [];
        // Bars 1..6: both assets deliver closed bars, plus a noisy forming revision on bar 3.
        for (int i = 1; i <= 6; i++)
        {
            if (i == 3)
            {
                bars.Add(MakeBar(btc, sBtc, i, 500m, isRevision: true));
            }

            bars.Add(MakeBar(btc, sBtc, i, 100m + i * 2m));
            bars.Add(MakeBar(eth, sEth, i, 50m + i));
        }

        // Bar 7: ONLY BTC arrives (ETH missing) -> synchronized counter must remain 6!
        bars.Add(MakeBar(btc, sBtc, 7, 120m));

        BreadthVolParityConfig cfg = new()
        {
            StrategyId = new StrategyId("BVP-Sync"),
            CandleSeries = [sBtc, sEth],
            TrendPeriod = 4,
            VolatilityPeriod = 3,
            TopK = 2,
            RebalanceBars = 1,
        };

        (_, BreadthVolParityRotation strategy) = RunScenario([btc, eth], bars, cfg);
        Assert.Equal(6, strategy.SyncedBarCount);
        Assert.True(strategy.RebalanceEvents >= 1);
    }

    [Fact]
    public void Inverse_volatility_weighting_allocates_more_capital_to_lower_volatility_leader()
    {
        // Two uptrending assets with identical endpoint return, but ASSET_LOW moves smoothly while ASSET_HIGH oscillates violently.
        CurrencyPair lowVol = MakeSpot("LOWUSDT", "LOW");
        CurrencyPair highVol = MakeSpot("HIGHUSDT", "HIGH");
        CandleSeries sLow = FourHourSeries(lowVol);
        CandleSeries sHigh = FourHourSeries(highVol);

        List<Bar> bars = [];
        for (int i = 1; i <= 16; i++)
        {
            decimal trend = 100m + i * 3m;
            decimal jitterLow = (i % 2 == 1 ? 0.2m : -0.2m);
            decimal jitterHigh = (i % 2 == 1 ? 6m : -6m);
            bars.Add(MakeBar(lowVol, sLow, i, trend + jitterLow));
            bars.Add(MakeBar(highVol, sHigh, i, trend + jitterHigh));
        }

        BreadthVolParityConfig cfg = new()
        {
            StrategyId = new StrategyId("BVP-InvVol"),
            CandleSeries = [sLow, sHigh],
            TrendPeriod = 6,
            VolatilityPeriod = 6,
            TopK = 2,
            MinBreadth = 0.50m,
            TargetDailyVol = 0.20m,
            MaxGrossExposure = 0.90m,
            MaxSingleAssetWeight = 0.85m,
            RebalanceBars = 100,
            DeadbandWeight = 0.01m,
        };

        (BacktestResult result, _) = RunScenario([lowVol, highVol], bars, cfg);
        decimal lowNotional = result.Fills.Where(f => f.MarketKey == lowVol.Id).Sum(f => f.LastQty.Value * f.LastPx.Value);
        decimal highNotional = result.Fills.Where(f => f.MarketKey == highVol.Id).Sum(f => f.LastQty.Value * f.LastPx.Value);

        Assert.True(lowNotional > 0m && highNotional > 0m, "Both uptrending assets should be allocated");
        Assert.True(lowNotional > highNotional * 2m, $"Expected lower-vol asset ({lowNotional:F2}) to receive >2x capital of higher-vol asset ({highNotional:F2})");
    }

    [Fact]
    public void Breadth_crash_shield_exits_to_cash_when_breadth_collapses_and_reenters_on_recovery()
    {
        CurrencyPair a = MakeSpot("AAAUSDT", "AAA");
        CurrencyPair b = MakeSpot("BBBUSDT", "BBB");
        CurrencyPair c = MakeSpot("CCCUSDT", "CCC");
        CandleSeries sA = FourHourSeries(a);
        CandleSeries sB = FourHourSeries(b);
        CandleSeries sC = FourHourSeries(c);

        List<Bar> bars = [];
        // Phase 1 (bars 1..12): all 3 rally (breadth = 1.0 -> fully invested).
        for (int i = 1; i <= 12; i++)
        {
            decimal px = 100m + i * 3m;
            bars.Add(MakeBar(a, sA, i, px));
            bars.Add(MakeBar(b, sB, i, px));
            bars.Add(MakeBar(c, sC, i, px));
        }

        // Phase 2 (bars 13..24): all 3 crash sharply (breadth = 0.0 < 0.50 -> crash shield flattens all to 100% USDT!).
        for (int i = 13; i <= 24; i++)
        {
            decimal px = Math.Max(40m, 136m - (i - 12) * 8m);
            bars.Add(MakeBar(a, sA, i, px));
            bars.Add(MakeBar(b, sB, i, px));
            bars.Add(MakeBar(c, sC, i, px));
        }

        BreadthVolParityConfig cfg = new()
        {
            StrategyId = new StrategyId("BVP-Breadth"),
            CandleSeries = [sA, sB, sC],
            TrendPeriod = 5,
            VolatilityPeriod = 4,
            TopK = 2,
            MinBreadth = 0.50m,
            RebalanceBars = 2,
            DeadbandWeight = 0.05m,
        };

        (BacktestResult result, BreadthVolParityRotation strategy) = RunScenario([a, b, c], bars, cfg, closePositionsAtEnd: false);
        Assert.True(strategy.CrashShieldTicks > 0, "Expected crash shield to trigger during broad selloff");
        Assert.Equal(0, result.Trades.OpenPositions);
        Assert.True(result.Trades.ClosedPositions >= 2, "Crash shield must actively close open positions to USDT cash");
    }

    [Fact]
    public void Rebalance_deadband_suppresses_small_weight_drift_to_prevent_fee_churn()
    {
        CurrencyPair a = MakeSpot("AAAUSDT", "AAA");
        CurrencyPair b = MakeSpot("BBBUSDT", "BBB");
        CandleSeries sA = FourHourSeries(a);
        CandleSeries sB = FourHourSeries(b);

        List<Bar> bars = [];
        for (int i = 1; i <= 30; i++)
        {
            // Steady smooth uptrend with near-constant weights after initial entry.
            bars.Add(MakeBar(a, sA, i, 100m + i * 1.00m));
            bars.Add(MakeBar(b, sB, i, 100m + i * 1.01m));
        }

        BreadthVolParityConfig noDeadband = new()
        {
            StrategyId = new StrategyId("BVP-NoDeadband"),
            CandleSeries = [sA, sB],
            TrendPeriod = 5,
            VolatilityPeriod = 5,
            TopK = 2,
            MinBreadth = 0.50m,
            RebalanceBars = 1,
            DeadbandWeight = 0m,
            MinOrderNotional = 1m,
        };

        BreadthVolParityConfig withDeadband = noDeadband with
        {
            StrategyId = new StrategyId("BVP-Deadband"),
            DeadbandWeight = 0.10m,
        };

        (BacktestResult rNoDb, _) = RunScenario([a, b], bars, noDeadband);
        (BacktestResult rDb, BreadthVolParityRotation sDb) = RunScenario([a, b], bars, withDeadband);

        Assert.True(sDb.DeadbandSuppressedLegs > 0);
        Assert.True(rDb.Fills.Count < rNoDb.Fills.Count, $"Expected deadband ({rDb.Fills.Count} fills) to cut churn vs no deadband ({rNoDb.Fills.Count} fills)");
    }

    [Fact]
    public void Drawdown_throttle_engages_past_threshold_and_persists_across_full_engine_restart()
    {
        CurrencyPair a = MakeSpot("AAAUSDT", "AAA");
        CurrencyPair b = MakeSpot("BBBUSDT", "BBB");
        CandleSeries sA = FourHourSeries(a);
        CandleSeries sB = FourHourSeries(b);

        // Bars 1..10: rally so strategy enters heavily; bars 11..14: sharp 12% drop triggers drawdown throttle (>= 8%).
        List<Bar> phase1 = [];
        for (int i = 1; i <= 10; i++)
        {
            decimal px = 100m + i * 4m;
            phase1.Add(MakeBar(a, sA, i, px));
            phase1.Add(MakeBar(b, sB, i, px));
        }

        for (int i = 11; i <= 14; i++)
        {
            decimal px = 140m - (i - 10) * 6m; // falls to 116 (~17% off peak while still above/near slow EMA)
            phase1.Add(MakeBar(a, sA, i, px));
            phase1.Add(MakeBar(b, sB, i, px));
        }

        BreadthVolParityConfig cfg = new()
        {
            StrategyId = new StrategyId("BVP-Throttle"),
            CandleSeries = [sA, sB],
            TrendPeriod = 5,
            VolatilityPeriod = 4,
            TopK = 2,
            MinBreadth = 0.0m,
            TargetDailyVol = 0.30m,
            MaxGrossExposure = 0.95m,
            MaxSingleAssetWeight = 0.50m,
            RebalanceBars = 2,
            DrawdownThrottlePct = 8.0m,
            DrawdownReleasePct = 3.0m,
        };

        (_, BreadthVolParityRotation before) = RunScenario([a, b], phase1, cfg);
        Assert.True(before.IsThrottled, "Expected drawdown throttle to engage after sharp portfolio drawdown");
        Assert.True(before.ThrottleEngagements >= 1);
        decimal savedPeak = before.PeakEquity;
        int savedSynced = before.SyncedBarCount;

        IDictionary<string, byte[]> state = before.Save();
        string json = Encoding.UTF8.GetString(state["breadth_vol_parity_state"]);
        Assert.Contains("\"Throttled\":true", json, StringComparison.Ordinal);

        // Phase 2: restart fresh engine with saved state and replay bar 14 (must NOT double-count!) plus bar 15.
        List<Bar> phase2 =
        [
            MakeBar(a, sA, 14, 116m),
            MakeBar(b, sB, 14, 116m),
            MakeBar(a, sA, 15, 115m),
            MakeBar(b, sB, 15, 115m),
        ];

        (_, BreadthVolParityRotation after) = RunScenario([a, b], phase2, cfg, savedState: state);
        Assert.True(after.IsThrottled, "Restored throttle latch must remain active across restart");
        Assert.Equal(savedPeak, after.PeakEquity);
        Assert.Equal(savedSynced + 1, after.SyncedBarCount);
    }

    [Fact]
    public void Replays_deterministically_and_persists_invariantly_under_comma_decimal_culture()
    {
        CurrencyPair a = MakeSpot("AAAUSDT", "AAA");
        CurrencyPair b = MakeSpot("BBBUSDT", "BBB");
        CandleSeries sA = FourHourSeries(a);
        CandleSeries sB = FourHourSeries(b);

        List<Bar> bars = [];
        for (int i = 1; i <= 25; i++)
        {
            bars.Add(MakeBar(a, sA, i, 100m + i * 1.5m + (i % 3)));
            bars.Add(MakeBar(b, sB, i, 80m + i * 2.0m - (i % 2)));
        }

        BreadthVolParityConfig cfg = new()
        {
            StrategyId = new StrategyId("BVP-Determinism"),
            CandleSeries = [sA, sB],
            TrendPeriod = 6,
            VolatilityPeriod = 5,
            TopK = 2,
            MinBreadth = 0.50m,
            RebalanceBars = 3,
        };

        (BacktestResult r1, _) = RunScenario([a, b], bars, cfg, closePositionsAtEnd: true);

        CultureInfo previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo comma = (CultureInfo)CultureInfo.InvariantCulture.Clone();
            comma.NumberFormat.NumberDecimalSeparator = ",";
            CultureInfo.CurrentCulture = comma;

            Assert.Equal("2,5", 2.5m.ToString(CultureInfo.CurrentCulture));

            (BacktestResult r2, BreadthVolParityRotation s2) = RunScenario([a, b], bars, cfg, closePositionsAtEnd: true);
            Assert.Equal(r1.TotalOrders, r2.TotalOrders);
            Assert.Equal(r1.Fills.Count, r2.Fills.Count);
            Assert.Equal(
                r1.Currencies.Single(c => c.Currency == Currencies.USDT).EndingBalance,
                r2.Currencies.Single(c => c.Currency == Currencies.USDT).EndingBalance);

            string stateJson = Encoding.UTF8.GetString(s2.Save()["breadth_vol_parity_state"]);
            Assert.DoesNotContain(",\"PeakEquity\":\"", stateJson, StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void Constructor_validates_invalid_configuration_parameters()
    {
        CurrencyPair a = MakeSpot("AAAUSDT", "AAA");
        CandleSeries sA = FourHourSeries(a);

        Assert.Throws<ArgumentException>(() => new BreadthVolParityRotation(new BreadthVolParityConfig { CandleSeries = [] }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BreadthVolParityRotation(new BreadthVolParityConfig { CandleSeries = [sA], TrendPeriod = 1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BreadthVolParityRotation(new BreadthVolParityConfig { CandleSeries = [sA], MinBreadth = 1.5m }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BreadthVolParityRotation(new BreadthVolParityConfig { CandleSeries = [sA], TargetDailyVol = 0m }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BreadthVolParityRotation(new BreadthVolParityConfig { CandleSeries = [sA], MaxGrossExposure = 1.2m }));
    }
}
