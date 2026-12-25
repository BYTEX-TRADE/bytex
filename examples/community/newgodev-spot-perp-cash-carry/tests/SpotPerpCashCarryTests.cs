using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Xunit;

namespace Newgodev.Strategies.SpotPerpCashCarry.Tests;

public sealed class SpotPerpCashCarryTests
{
    private static readonly Venue Binance = new("BINANCE");
    private static readonly MarketKey BtcSpot = MarketKey.Parse("bx-market:v2/BINANCE/BTCUSDT");
    private static readonly MarketKey BtcPerp = MarketKey.Parse("bx-market:v2/BINANCE/BTCUSDT-PERP");
    private static readonly MarketKey EthSpot = MarketKey.Parse("bx-market:v2/BINANCE/ETHUSDT");
    private static readonly MarketKey EthPerp = MarketKey.Parse("bx-market:v2/BINANCE/ETHUSDT-PERP");
    private static readonly CandleSeries BtcSpotSeries = CandleSeries.Parse("bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider");
    private static readonly CandleSeries BtcPerpSeries = CandleSeries.Parse("bx-candle:v2/BINANCE/BTCUSDT-PERP/hour/4/last/provider");
    private static readonly CandleSeries EthSpotSeries = CandleSeries.Parse("bx-candle:v2/BINANCE/ETHUSDT/hour/4/last/provider");
    private static readonly CandleSeries EthPerpSeries = CandleSeries.Parse("bx-candle:v2/BINANCE/ETHUSDT-PERP/hour/4/last/provider");

    private static CurrencyPair MakeSpot(MarketKey key, string rawSymbol, decimal sizeStep = 0.0001m, byte sizePrecision = 4) => new(new InstrumentSpec
    {
        Id = key,
        RawSymbol = new Symbol(rawSymbol),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Spot,
        BaseCurrency = Currency.FromCode(rawSymbol.Replace("USDT", string.Empty, StringComparison.Ordinal)),
        QuoteCurrency = Currencies.USDT,
        SettlementCurrency = Currencies.USDT,
        PricePrecision = 2,
        SizePrecision = sizePrecision,
        PriceIncrement = new Price(0.01m, 2),
        SizeIncrement = new Quantity(sizeStep, sizePrecision),
        MinQuantity = new Quantity(sizeStep, sizePrecision),
        MinNotional = new Money(5m, Currencies.USDT),
        MakerFee = 0.0010m,
        TakerFee = 0.0010m,
        MarginInit = 0m,
        MarginMaint = 0m,
    });

    private static CryptoPerpetual MakePerp(MarketKey key, string rawSymbol, decimal sizeStep = 0.001m, byte sizePrecision = 3) => new(new InstrumentSpec
    {
        Id = key,
        RawSymbol = new Symbol(rawSymbol),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Swap,
        BaseCurrency = Currency.FromCode(rawSymbol.Replace("USDT", string.Empty, StringComparison.Ordinal)),
        QuoteCurrency = Currencies.USDT,
        SettlementCurrency = Currencies.USDT,
        PricePrecision = 2,
        SizePrecision = sizePrecision,
        PriceIncrement = new Price(0.01m, 2),
        SizeIncrement = new Quantity(sizeStep, sizePrecision),
        MinQuantity = new Quantity(sizeStep, sizePrecision),
        MinNotional = new Money(5m, Currencies.USDT),
        MakerFee = 0.0002m,
        TakerFee = 0.0005m,
        MarginInit = 0.05m,
        MarginMaint = 0.025m,
        MaxLeverage = 20m,
    });

    [Fact]
    public void DecimalSqrt_and_UpdateEma_match_exact_decimal_values()
    {
        Assert.Equal(0m, CashCarryMath.ComputeDecimalSqrt(0m));
        Assert.Equal(0m, CashCarryMath.ComputeDecimalSqrt(-9m));
        Assert.True(Math.Abs(CashCarryMath.ComputeDecimalSqrt(25m) - 5m) < 1e-15m);
        Assert.True(Math.Abs(CashCarryMath.ComputeDecimalSqrt(0.0001m) - 0.01m) < 1e-15m);

        decimal? ema = null;
        ema = CashCarryMath.UpdateEma(ema, 0.0001m, 9);
        Assert.Equal(0.0001m, ema);
        ema = CashCarryMath.UpdateEma(ema, 0.0006m, 9);
        Assert.Equal(0.0002m, ema);
    }

    [Fact]
    public void ComputeBasis_and_BasisStats_measure_contango_backwardation_and_zscore()
    {
        Assert.Equal(0.0020m, CashCarryMath.ComputeBasis(50_000m, 50_100m));
        Assert.Equal(-0.0010m, CashCarryMath.ComputeBasis(50_000m, 49_950m));
        Assert.Equal(0m, CashCarryMath.ComputeBasis(0m, 50_000m));

        Assert.False(CashCarryMath.ComputeBasisStats([0.001m, 0.002m]).IsValid);

        decimal[] history = [0.0005m, 0.0005m, 0.0005m, 0.0015m, 0.0015m, 0.0015m];
        BasisStats stats = CashCarryMath.ComputeBasisStats(history);
        Assert.True(stats.IsValid);
        Assert.Equal(0.0010m, stats.RollingMean);
        Assert.True(Math.Abs(stats.RollingStd - 0.0005m) < 1e-12m);
        Assert.True(Math.Abs(stats.ZScore - 1.0m) < 1e-9m);
    }

    [Fact]
    public void ExpectedNetEdge_amortizes_funding_contango_credit_and_full_roundtrip_fees()
    {
        // 0.0001/8h * 3/day * 21 days = 0.0063; +0.0010 contango * 0.5 = +0.0005; - 0.0030 fees = +0.0038.
        decimal contangoEdge = CashCarryMath.ComputeExpectedNetEdge(0.0001m, 0.0010m, 21m, 0.0030m);
        Assert.Equal(0.0038m, contangoEdge);

        // Backwardation (-0.0020) is penalized at full 1.0x: 0.0063 - 0.0020 - 0.0030 = +0.0013.
        decimal backwardationEdge = CashCarryMath.ComputeExpectedNetEdge(0.0001m, -0.0020m, 21m, 0.0030m);
        Assert.Equal(0.0013m, backwardationEdge);
    }

    [Fact]
    public void StateMachine_enters_carry_when_fast_slow_funding_basis_and_net_edge_pass()
    {
        CarryDecision enter = CashCarryMath.EvaluatePairStateMachine(
            isOpen: false, isReady: true, inCooldown: false, barsHeld: 0, consecutiveNegativeBars: 0,
            entryBasis: 0m, currentBasis: 0.0005m, fastFundingEma: 0.00012m, slowFundingEma: 0.00010m,
            entryMinFundingRate: 0.00007m, expectedHoldDays: 21m, roundTripFeeRate: 0.0030m,
            minNetEdgeOverFees: 0.0015m, maxEntryBackwardation: 0.0020m, exitFundingRate: 0m,
            exitConfirmBars: 6, emergencyNegativeFundingRate: -0.00010m, maxAdverseBasisWiden: 0.025m, minHoldBars: 18);

        Assert.Equal(CarryAction.EnterCarry, enter.Action);
        Assert.True(enter.ShouldBeOpen);
        Assert.Equal(0.00010m, enter.ConservativeFunding8h);
        Assert.True(enter.ExpectedNetEdge >= 0.0015m);
    }

    [Fact]
    public void StateMachine_blocks_entry_on_weak_funding_deep_backwardation_low_edge_or_cooldown()
    {
        // Fast funding high, slow funding below floor -> blocked.
        var weakSlow = CashCarryMath.EvaluatePairStateMachine(
            false, true, false, 0, 0, 0m, 0.0005m, 0.00020m, 0.00003m,
            0.00007m, 21m, 0.0030m, 0.0015m, 0.0020m, 0m, 6, -0.00010m, 0.025m, 18);
        Assert.Equal(CarryAction.HoldFlat, weakSlow.Action);

        // Deep backwardation (-30 bps < -20 bps) -> blocked.
        var backward = CashCarryMath.EvaluatePairStateMachine(
            false, true, false, 0, 0, 0m, -0.0030m, 0.00015m, 0.00015m,
            0.00007m, 21m, 0.0030m, 0.0015m, 0.0020m, 0m, 6, -0.00010m, 0.025m, 18);
        Assert.Equal(CarryAction.HoldFlat, backward.Action);

        // Net edge insufficient over fees -> blocked.
        var thinEdge = CashCarryMath.EvaluatePairStateMachine(
            false, true, false, 0, 0, 0m, 0m, 0.00007m, 0.00007m,
            0.00007m, 21m, 0.0030m, 0.0020m, 0.0020m, 0m, 6, -0.00010m, 0.025m, 18);
        Assert.Equal(CarryAction.HoldFlat, thinEdge.Action);

        // Cooldown active -> blocked.
        var cooling = CashCarryMath.EvaluatePairStateMachine(
            false, true, inCooldown: true, 0, 0, 0m, 0.001m, 0.00020m, 0.00020m,
            0.00007m, 21m, 0.0030m, 0.0015m, 0.0020m, 0m, 6, -0.00010m, 0.025m, 18);
        Assert.Equal(CarryAction.HoldFlat, cooling.Action);
    }

    [Fact]
    public void StateMachine_enforces_min_hold_sustained_negative_exit_emergency_funding_and_basis_blowout()
    {
        // Negative funding before minHoldBars -> hold (anti-churn).
        var earlyNeg = CashCarryMath.EvaluatePairStateMachine(
            isOpen: true, isReady: true, inCooldown: false, barsHeld: 10, consecutiveNegativeBars: 6,
            entryBasis: 0.0005m, currentBasis: 0.0005m, fastFundingEma: -0.00002m, slowFundingEma: 0.00005m,
            0.00007m, 21m, 0.0030m, 0.0015m, 0.0020m, 0m, 6, -0.00010m, 0.025m, minHoldBars: 18);
        Assert.Equal(CarryAction.HoldOpen, earlyNeg.Action);

        // Negative funding after minHoldBars with 6 confirmation bars -> clean exit.
        var confirmedNeg = CashCarryMath.EvaluatePairStateMachine(
            true, true, false, barsHeld: 20, consecutiveNegativeBars: 6,
            0.0005m, 0.0005m, -0.00002m, 0.00005m,
            0.00007m, 21m, 0.0030m, 0.0015m, 0.0020m, 0m, 6, -0.00010m, 0.025m, 18);
        Assert.Equal(CarryAction.ExitNegativeFunding, confirmedNeg.Action);

        // Emergency funding inversion bypasses minHoldBars immediately.
        var emergency = CashCarryMath.EvaluatePairStateMachine(
            true, true, false, barsHeld: 2, consecutiveNegativeBars: 1,
            0.0005m, 0.0005m, -0.00015m, 0.00005m,
            0.00007m, 21m, 0.0030m, 0.0015m, 0.0020m, 0m, 6, -0.00010m, 0.025m, 18);
        Assert.Equal(CarryAction.ExitEmergencyFunding, emergency.Action);

        // Extreme perp contango blowout (+300 bps widening >= 250 bps) bypasses minHoldBars immediately.
        var blowout = CashCarryMath.EvaluatePairStateMachine(
            true, true, false, barsHeld: 3, consecutiveNegativeBars: 0,
            entryBasis: 0.0005m, currentBasis: 0.0305m, fastFundingEma: 0.00020m, slowFundingEma: 0.00020m,
            0.00007m, 21m, 0.0030m, 0.0015m, 0.0020m, 0m, 6, -0.00010m, 0.025m, 18);
        Assert.Equal(CarryAction.ExitBasisBlowout, blowout.Action);
    }

    [Fact]
    public void CarryAllocations_weights_proportionally_to_yield_and_redistributes_capped_surplus()
    {
        CarryCandidate[] candidates =
        [
            new("SOL", true, 0.020m),
            new("ETH", true, 0.005m),
            new("BTC", true, 0.005m),
            new("BNB", false, 0.000m),
        ];

        // Total budget 0.85, single cap 0.40: SOL wants 2/3 of 0.85 (0.567) -> capped at 0.40;
        // remaining 0.45 split equally between ETH (0.225) and BTC (0.225).
        var allocs = CashCarryMath.ComputeCarryAllocations(candidates, 0.40m, 0.85m, 1.0m);

        Assert.Equal(0.40m, allocs["SOL"]);
        Assert.Equal(0.225m, allocs["ETH"]);
        Assert.Equal(0.225m, allocs["BTC"]);
        Assert.Equal(0m, allocs["BNB"]);
        Assert.Equal(0.85m, allocs.Values.Sum());
    }

    [Fact]
    public void CarryAllocations_respects_single_pair_cap_when_only_one_coin_is_active()
    {
        var allocs = CashCarryMath.ComputeCarryAllocations(
            [new("BTC", true, 0.010m), new("ETH", false, 0m)],
            maxSinglePairSingleLegWeight: 0.40m,
            maxPortfolioSingleLegWeight: 0.85m,
            exposureScale: 1.0m);

        Assert.Equal(0.40m, allocs["BTC"]);
        Assert.Equal(0m, allocs["ETH"]);
    }

    [Fact]
    public void ComputeMatchedBaseQuantity_aligns_exact_base_units_across_different_lot_sizes()
    {
        // Spot step 0.00001, Perp step 0.001 -> must align to 0.001 so Q_spot == Q_perp exactly.
        decimal qty = CashCarryMath.ComputeMatchedBaseQuantity(10_000m, 40_123.45m, 0.00001m, 0.001m);
        Assert.Equal(0.249m, qty);
        Assert.Equal(0m, qty % 0.00001m);
        Assert.Equal(0m, qty % 0.001m);

        // Non-power-of-10 steps (0.02 and 0.05 -> LCM 0.10).
        decimal lcmQty = CashCarryMath.ComputeMatchedBaseQuantity(105m, 100m, 0.02m, 0.05m);
        Assert.Equal(1.00m, lcmQty);
        Assert.Equal(0m, lcmQty % 0.02m);
        Assert.Equal(0m, lcmQty % 0.05m);

        Assert.Equal(0m, CashCarryMath.ComputeMatchedBaseQuantity(0m, 100m, 0.001m, 0.001m));
    }

    [Fact]
    public void DrawdownBrake_enforces_linear_taper_and_latch_hysteresis()
    {
        var ok = CashCarryMath.EvaluateDrawdownBrake(100_000m, 100_000m, false, 0.04m, 0.08m, 0.02m, 0.50m);
        Assert.Equal(1m, ok.ExposureScale);
        Assert.False(ok.DefensiveMode);

        var mid = CashCarryMath.EvaluateDrawdownBrake(94_000m, 100_000m, false, 0.04m, 0.08m, 0.02m, 0.50m);
        Assert.Equal(0.75m, mid.ExposureScale);
        Assert.False(mid.DefensiveMode);

        var hard = CashCarryMath.EvaluateDrawdownBrake(91_000m, 100_000m, false, 0.04m, 0.08m, 0.02m, 0.50m);
        Assert.Equal(0.50m, hard.ExposureScale);
        Assert.True(hard.DefensiveMode);

        var held = CashCarryMath.EvaluateDrawdownBrake(97_000m, 100_000m, true, 0.04m, 0.08m, 0.02m, 0.50m);
        Assert.Equal(0.50m, held.ExposureScale);
        Assert.True(held.DefensiveMode);

        var rel = CashCarryMath.EvaluateDrawdownBrake(98_500m, 100_000m, true, 0.04m, 0.08m, 0.02m, 0.50m);
        Assert.Equal(1m, rel.ExposureScale);
        Assert.False(rel.DefensiveMode);
    }

    [Fact]
    public void Constructor_rejects_invalid_and_overlapping_pair_configurations()
    {
        Assert.Throws<ArgumentException>(() => new SpotPerpCashCarryStrategy(new SpotPerpCashCarryConfig
        {
            Venue = Binance,
            Pairs = [],
        }));

        Assert.Throws<ArgumentException>(() => new SpotPerpCashCarryStrategy(new SpotPerpCashCarryConfig
        {
            Venue = Binance,
            Pairs = [new CashCarryPairConfig { Name = "BTC", SpotMarketKey = BtcSpot, SpotCandleSeries = BtcSpotSeries, PerpMarketKey = BtcSpot, PerpCandleSeries = BtcSpotSeries }],
        }));

        Assert.Throws<ArgumentException>(() => new SpotPerpCashCarryStrategy(new SpotPerpCashCarryConfig
        {
            Venue = Binance,
            Pairs =
            [
                new CashCarryPairConfig { Name = "BTC1", SpotMarketKey = BtcSpot, SpotCandleSeries = BtcSpotSeries, PerpMarketKey = BtcPerp, PerpCandleSeries = BtcPerpSeries },
                new CashCarryPairConfig { Name = "BTC2", SpotMarketKey = BtcSpot, SpotCandleSeries = BtcSpotSeries, PerpMarketKey = EthPerp, PerpCandleSeries = EthPerpSeries },
            ],
        }));

        Assert.Throws<ArgumentOutOfRangeException>(() => new SpotPerpCashCarryStrategy(BuildTwoPairConfig() with
        {
            FastFundingEmaPeriod = 30,
            SlowFundingEmaPeriod = 10,
        }));

        Assert.Throws<ArgumentOutOfRangeException>(() => new SpotPerpCashCarryStrategy(BuildTwoPairConfig() with
        {
            SoftDrawdownLimit = 0.10m,
            HardDrawdownLimit = 0.05m,
        }));
    }

    [Fact]
    public void Plugin_exposes_expected_id_and_version()
    {
        SpotPerpCashCarryPlugin plugin = new();
        Assert.Equal("newgodev.spot-perp-cash-carry", plugin.Id);
        Assert.Equal("1.0.0", plugin.Version);
    }

    [Fact]
    public void Synthetic_cash_carry_earns_positive_funding_maintains_zero_delta_through_crash_and_is_deterministic()
    {
        BacktestResult run1 = RunSyntheticCashCarryBacktest(out SpotPerpCashCarryStrategy strat1);
        BacktestResult run2 = RunSyntheticCashCarryBacktest(out SpotPerpCashCarryStrategy strat2);

        Assert.Empty(run1.FaultedStrategies);
        Assert.Empty(run1.Liquidations);
        Assert.True(strat1.TotalFundingUpdatesObserved >= 100);
        Assert.True(run1.TotalOrders >= 4);
        Assert.True(run1.Orders.All(o => o.Type == OrderType.Limit));

        // Verify Spot leg is Long, Perp leg is Short, and exact base quantities match on every paired open.
        var btcSpotPos = run1.Positions.First(p => p.MarketKey == BtcSpot);
        var btcPerpPos = run1.Positions.First(p => p.MarketKey == BtcPerp);
        Assert.Equal(PositionSide.Long, btcSpotPos.EntrySide);
        Assert.Equal(PositionSide.Short, btcPerpPos.EntrySide);
        Assert.Equal(btcSpotPos.PeakQuantity.Value, btcPerpPos.PeakQuantity.Value);

        // Funding applies strictly to Swap instruments, never to Spot.
        Assert.True(run1.Funding.Count > 0);
        Assert.All(run1.Funding, f => Assert.True(f.MarketKey == BtcPerp || f.MarketKey == EthPerp));
        decimal netFunding = run1.Funding.Sum(f => f.Amount);
        Assert.True(netFunding > 0m, $"Expected positive funding harvest, got {netFunding}");

        // Despite a -50% spot+perp market crash inside the synthetic window, delta-neutral equity finishes solidly positive!
        Assert.True(run1.Currencies[0].TotalPnl > 0m, $"Expected positive delta-neutral carry PnL despite -50% crash, got {run1.Currencies[0].TotalPnl}");

        // Bit-for-bit determinism.
        Assert.Equal(run1.TotalOrders, run2.TotalOrders);
        Assert.Equal(run1.TotalPositions, run2.TotalPositions);
        Assert.Equal(run1.Funding.Count, run2.Funding.Count);
        Assert.Equal(run1.Currencies[0].EndingBalance, run2.Currencies[0].EndingBalance);
        Assert.Equal(run1.Currencies[0].TotalPnl, run2.Currencies[0].TotalPnl);
        Assert.Equal(strat1.HighWaterMark, strat2.HighWaterMark);
        Assert.Equal(strat1.FastFundingEmaOf("BTC"), strat2.FastFundingEmaOf("BTC"));
    }

    [Fact]
    public void Synthetic_backtest_is_invariant_to_intra_timestamp_bar_arrival_order()
    {
        BacktestResult normal = RunSyntheticCashCarryBacktest(out SpotPerpCashCarryStrategy s1, reverseIntraTimestampOrder: false);
        BacktestResult reversed = RunSyntheticCashCarryBacktest(out SpotPerpCashCarryStrategy s2, reverseIntraTimestampOrder: true);

        Assert.Empty(normal.FaultedStrategies);
        Assert.Empty(reversed.FaultedStrategies);
        Assert.Equal(normal.TotalOrders, reversed.TotalOrders);
        Assert.Equal(normal.TotalPositions, reversed.TotalPositions);
        Assert.Equal(normal.Currencies[0].EndingBalance, reversed.Currencies[0].EndingBalance);
        Assert.Equal(normal.Currencies[0].TotalPnl, reversed.Currencies[0].TotalPnl);
        Assert.Equal(s1.HighWaterMark, s2.HighWaterMark);
        Assert.Equal(s1.BarStepsElapsed, s2.BarStepsElapsed);
    }

    [Fact]
    public void Synthetic_funding_inversion_exits_both_spot_and_perp_legs_cleanly()
    {
        CurrencyPair btcSpot = MakeSpot(BtcSpot, "BTCUSDT", 0.00001m, 5);
        CryptoPerpetual btcPerp = MakePerp(BtcPerp, "BTCUSDT", 0.001m, 3);

        BacktestEngine engine = new(new BacktestEngineConfig { RunId = "synth-funding-inversion" });
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Binance,
            OmsType = OmsType.Netting,
            AccountType = AccountType.Margin,
            StartingBalances = [new Money(100_000m, Currencies.USDT)],
            DefaultLeverage = 2.0m,
            BarExecution = BarExecutionMode.OhlcPath,
        });
        engine.AddInstrument(btcSpot);
        engine.AddInstrument(btcPerp);

        List<IData> data = new();
        long startNs = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero)).Value;
        long fourHoursNs = 4L * 3600L * UnixNanos.NanosPerSecond;

        decimal px = 50_000m;
        for (int i = 1; i <= 70; i++)
        {
            UnixNanos ts = new(startNs + (i * fourHoursNs));
            decimal next = px * 1.001m;
            AddBar(data, BtcSpotSeries, btcSpot, px, next, 50m, ts);
            AddBar(data, BtcPerpSeries, btcPerp, px * 1.0005m, next * 1.0005m, 50m, ts);
            if (i % 2 == 0)
            {
                // Positive carry first 40 bars, then flips sharply negative (-0.0004) -> emergency exit.
                decimal rate = i <= 40 ? 0.00025m : -0.00040m;
                data.Add(new FundingRateUpdate(BtcPerp, rate, null, ts, ts));
            }

            px = next;
        }

        SpotPerpCashCarryConfig cfg = BuildSinglePairConfig();
        engine.AddData(data);
        SpotPerpCashCarryStrategy strat = new(cfg);
        engine.AddStrategy(strat);
        engine.Run();

        BacktestResult res = engine.GetResult();
        Assert.Empty(res.FaultedStrategies);
        Assert.True(res.TotalOrders >= 4, $"Expected paired enter + paired exit orders, got {res.TotalOrders}");
        Assert.False(strat.IsPairOpen("BTC"));
        Assert.All(res.Positions, p => Assert.True(p.TsClosed.HasValue, "Expected both Spot and Perp legs closed on funding inversion."));
    }

    [Fact]
    public void Synthetic_basis_blowout_triggers_emergency_exit_on_both_legs()
    {
        CurrencyPair btcSpot = MakeSpot(BtcSpot, "BTCUSDT", 0.00001m, 5);
        CryptoPerpetual btcPerp = MakePerp(BtcPerp, "BTCUSDT", 0.001m, 3);

        BacktestEngine engine = new(new BacktestEngineConfig { RunId = "synth-basis-blowout" });
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Binance,
            OmsType = OmsType.Netting,
            AccountType = AccountType.Margin,
            StartingBalances = [new Money(100_000m, Currencies.USDT)],
            DefaultLeverage = 2.0m,
            BarExecution = BarExecutionMode.OhlcPath,
        });
        engine.AddInstrument(btcSpot);
        engine.AddInstrument(btcPerp);

        List<IData> data = new();
        long startNs = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero)).Value;
        long fourHoursNs = 4L * 3600L * UnixNanos.NanosPerSecond;

        for (int i = 1; i <= 50; i++)
        {
            UnixNanos ts = new(startNs + (i * fourHoursNs));
            decimal spotPx = 50_000m;
            // Perp premium widens +3.5% at bar 30 (>= 2.5% blowout stop).
            decimal perpPx = i < 30 ? 50_025m : 51_750m;
            AddBar(data, BtcSpotSeries, btcSpot, spotPx, spotPx, 50m, ts);
            AddBar(data, BtcPerpSeries, btcPerp, perpPx, perpPx, 50m, ts);
            if (i % 2 == 0)
            {
                data.Add(new FundingRateUpdate(BtcPerp, 0.00025m, null, ts, ts));
            }
        }

        SpotPerpCashCarryConfig cfg = BuildSinglePairConfig() with { CooldownBarsAfterExit = 30 };
        engine.AddData(data);
        SpotPerpCashCarryStrategy strat = new(cfg);
        engine.AddStrategy(strat);
        engine.Run();

        BacktestResult res = engine.GetResult();
        Assert.Empty(res.FaultedStrategies);
        Assert.True(res.TotalOrders >= 4);
        Assert.False(strat.IsPairOpen("BTC"));
        Assert.All(res.Positions, p => Assert.True(p.TsClosed.HasValue));
    }

    [Fact]
    public void Pair_atomic_entry_skips_both_legs_when_min_notional_exceeds_margin_budget()
    {
        CurrencyPair btcSpot = MakeSpot(BtcSpot, "BTCUSDT", 0.00001m, 5);
        CryptoPerpetual btcPerp = MakePerp(BtcPerp, "BTCUSDT", 0.001m, 3);

        BacktestEngine engine = new(new BacktestEngineConfig { RunId = "synth-atomic-guard" });
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Binance,
            OmsType = OmsType.Netting,
            AccountType = AccountType.Margin,
            StartingBalances = [new Money(40m, Currencies.USDT)],
            DefaultLeverage = 2.0m,
            BarExecution = BarExecutionMode.OhlcPath,
        });
        engine.AddInstrument(btcSpot);
        engine.AddInstrument(btcPerp);

        List<IData> data = new();
        long startNs = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero)).Value;
        long fourHoursNs = 4L * 3600L * UnixNanos.NanosPerSecond;
        for (int i = 1; i <= 30; i++)
        {
            UnixNanos ts = new(startNs + (i * fourHoursNs));
            AddBar(data, BtcSpotSeries, btcSpot, 50_000m, 50_000m, 50m, ts);
            AddBar(data, BtcPerpSeries, btcPerp, 50_050m, 50_050m, 50m, ts);
            if (i % 2 == 0)
            {
                data.Add(new FundingRateUpdate(BtcPerp, 0.00030m, null, ts, ts));
            }
        }

        engine.AddData(data);
        engine.AddStrategy(new SpotPerpCashCarryStrategy(BuildSinglePairConfig() with { MinOrderNotionalQuote = 500m }));
        engine.Run();

        BacktestResult res = engine.GetResult();
        Assert.Empty(res.FaultedStrategies);
        Assert.Equal(0, res.TotalOrders);
        Assert.Equal(0, res.TotalPositions);
    }

    [Fact]
    public void Unsynchronized_spot_only_warmup_bars_are_safely_ignored_until_perp_starts()
    {
        CurrencyPair btcSpot = MakeSpot(BtcSpot, "BTCUSDT", 0.00001m, 5);
        CryptoPerpetual btcPerp = MakePerp(BtcPerp, "BTCUSDT", 0.001m, 3);

        BacktestEngine engine = new(new BacktestEngineConfig { RunId = "synth-unsynced-lead" });
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Binance,
            OmsType = OmsType.Netting,
            AccountType = AccountType.Margin,
            StartingBalances = [new Money(100_000m, Currencies.USDT)],
            DefaultLeverage = 2.0m,
            BarExecution = BarExecutionMode.OhlcPath,
        });
        engine.AddInstrument(btcSpot);
        engine.AddInstrument(btcPerp);

        List<IData> data = new();
        long startNs = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero)).Value;
        long fourHoursNs = 4L * 3600L * UnixNanos.NanosPerSecond;
        for (int i = 1; i <= 50; i++)
        {
            UnixNanos ts = new(startNs + (i * fourHoursNs));
            AddBar(data, BtcSpotSeries, btcSpot, 50_000m, 50_000m, 50m, ts);
            // Perp stream only begins at bar 21 (simulating 2020 Spot catalog + 2022 Perp catalog).
            if (i >= 21)
            {
                AddBar(data, BtcPerpSeries, btcPerp, 50_040m, 50_040m, 50m, ts);
                if (i % 2 == 0)
                {
                    data.Add(new FundingRateUpdate(BtcPerp, 0.00025m, null, ts, ts));
                }
            }
        }

        engine.AddData(data);
        SpotPerpCashCarryStrategy strat = new(BuildSinglePairConfig());
        engine.AddStrategy(strat);
        engine.Run();

        BacktestResult res = engine.GetResult();
        Assert.Empty(res.FaultedStrategies);
        Assert.Equal(30, strat.BarStepsElapsed);
        Assert.True(res.TotalOrders >= 2);
        Assert.True(strat.IsPairOpen("BTC"));
    }

    [Fact]
    public void Checkpoint_Save_and_Load_roundtrip_preserves_basis_funding_and_open_pair_state()
    {
        _ = RunSyntheticCashCarryBacktest(out SpotPerpCashCarryStrategy source);
        IDictionary<string, byte[]> saved = ((IStatefulAccessor)new Accessor(source)).Save();

        SpotPerpCashCarryStrategy restored = new(BuildTwoPairConfig());
        ((IStatefulAccessor)new Accessor(restored)).Load(saved);

        Assert.Equal(source.HighWaterMark, restored.HighWaterMark);
        Assert.Equal(source.DrawdownBrakeLatched, restored.DrawdownBrakeLatched);
        Assert.Equal(source.BarStepsElapsed, restored.BarStepsElapsed);
        Assert.Equal(source.TotalFundingUpdatesObserved, restored.TotalFundingUpdatesObserved);
        Assert.Equal(source.FastFundingEmaOf("BTC"), restored.FastFundingEmaOf("BTC"));
        Assert.Equal(source.SlowFundingEmaOf("BTC"), restored.SlowFundingEmaOf("BTC"));
        Assert.Equal(source.IsPairOpen("BTC"), restored.IsPairOpen("BTC"));
        Assert.Equal(source.BasisHistoryCountOf("BTC"), restored.BasisHistoryCountOf("BTC"));
        Assert.Equal(source.BasisHistoryCountOf("ETH"), restored.BasisHistoryCountOf("ETH"));
    }

    [Fact]
    public void OnReset_clears_all_basis_funding_and_risk_state()
    {
        _ = RunSyntheticCashCarryBacktest(out SpotPerpCashCarryStrategy strat);
        Assert.True(strat.BarStepsElapsed > 0);
        Assert.True(strat.TotalFundingUpdatesObserved > 0);
        Assert.True(strat.BasisHistoryCountOf("BTC") > 0);

        typeof(SpotPerpCashCarryStrategy)
            .GetMethod("OnReset", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(strat, null);

        Assert.Equal(0m, strat.HighWaterMark);
        Assert.False(strat.DrawdownBrakeLatched);
        Assert.Equal(0, strat.BarStepsElapsed);
        Assert.Equal(0, strat.TotalFundingUpdatesObserved);
        Assert.Null(strat.FastFundingEmaOf("BTC"));
        Assert.Null(strat.SlowFundingEmaOf("BTC"));
        Assert.False(strat.IsPairOpen("BTC"));
        Assert.Equal(0, strat.BasisHistoryCountOf("BTC"));
    }

    private interface IStatefulAccessor
    {
        IDictionary<string, byte[]> Save();
        void Load(IDictionary<string, byte[]> state);
    }

    private sealed class Accessor(SpotPerpCashCarryStrategy s) : IStatefulAccessor
    {
        public IDictionary<string, byte[]> Save() =>
            (IDictionary<string, byte[]>)typeof(SpotPerpCashCarryStrategy)
                .GetMethod("OnSave", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(s, null)!;

        public void Load(IDictionary<string, byte[]> state) =>
            typeof(SpotPerpCashCarryStrategy)
                .GetMethod("OnLoad", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(s, [state]);
    }

    private static SpotPerpCashCarryConfig BuildSinglePairConfig() => new()
    {
        StrategyId = new StrategyId("CashCarrySingle-001"),
        Venue = Binance,
        Pairs =
        [
            new CashCarryPairConfig
            {
                Name = "BTC",
                SpotMarketKey = BtcSpot,
                SpotCandleSeries = BtcSpotSeries,
                PerpMarketKey = BtcPerp,
                PerpCandleSeries = BtcPerpSeries,
            },
        ],
        FastFundingEmaPeriod = 3,
        SlowFundingEmaPeriod = 6,
        MinFundingSamples = 4,
        BasisWindowBars = 20,
        MinHoldBars = 6,
        ExitConfirmBars = 3,
    };

    private static SpotPerpCashCarryConfig BuildTwoPairConfig() => new()
    {
        StrategyId = new StrategyId("CashCarryTwo-001"),
        Venue = Binance,
        Pairs =
        [
            new CashCarryPairConfig
            {
                Name = "BTC",
                SpotMarketKey = BtcSpot,
                SpotCandleSeries = BtcSpotSeries,
                PerpMarketKey = BtcPerp,
                PerpCandleSeries = BtcPerpSeries,
            },
            new CashCarryPairConfig
            {
                Name = "ETH",
                SpotMarketKey = EthSpot,
                SpotCandleSeries = EthSpotSeries,
                PerpMarketKey = EthPerp,
                PerpCandleSeries = EthPerpSeries,
            },
        ],
        FastFundingEmaPeriod = 3,
        SlowFundingEmaPeriod = 6,
        MinFundingSamples = 4,
        BasisWindowBars = 20,
        MinHoldBars = 6,
        ExitConfirmBars = 3,
    };

    private static BacktestResult RunSyntheticCashCarryBacktest(
        out SpotPerpCashCarryStrategy strategy,
        bool reverseIntraTimestampOrder = false)
    {
        CurrencyPair btcSpot = MakeSpot(BtcSpot, "BTCUSDT", 0.00001m, 5);
        CryptoPerpetual btcPerp = MakePerp(BtcPerp, "BTCUSDT", 0.001m, 3);
        CurrencyPair ethSpot = MakeSpot(EthSpot, "ETHUSDT", 0.0001m, 4);
        CryptoPerpetual ethPerp = MakePerp(EthPerp, "ETHUSDT", 0.001m, 3);

        BacktestEngine engine = new(new BacktestEngineConfig { RunId = "synth-cash-carry-2pair" });
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Binance,
            OmsType = OmsType.Netting,
            AccountType = AccountType.Margin,
            StartingBalances = [new Money(100_000m, Currencies.USDT)],
            DefaultLeverage = 2.0m,
            BarExecution = BarExecutionMode.OhlcPath,
        });
        engine.AddInstrument(btcSpot);
        engine.AddInstrument(btcPerp);
        engine.AddInstrument(ethSpot);
        engine.AddInstrument(ethPerp);

        List<IData> data = new();
        long startNs = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero)).Value;
        long fourHoursNs = 4L * 3600L * UnixNanos.NanosPerSecond;

        decimal prevBtc = 60_000m, prevEth = 3_600m;
        for (int i = 1; i <= 150; i++)
        {
            UnixNanos ts = new(startNs + (i * fourHoursNs));
            // Severe -50% crash over bars 40..100 followed by rebound, testing pure delta neutrality!
            decimal mult = i is >= 40 and <= 100 ? 0.989m : 1.005m;
            decimal btcNext = prevBtc * mult;
            decimal ethNext = prevEth * mult;

            // Small contango basis (+0.08% converging toward +0.02%).
            decimal basisMult = i < 40 ? 1.0008m : 1.0002m;

            if (!reverseIntraTimestampOrder)
            {
                AddBar(data, BtcSpotSeries, btcSpot, prevBtc, btcNext, 50m, ts);
                AddBar(data, BtcPerpSeries, btcPerp, prevBtc * basisMult, btcNext * basisMult, 50m, ts);
                AddBar(data, EthSpotSeries, ethSpot, prevEth, ethNext, 500m, ts);
                AddBar(data, EthPerpSeries, ethPerp, prevEth * basisMult, ethNext * basisMult, 500m, ts);
            }
            else
            {
                AddBar(data, EthPerpSeries, ethPerp, prevEth * basisMult, ethNext * basisMult, 500m, ts);
                AddBar(data, EthSpotSeries, ethSpot, prevEth, ethNext, 500m, ts);
                AddBar(data, BtcPerpSeries, btcPerp, prevBtc * basisMult, btcNext * basisMult, 50m, ts);
                AddBar(data, BtcSpotSeries, btcSpot, prevBtc, btcNext, 50m, ts);
            }

            if (i % 2 == 0)
            {
                data.Add(new FundingRateUpdate(BtcPerp, 0.00022m, null, ts, ts));
                data.Add(new FundingRateUpdate(EthPerp, 0.00018m, null, ts, ts));
            }

            prevBtc = btcNext;
            prevEth = ethNext;
        }

        engine.AddData(data);
        strategy = new SpotPerpCashCarryStrategy(BuildTwoPairConfig());
        engine.AddStrategy(strategy);
        engine.Run();
        return engine.GetResult();
    }

    private static void AddBar(
        List<IData> data,
        CandleSeries series,
        Instrument inst,
        decimal open,
        decimal close,
        decimal volume,
        UnixNanos ts)
    {
        decimal high = Math.Max(open, close) * 1.002m;
        decimal low = Math.Min(open, close) * 0.998m;
        data.Add(new Bar(
            series,
            inst.MakePrice(open),
            inst.MakePrice(high),
            inst.MakePrice(low),
            inst.MakePrice(close),
            inst.MakeQuantity(volume),
            ts,
            ts));
    }
}
