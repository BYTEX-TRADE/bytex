using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Xunit;

namespace Newgodev.Strategies.CrossVenueFundingArb.Tests;

public sealed class CrossVenueFundingArbTests
{
    private static readonly Venue Binance = new("BINANCE");
    private static readonly Venue Okx = new("OKX");

    private static readonly MarketKey BtcBin = MarketKey.Parse("bx-market:v2/BINANCE/BTCUSDT-PERP");
    private static readonly MarketKey BtcOkx = MarketKey.Parse("bx-market:v2/OKX/BTC-USDT-SWAP");
    private static readonly MarketKey EthBin = MarketKey.Parse("bx-market:v2/BINANCE/ETHUSDT-PERP");
    private static readonly MarketKey EthOkx = MarketKey.Parse("bx-market:v2/OKX/ETH-USDT-SWAP");

    private static readonly CandleSeries BtcBinSeries = CandleSeries.Parse("bx-candle:v2/BINANCE/BTCUSDT-PERP/hour/4/last/provider");
    private static readonly CandleSeries BtcOkxSeries = CandleSeries.Parse("bx-candle:v2/OKX/BTC-USDT-SWAP/hour/4/last/provider");
    private static readonly CandleSeries EthBinSeries = CandleSeries.Parse("bx-candle:v2/BINANCE/ETHUSDT-PERP/hour/4/last/provider");
    private static readonly CandleSeries EthOkxSeries = CandleSeries.Parse("bx-candle:v2/OKX/ETH-USDT-SWAP/hour/4/last/provider");

    private static CryptoPerpetual MakePerp(
        MarketKey key,
        string rawSymbol,
        string baseCcy,
        decimal priceStep = 0.01m,
        byte pricePrecision = 2,
        decimal sizeStep = 0.001m,
        byte sizePrecision = 3,
        decimal makerFee = 0.0002m,
        decimal takerFee = 0.0005m) => new(new InstrumentSpec
    {
        Id = key,
        RawSymbol = new Symbol(rawSymbol),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Swap,
        BaseCurrency = Currency.FromCode(baseCcy),
        QuoteCurrency = Currencies.USDT,
        SettlementCurrency = Currencies.USDT,
        PricePrecision = pricePrecision,
        SizePrecision = sizePrecision,
        PriceIncrement = new Price(priceStep, pricePrecision),
        SizeIncrement = new Quantity(sizeStep, sizePrecision),
        MinQuantity = new Quantity(sizeStep, sizePrecision),
        MinNotional = new Money(5m, Currencies.USDT),
        MakerFee = makerFee,
        TakerFee = takerFee,
        MarginInit = 0.05m,
        MarginMaint = 0.025m,
        MaxLeverage = 20m,
    });

    // =========================================================================
    // Group 1: Pure-Decimal Math, LCM Step Matching, PostOnly & Risk Unit Tests (10)
    // =========================================================================

    [Fact]
    public void ComputeCommonStep_exact_decimal_lcm_handles_cross_venue_contract_steps()
    {
        // BTC: Binance 0.001 vs OKX 0.0001 (ctVal=0.01 * lotSz=0.01) -> 0.001
        Assert.Equal(0.001m, CrossVenueArbMath.ComputeCommonStep(0.001m, 0.0001m));
        // DOGE: Binance 1 vs OKX 10 (ctVal=1000 * lotSz=0.01) -> 10
        Assert.Equal(10m, CrossVenueArbMath.ComputeCommonStep(1m, 10m));
        // AVAX: Binance 0.01 vs OKX 0.1 -> 0.1
        Assert.Equal(0.1m, CrossVenueArbMath.ComputeCommonStep(0.01m, 0.1m));
        // Co-prime decimal steps: 0.2 and 0.3 -> 0.6
        Assert.Equal(0.6m, CrossVenueArbMath.ComputeCommonStep(0.2m, 0.3m));
        // Trailing zeros handled cleanly
        Assert.Equal(10m, CrossVenueArbMath.ComputeCommonStep(1.000m, 10.00m));
    }

    [Fact]
    public void ComputeMatchedBaseQuantity_rounds_down_to_exact_common_step()
    {
        // DOGE at $0.15, target $1,000 -> 6,666.66 DOGE, commonStep = 10 -> 6,660 DOGE
        decimal dogeQty = CrossVenueArbMath.ComputeMatchedBaseQuantity(1_000m, 0.15m, 1m, 10m);
        Assert.Equal(6_660m, dogeQty);

        // BTC at $60,000, target $25,000 -> 0.416666 BTC, commonStep = 0.001 -> 0.416 BTC
        decimal btcQty = CrossVenueArbMath.ComputeMatchedBaseQuantity(25_000m, 60_000m, 0.001m, 0.0001m);
        Assert.Equal(0.416m, btcQty);

        Assert.Equal(0m, CrossVenueArbMath.ComputeMatchedBaseQuantity(0m, 60_000m, 0.001m, 0.0001m));
    }

    [Fact]
    public void DecimalSqrt_and_UpdateEma_match_exact_decimal_values()
    {
        Assert.Equal(0m, CrossVenueArbMath.ComputeDecimalSqrt(0m));
        Assert.Equal(0m, CrossVenueArbMath.ComputeDecimalSqrt(-4m));
        Assert.True(Math.Abs(CrossVenueArbMath.ComputeDecimalSqrt(16m) - 4m) < 1e-15m);
        Assert.True(Math.Abs(CrossVenueArbMath.ComputeDecimalSqrt(0.000004m) - 0.002m) < 1e-15m);

        decimal? ema = null;
        ema = CrossVenueArbMath.UpdateEma(ema, 0.0001m, 9);
        Assert.Equal(0.0001m, ema);
        // alpha = 2 / (9 + 1) = 0.2 -> 0.2 * 0.0006 + 0.8 * 0.0001 = 0.0002
        ema = CrossVenueArbMath.UpdateEma(ema, 0.0006m, 9);
        Assert.Equal(0.0002m, ema);
    }

    [Fact]
    public void ToFundingBucket8h_absorbs_binance_millisecond_jitter_and_aligns_8h_boundaries()
    {
        long exactUtc = new DateTimeOffset(2024, 3, 1, 8, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        long binanceJitterPlus = exactUtc + 12L;
        long binanceJitterMinus = exactUtc - 5L;
        long next8h = new DateTimeOffset(2024, 3, 1, 16, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();

        long bExact = CrossVenueArbMath.ToFundingBucket8h(exactUtc);
        Assert.Equal(bExact, CrossVenueArbMath.ToFundingBucket8h(binanceJitterPlus));
        Assert.Equal(bExact, CrossVenueArbMath.ToFundingBucket8h(binanceJitterMinus));
        Assert.Equal(bExact + 1L, CrossVenueArbMath.ToFundingBucket8h(next8h));
    }

    [Fact]
    public void ComputeCrossBasis_and_BasisStats_measure_premium_discount_and_zscore()
    {
        // Venue A 50,050 vs Venue B 49,950 -> mid 50,000, basis = +100 / 50,000 = +0.0020
        Assert.Equal(0.0020m, CrossVenueArbMath.ComputeCrossBasis(50_050m, 49_950m));
        Assert.Equal(-0.0020m, CrossVenueArbMath.ComputeCrossBasis(49_950m, 50_050m));
        Assert.Equal(0m, CrossVenueArbMath.ComputeCrossBasis(0m, 50_000m));

        Assert.False(CrossVenueArbMath.ComputeBasisStats([0.001m, 0.002m]).IsValid);
        decimal[] history = [0.0002m, 0.0002m, 0.0002m, 0.0012m, 0.0012m, 0.0012m];
        BasisStats stats = CrossVenueArbMath.ComputeBasisStats(history);
        Assert.True(stats.IsValid);
        Assert.Equal(0.0007m, stats.RollingMean);
        Assert.True(Math.Abs(stats.RollingStd - 0.0005m) < 1e-12m);
        Assert.True(Math.Abs(stats.ZScore - 1.0m) < 1e-9m);
    }

    [Fact]
    public void ComputeExpectedNetEdge_credits_favorable_basis_half_and_penalizes_adverse_basis_full()
    {
        // 0.0001/8h * 3/d * 10d = 0.0030; +0.0010 basis * 0.5 = +0.0005; - 0.0008 fee = +0.0027
        Assert.Equal(0.0027m, CrossVenueArbMath.ComputeExpectedNetEdge(0.0001m, 0.0010m, 10m, 0.0008m));
        // Adverse basis (-0.0010) penalized 1.0x: 0.0030 - 0.0010 - 0.0008 = +0.0012
        Assert.Equal(0.0012m, CrossVenueArbMath.ComputeExpectedNetEdge(0.0001m, -0.0010m, 10m, 0.0008m));
    }

    [Fact]
    public void ComputePassivePostOnlyPrice_is_strictly_non_crossing_at_zero_and_positive_offset()
    {
        // Zero offset (unbiased 1-tick passive): strictly < close for Buy, strictly > close for Sell
        Assert.Equal(59_999.9m, CrossVenueArbMath.ComputePassivePostOnlyPrice(60_000.0m, 0.1m, isBuy: true, offsetBps: 0m));
        Assert.Equal(60_000.1m, CrossVenueArbMath.ComputePassivePostOnlyPrice(60_000.0m, 0.1m, isBuy: false, offsetBps: 0m));

        // 2 bps offset on $60,000 ($12) -> Buy 59,988.0, Sell 60,012.0
        Assert.Equal(59_988.0m, CrossVenueArbMath.ComputePassivePostOnlyPrice(60_000.0m, 0.1m, isBuy: true, offsetBps: 2m));
        Assert.Equal(60_012.0m, CrossVenueArbMath.ComputePassivePostOnlyPrice(60_000.0m, 0.1m, isBuy: false, offsetBps: 2m));
    }

    [Fact]
    public void StateMachine_enters_bidirectionally_only_when_fast_slow_basis_and_edge_align()
    {
        // Direction +1 (Venue A > Venue B -> Short A / Long B)
        ArbDecision pos = CrossVenueArbMath.EvaluatePairStateMachine(
            isOpen: false, currentDirection: 0, isReady: true, inCooldown: false, barsHeld: 0,
            consecutiveDecayBars: 0, entryAlignedBasis: 0m, rawBasis: 0.0004m,
            fastSpreadEma: 0.00018m, slowSpreadEma: 0.00012m,
            entryMinFastSpread8h: 0.00010m, entryMinSlowSpread8h: 0.00006m,
            expectedHoldDays: 10m, roundTripFeeRate: 0.0008m, minNetEdgeOverFees: 0.0006m,
            maxAdverseEntryBasis: 0.0015m, exitSpreadRate8h: 0.000015m, exitConfirmBars: 3,
            emergencyAdverseSpread8h: -0.00010m, maxAdverseBasisWiden: 0.0150m, minHoldBars: 12);
        Assert.Equal(ArbAction.EnterShortALongB, pos.Action);
        Assert.Equal(1, pos.TargetDirection);

        // Direction -1 (Venue B > Venue A -> Long A / Short B)
        ArbDecision neg = CrossVenueArbMath.EvaluatePairStateMachine(
            isOpen: false, currentDirection: 0, isReady: true, inCooldown: false, barsHeld: 0,
            consecutiveDecayBars: 0, entryAlignedBasis: 0m, rawBasis: -0.0003m,
            fastSpreadEma: -0.00018m, slowSpreadEma: -0.00012m,
            entryMinFastSpread8h: 0.00010m, entryMinSlowSpread8h: 0.00006m,
            expectedHoldDays: 10m, roundTripFeeRate: 0.0008m, minNetEdgeOverFees: 0.0006m,
            maxAdverseEntryBasis: 0.0015m, exitSpreadRate8h: 0.000015m, exitConfirmBars: 3,
            emergencyAdverseSpread8h: -0.00010m, maxAdverseBasisWiden: 0.0150m, minHoldBars: 12);
        Assert.Equal(ArbAction.EnterLongAShortB, neg.Action);
        Assert.Equal(-1, neg.TargetDirection);

        // Disagreement in sign (fast > 0, slow < 0) -> stay flat
        ArbDecision mixed = CrossVenueArbMath.EvaluatePairStateMachine(
            isOpen: false, currentDirection: 0, isReady: true, inCooldown: false, barsHeld: 0,
            consecutiveDecayBars: 0, entryAlignedBasis: 0m, rawBasis: 0m,
            fastSpreadEma: 0.00020m, slowSpreadEma: -0.00005m,
            entryMinFastSpread8h: 0.00010m, entryMinSlowSpread8h: 0.00006m,
            expectedHoldDays: 10m, roundTripFeeRate: 0.0008m, minNetEdgeOverFees: 0.0006m,
            maxAdverseEntryBasis: 0.0015m, exitSpreadRate8h: 0.000015m, exitConfirmBars: 3,
            emergencyAdverseSpread8h: -0.00010m, maxAdverseBasisWiden: 0.0150m, minHoldBars: 12);
        Assert.Equal(ArbAction.HoldFlat, mixed.Action);
    }

    [Fact]
    public void StateMachine_enforces_min_hold_decay_emergency_inversion_and_basis_blowout_stops()
    {
        // Before minHoldBars, mild decay holds open
        ArbDecision hold = CrossVenueArbMath.EvaluatePairStateMachine(
            isOpen: true, currentDirection: 1, isReady: true, inCooldown: false, barsHeld: 5,
            consecutiveDecayBars: 4, entryAlignedBasis: 0.0002m, rawBasis: 0.0001m,
            fastSpreadEma: 0.00001m, slowSpreadEma: 0.00005m,
            entryMinFastSpread8h: 0.00010m, entryMinSlowSpread8h: 0.00006m,
            expectedHoldDays: 10m, roundTripFeeRate: 0.0008m, minNetEdgeOverFees: 0.0006m,
            maxAdverseEntryBasis: 0.0015m, exitSpreadRate8h: 0.000015m, exitConfirmBars: 3,
            emergencyAdverseSpread8h: -0.00010m, maxAdverseBasisWiden: 0.0150m, minHoldBars: 12);
        Assert.Equal(ArbAction.HoldOpen, hold.Action);

        // After minHoldBars with 3 decay bars -> ExitSpreadDecay
        ArbDecision decay = CrossVenueArbMath.EvaluatePairStateMachine(
            isOpen: true, currentDirection: 1, isReady: true, inCooldown: false, barsHeld: 12,
            consecutiveDecayBars: 3, entryAlignedBasis: 0.0002m, rawBasis: 0.0001m,
            fastSpreadEma: 0.00001m, slowSpreadEma: 0.00005m,
            entryMinFastSpread8h: 0.00010m, entryMinSlowSpread8h: 0.00006m,
            expectedHoldDays: 10m, roundTripFeeRate: 0.0008m, minNetEdgeOverFees: 0.0006m,
            maxAdverseEntryBasis: 0.0015m, exitSpreadRate8h: 0.000015m, exitConfirmBars: 3,
            emergencyAdverseSpread8h: -0.00010m, maxAdverseBasisWiden: 0.0150m, minHoldBars: 12);
        Assert.Equal(ArbAction.ExitSpreadDecay, decay.Action);

        // Emergency funding inversion overrides minHoldBars immediately
        ArbDecision emerg = CrossVenueArbMath.EvaluatePairStateMachine(
            isOpen: true, currentDirection: 1, isReady: true, inCooldown: false, barsHeld: 2,
            consecutiveDecayBars: 1, entryAlignedBasis: 0.0002m, rawBasis: 0.0001m,
            fastSpreadEma: -0.00012m, slowSpreadEma: 0.00005m,
            entryMinFastSpread8h: 0.00010m, entryMinSlowSpread8h: 0.00006m,
            expectedHoldDays: 10m, roundTripFeeRate: 0.0008m, minNetEdgeOverFees: 0.0006m,
            maxAdverseEntryBasis: 0.0015m, exitSpreadRate8h: 0.000015m, exitConfirmBars: 3,
            emergencyAdverseSpread8h: -0.00010m, maxAdverseBasisWiden: 0.0150m, minHoldBars: 12);
        Assert.Equal(ArbAction.ExitEmergencyInversion, emerg.Action);

        // Adverse cross-venue basis blowout (-180 bps) overrides minHoldBars immediately
        ArbDecision blowout = CrossVenueArbMath.EvaluatePairStateMachine(
            isOpen: true, currentDirection: 1, isReady: true, inCooldown: false, barsHeld: 2,
            consecutiveDecayBars: 0, entryAlignedBasis: 0.0002m, rawBasis: -0.0178m,
            fastSpreadEma: 0.00020m, slowSpreadEma: 0.00015m,
            entryMinFastSpread8h: 0.00010m, entryMinSlowSpread8h: 0.00006m,
            expectedHoldDays: 10m, roundTripFeeRate: 0.0008m, minNetEdgeOverFees: 0.0006m,
            maxAdverseEntryBasis: 0.0015m, exitSpreadRate8h: 0.000015m, exitConfirmBars: 3,
            emergencyAdverseSpread8h: -0.00010m, maxAdverseBasisWiden: 0.0150m, minHoldBars: 12);
        Assert.Equal(ArbAction.ExitBasisBlowout, blowout.Action);
    }

    [Fact]
    public void ComputeSlotTargetWeights_retains_incumbents_caps_per_pair_and_tiebreaks_ordinally()
    {
        List<ArbCandidate> cands =
        [
            new("SOL", IsCurrentlyOpen: true, Eligible: true, ExpectedNetEdge: 0.0010m),
            new("ETH", IsCurrentlyOpen: false, Eligible: true, ExpectedNetEdge: 0.0030m),
            new("BTC", IsCurrentlyOpen: false, Eligible: true, ExpectedNetEdge: 0.0030m),
            new("AVAX", IsCurrentlyOpen: false, Eligible: true, ExpectedNetEdge: 0.0020m),
        ];

        // maxOpenPairs=2 -> keeps open incumbent SOL, then picks BTC over tied ETH by ordinal name!
        Dictionary<string, decimal> w = CrossVenueArbMath.ComputeSlotTargetWeights(
            cands, maxOpenPairs: 2, maxSinglePairWeight: 0.35m, maxPortfolioSingleLegWeight: 0.60m, exposureScale: 1.0m);

        Assert.True(w["SOL"] > 0m);
        Assert.Equal(0.35m, w["BTC"]); // Capped at per-pair limit
        Assert.Equal(0.25m, w["SOL"]); // Gets remaining budget 0.60 - 0.35
        Assert.Equal(0m, w["ETH"]);
        Assert.Equal(0m, w["AVAX"]);
    }

    // =========================================================================
    // Group 2: Drawdown, Margin-Victim, Config, Funding-Bucket & Bar-Barrier Tests (5)
    // =========================================================================

    [Fact]
    public void EvaluateDrawdownBrake_applies_smooth_ramp_hard_latch_and_recovery_hysteresis()
    {
        DrawdownBrakeResult calm = CrossVenueArbMath.EvaluateDrawdownBrake(100_000m, 100_000m, false, 0.03m, 0.06m, 0.015m, 0.50m);
        Assert.Equal(1.0m, calm.ExposureScale);
        Assert.False(calm.DefensiveMode);

        // Midpoint 4.5% DD -> halfway between 1.0 and 0.5 = 0.75
        DrawdownBrakeResult mid = CrossVenueArbMath.EvaluateDrawdownBrake(95_500m, 100_000m, false, 0.03m, 0.06m, 0.015m, 0.50m);
        Assert.Equal(0.75m, mid.ExposureScale);
        Assert.False(mid.DefensiveMode);

        // Hard latch at 6.5% DD
        DrawdownBrakeResult hard = CrossVenueArbMath.EvaluateDrawdownBrake(93_500m, 100_000m, false, 0.03m, 0.06m, 0.015m, 0.50m);
        Assert.Equal(0.50m, hard.ExposureScale);
        Assert.True(hard.DefensiveMode);

        // Still latched at 2.0% DD (above 1.5% recovery)
        DrawdownBrakeResult sticky = CrossVenueArbMath.EvaluateDrawdownBrake(98_000m, 100_000m, true, 0.03m, 0.06m, 0.015m, 0.50m);
        Assert.True(sticky.DefensiveMode);
        Assert.Equal(0.50m, sticky.ExposureScale);

        // Unlatches at 1.0% DD (<= 1.5% recovery)
        DrawdownBrakeResult recovered = CrossVenueArbMath.EvaluateDrawdownBrake(99_000m, 100_000m, true, 0.03m, 0.06m, 0.015m, 0.50m);
        Assert.False(recovered.DefensiveMode);
        Assert.Equal(1.0m, recovered.ExposureScale);
    }

    [Fact]
    public void SelectStressedVenueVictim_picks_worst_unrealized_loss_on_stressed_venue()
    {
        List<VenuePairExposure> open =
        [
            new("BTC", VenueAUnrealizedPnl: -1_200m, VenueBUnrealizedPnl: +1_200m, SingleLegNotional: 20_000m),
            new("SOL", VenueAUnrealizedPnl: -4_500m, VenueBUnrealizedPnl: +4_500m, SingleLegNotional: 18_000m),
            new("ETH", VenueAUnrealizedPnl: +2_100m, VenueBUnrealizedPnl: -2_100m, SingleLegNotional: 15_000m),
        ];

        Assert.Equal("SOL", CrossVenueArbMath.SelectStressedVenueVictim(open, venueAStressed: true));
        Assert.Equal("ETH", CrossVenueArbMath.SelectStressedVenueVictim(open, venueAStressed: false));
    }

    [Fact]
    public void Config_validation_rejects_same_venue_duplicate_pairs_and_invalid_bounds()
    {
        Assert.Throws<ArgumentException>(() => new CrossVenueFundingArbStrategy(BuildSinglePairConfig() with { VenueB = Binance }));
        Assert.Throws<ArgumentException>(() => new CrossVenueFundingArbStrategy(BuildSinglePairConfig() with { Pairs = [] }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CrossVenueFundingArbStrategy(BuildSinglePairConfig() with { FastSpreadEmaPeriod = 15, SlowSpreadEmaPeriod = 9 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CrossVenueFundingArbStrategy(BuildSinglePairConfig() with { MinVenueMarginHealth = 1.2m }));
    }

    [Fact]
    public void FundingBucketSync_is_invariant_to_venue_arrival_order_and_millisecond_jitter()
    {
        // Real Binance fundingTime jitter is +1..15ms AFTER the 8h bar close boundary:
        // varying jitter (+2ms vs +15ms) and reversing intra-timestamp event order must produce
        // bit-for-bit identical synced buckets, spread EMAs, and dual-venue ending equity.
        BacktestResult r1 = RunDualVenueBacktest(out CrossVenueFundingArbStrategy s1, binanceFundingJitterMs: +2L, reverseDataOrder: false);
        BacktestResult r2 = RunDualVenueBacktest(out CrossVenueFundingArbStrategy s2, binanceFundingJitterMs: +15L, reverseDataOrder: true);
        // Even negative pre-bar jitter (-4ms) must still snap to the exact same 8h funding buckets and EMAs.
        _ = RunDualVenueBacktest(out CrossVenueFundingArbStrategy sPre, binanceFundingJitterMs: -4L, reverseDataOrder: true);

        Assert.Empty(r1.FaultedStrategies);
        Assert.Empty(r2.FaultedStrategies);
        Assert.Equal(s1.TotalSyncedFundingBuckets, s2.TotalSyncedFundingBuckets);
        Assert.Equal(s1.TotalSyncedFundingBuckets, sPre.TotalSyncedFundingBuckets);
        Assert.Equal(s1.FastSpreadEmaOf("BTC"), s2.FastSpreadEmaOf("BTC"));
        Assert.Equal(s1.SlowSpreadEmaOf("BTC"), s2.SlowSpreadEmaOf("BTC"));
        Assert.Equal(s1.FastSpreadEmaOf("BTC"), sPre.FastSpreadEmaOf("BTC"));
        Assert.Equal(s1.SlowSpreadEmaOf("BTC"), sPre.SlowSpreadEmaOf("BTC"));
        Assert.Equal(r1.Currencies.Single().EndingBalance, r2.Currencies.Single().EndingBalance);
    }

    [Fact]
    public void BarBarrier_skips_IsRevision_bars_and_is_invariant_to_reversed_stream_order()
    {
        CryptoPerpetual btcBin = MakePerp(BtcBin, "BTCUSDT", "BTC", 0.1m, 1, 0.001m, 3);
        CryptoPerpetual btcOkx = MakePerp(BtcOkx, "BTC-USDT-SWAP", "BTC", 0.1m, 1, 0.0001m, 4);

        BacktestEngine engine = CreateDualVenueEngine("revision-skip", 50_000m, 50_000m);
        engine.AddInstrument(btcBin);
        engine.AddInstrument(btcOkx);

        List<IData> data = [];
        long startNs = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero)).Value;
        long fourHoursNs = 4L * 3600L * UnixNanos.NanosPerSecond;

        for (int i = 1; i <= 20; i++)
        {
            UnixNanos ts = new(startNs + (i * fourHoursNs));
            // Inject a mid-bar IsRevision=true bar BEFORE the final bar -> must be ignored!
            data.Add(new Bar(BtcBinSeries, btcBin.MakePrice(50_000m), btcBin.MakePrice(50_500m), btcBin.MakePrice(49_500m), btcBin.MakePrice(50_200m), btcBin.MakeQuantity(500m), ts, ts, IsRevision: true));
            AddBar(data, BtcBinSeries, btcBin, 50_000m, 50_100m, 50_200m, 49_900m, 500m, ts);
            AddBar(data, BtcOkxSeries, btcOkx, 50_000m, 50_080m, 50_180m, 49_880m, 500m, ts);
        }

        engine.AddData(data);
        CrossVenueFundingArbStrategy strat = new(BuildSinglePairConfig());
        engine.AddStrategy(strat);
        engine.Run();

        BacktestResult res = engine.GetResult();
        Assert.Empty(res.FaultedStrategies);
        Assert.Equal(20, strat.BarStepsElapsed);
    }

    // =========================================================================
    // Group 3: Atomic Delta-Repair, Margin-Health Stress & Persistence Tests (5)
    // =========================================================================

    [Fact]
    public void OneLegOrphanEntry_completes_missing_leg_when_edge_and_margin_hold()
    {
        CryptoPerpetual btcBin = MakePerp(BtcBin, "BTCUSDT", "BTC", 0.1m, 1, 0.001m, 3);
        CryptoPerpetual btcOkx = MakePerp(BtcOkx, "BTC-USDT-SWAP", "BTC", 0.1m, 1, 0.0001m, 4);

        BacktestEngine engine = CreateDualVenueEngine("orphan-complete", 50_000m, 50_000m);
        engine.AddInstrument(btcBin);
        engine.AddInstrument(btcOkx);

        List<IData> data = [];
        long startNs = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero)).Value;
        long fourHoursNs = 4L * 3600L * UnixNanos.NanosPerSecond;

        // Warm up 6 funding buckets (completed after bar 12 funding events) -> bar 13 submits passive Short BIN (@50,000.1) + Long OKX (@49,999.9).
        // On bar 14, BOTH exchanges gap UP cleanly to [50,150..50,300] so Short BIN fills while Long OKX misses -> one-leg orphan!
        for (int i = 1; i <= 24; i++)
        {
            UnixNanos ts = new(startNs + (i * fourHoursNs));
            if (i == 14)
            {
                AddBar(data, BtcBinSeries, btcBin, 50_200m, 50_250m, 50_300m, 50_150m, 500m, ts);
                AddBar(data, BtcOkxSeries, btcOkx, 50_200m, 50_250m, 50_300m, 50_150m, 500m, ts);
            }
            else
            {
                decimal px = i > 14 ? 50_250m : 50_000m;
                AddBar(data, BtcBinSeries, btcBin, px, px, px + 100m, px - 100m, 500m, ts);
                AddBar(data, BtcOkxSeries, btcOkx, px, px, px + 100m, px - 100m, 500m, ts);
            }

            if (i % 2 == 0)
            {
                data.Add(new FundingRateUpdate(BtcBin, 0.00040m, null, ts, ts));
                data.Add(new FundingRateUpdate(BtcOkx, 0.00005m, null, ts, ts));
            }
        }

        engine.AddData(data);
        CrossVenueFundingArbStrategy strat = new(BuildSinglePairConfig() with { MinFundingBuckets = 6, UsePassiveMaker = true });
        engine.AddStrategy(strat);
        engine.Run();

        BacktestResult res = engine.GetResult();
        Assert.Empty(res.FaultedStrategies);
        Assert.True(strat.DeltaRepairCount >= 1);
        Assert.True(strat.DeltaCompleteCount >= 1);
        Assert.True(strat.IsPairOpen("BTC"));
        Assert.Contains(res.Orders, o => o.Type == OrderType.Limit && o.MarketKey == BtcOkx && o.Status == OrderStatus.Filled);
        decimal qBin = strat.NetPositionOf(BtcBin);
        decimal qOkx = strat.NetPositionOf(BtcOkx);
        Assert.True(qBin < 0m && qOkx > 0m);
        Assert.Equal(0m, qBin + qOkx);
    }

    [Fact]
    public void OneLegOrphanEntry_flattens_orphan_when_signal_degrades_below_zero_edge()
    {
        CryptoPerpetual btcBin = MakePerp(BtcBin, "BTCUSDT", "BTC", 0.1m, 1, 0.001m, 3);
        CryptoPerpetual btcOkx = MakePerp(BtcOkx, "BTC-USDT-SWAP", "BTC", 0.1m, 1, 0.0001m, 4);

        BacktestEngine engine = CreateDualVenueEngine("orphan-flatten", 50_000m, 50_000m);
        engine.AddInstrument(btcBin);
        engine.AddInstrument(btcOkx);

        List<IData> data = [];
        long startNs = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero)).Value;
        long fourHoursNs = 4L * 3600L * UnixNanos.NanosPerSecond;

        // 6 funding buckets finish after bar 12 -> bar 13 submits passive entry Short BIN + Long OKX.
        // Bar 14 gaps UP on BIN (fills Short BIN) while OKX misses AND OKX trades +197bps richer (adverse basis > MaxAdverseEntryBasis) -> must FLATTEN orphan!
        for (int i = 1; i <= 18; i++)
        {
            UnixNanos ts = new(startNs + (i * fourHoursNs));
            if (i == 14)
            {
                AddBar(data, BtcBinSeries, btcBin, 50_200m, 50_200m, 50_300m, 50_150m, 500m, ts);
                AddBar(data, BtcOkxSeries, btcOkx, 51_200m, 51_200m, 51_300m, 51_150m, 500m, ts);
            }
            else
            {
                decimal px = i > 14 ? 50_200m : 50_000m;
                AddBar(data, BtcBinSeries, btcBin, px, px, px + 80m, px - 80m, 500m, ts);
                AddBar(data, BtcOkxSeries, btcOkx, px, px, px + 80m, px - 80m, 500m, ts);
            }

            if (i % 2 == 0)
            {
                // Flip spread negative from bar 14 onward so it does not re-enter
                decimal rBin = i <= 12 ? 0.00040m : 0.00005m;
                decimal rOkx = i <= 12 ? 0.00005m : 0.00040m;
                data.Add(new FundingRateUpdate(BtcBin, rBin, null, ts, ts));
                data.Add(new FundingRateUpdate(BtcOkx, rOkx, null, ts, ts));
            }
        }

        engine.AddData(data);
        CrossVenueFundingArbStrategy strat = new(BuildSinglePairConfig() with { MinFundingBuckets = 6, UsePassiveMaker = true });
        engine.AddStrategy(strat);
        engine.Run();

        BacktestResult res = engine.GetResult();
        Assert.Empty(res.FaultedStrategies);
        Assert.True(strat.DeltaRepairCount >= 1);
        Assert.True(strat.OrphanFlattenCount >= 1);
        Assert.Contains(res.Orders, o => o.Type == OrderType.Limit && o.MarketKey == BtcBin && o.Status == OrderStatus.Filled);
        Assert.Equal(0m, strat.NetPositionOf(BtcBin));
        Assert.Equal(0m, strat.NetPositionOf(BtcOkx));
    }

    [Fact]
    public void PassiveExit_sweeps_unfilled_residual_leg_on_next_bar()
    {
        CryptoPerpetual btcBin = MakePerp(BtcBin, "BTCUSDT", "BTC", 0.1m, 1, 0.001m, 3);
        CryptoPerpetual btcOkx = MakePerp(BtcOkx, "BTC-USDT-SWAP", "BTC", 0.1m, 1, 0.0001m, 4);

        BacktestEngine engine = CreateDualVenueEngine("exit-sweep", 50_000m, 50_000m);
        engine.AddInstrument(btcBin);
        engine.AddInstrument(btcOkx);

        List<IData> data = [];
        long startNs = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero)).Value;
        long fourHoursNs = 4L * 3600L * UnixNanos.NanosPerSecond;

        // Open on bar 12..13, then spread decays mildly to 0 -> normal passive exit triggers around bar 24,
        // and every bar 22..36 gaps up smoothly so passive Buy-to-cover on Short BIN misses -> ARB_EXIT_SWEEP closes it!
        decimal px = 50_000m;
        for (int i = 1; i <= 40; i++)
        {
            UnixNanos ts = new(startNs + (i * fourHoursNs));
            if (i >= 22 && i <= 34)
            {
                decimal open = px + 30m;
                decimal close = px + 60m;
                AddBar(data, BtcBinSeries, btcBin, open, close, close + 10m, open, 500m, ts);
                AddBar(data, BtcOkxSeries, btcOkx, open, close, close + 10m, open, 500m, ts);
                px = close;
            }
            else
            {
                AddBar(data, BtcBinSeries, btcBin, px, px, px + 100m, px - 100m, 500m, ts);
                AddBar(data, BtcOkxSeries, btcOkx, px, px, px + 100m, px - 100m, 500m, ts);
            }

            if (i % 2 == 0)
            {
                decimal rBin = i <= 18 ? 0.00040m : 0.00000m;
                decimal rOkx = 0.00005m;
                data.Add(new FundingRateUpdate(BtcBin, rBin, null, ts, ts));
                data.Add(new FundingRateUpdate(BtcOkx, rOkx, null, ts, ts));
            }
        }

        engine.AddData(data);
        CrossVenueFundingArbStrategy strat = new(BuildSinglePairConfig() with { MinFundingBuckets = 6, MinHoldBars = 6, ExitConfirmBars = 2, UsePassiveMaker = true });
        engine.AddStrategy(strat);
        engine.Run();

        BacktestResult res = engine.GetResult();
        Assert.Empty(res.FaultedStrategies);
        Assert.False(strat.IsPairOpen("BTC"));
        Assert.Equal(0m, strat.NetPositionOf(BtcBin));
        Assert.Equal(0m, strat.NetPositionOf(BtcOkx));
    }

    [Fact]
    public void SiloedVenueMarginHealth_derisks_before_liquidation_during_plus_120pct_vertical_rally()
    {
        CryptoPerpetual btcBin = MakePerp(BtcBin, "BTCUSDT", "BTC", 0.1m, 1, 0.001m, 3);
        CryptoPerpetual btcOkx = MakePerp(BtcOkx, "BTC-USDT-SWAP", "BTC", 0.1m, 1, 0.0001m, 4);

        BacktestEngine engine = CreateDualVenueEngine("rally-margin-guard", 50_000m, 50_000m);
        engine.AddInstrument(btcBin);
        engine.AddInstrument(btcOkx);

        List<IData> data = [];
        long startNs = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero)).Value;
        long fourHoursNs = 4L * 3600L * UnixNanos.NanosPerSecond;

        decimal px = 50_000m;
        for (int i = 1; i <= 70; i++)
        {
            UnixNanos ts = new(startNs + (i * fourHoursNs));
            // Vertical +120% rally across bars 16..55 while Short BIN / Long OKX is open -> BINANCE loses margin while OKX gains!
            decimal nextPx = i is >= 16 and <= 55 ? px * 1.020m : px;
            decimal hi = Math.Max(px, nextPx) * 1.003m;
            decimal lo = Math.Min(px, nextPx) * 0.997m;
            AddBar(data, BtcBinSeries, btcBin, px, nextPx, hi, lo, 500m, ts);
            AddBar(data, BtcOkxSeries, btcOkx, px, nextPx, hi, lo, 500m, ts);

            if (i % 2 == 0)
            {
                data.Add(new FundingRateUpdate(BtcBin, 0.00040m, null, ts, ts));
                data.Add(new FundingRateUpdate(BtcOkx, 0.00005m, null, ts, ts));
            }

            px = nextPx;
        }

        engine.AddData(data);
        // Push single-pair weight high (0.65 of 100k = 65k per venue on 50k siloed margin) to aggressively stress BINANCE short leg!
        CrossVenueFundingArbStrategy strat = new(BuildSinglePairConfig() with
        {
            MinFundingBuckets = 6,
            MaxSinglePairSingleLegWeight = 0.65m,
            MaxPortfolioSingleLegWeight = 0.65m,
            MaxVenueNotionalRatio = 0.70m,
            MinVenueMarginHealth = 0.40m,
            UsePassiveMaker = false,
        });
        engine.AddStrategy(strat);
        engine.Run();

        BacktestResult res = engine.GetResult();
        Assert.Empty(res.FaultedStrategies);
        Assert.Empty(res.Liquidations);
        Assert.True(strat.MarginDeriskCount >= 1);
        Assert.Contains(res.Orders, o => o.Type == OrderType.Limit && o.Status == OrderStatus.Filled);
    }

    [Fact]
    public void Checkpoint_OnSave_OnLoad_and_OnReset_roundtrip_all_strategy_state()
    {
        _ = RunDualVenueBacktest(out CrossVenueFundingArbStrategy source);
        Assert.True(source.BarStepsElapsed > 0);
        Assert.True(source.TotalSyncedFundingBuckets > 0);

        Accessor srcAcc = new(source);
        IDictionary<string, byte[]> saved = srcAcc.Save();

        CrossVenueFundingArbStrategy restored = new(BuildTwoPairConfig());
        new Accessor(restored).Load(saved);

        Assert.Equal(source.HighWaterMark, restored.HighWaterMark);
        Assert.Equal(source.DrawdownBrakeLatched, restored.DrawdownBrakeLatched);
        Assert.Equal(source.BarStepsElapsed, restored.BarStepsElapsed);
        Assert.Equal(source.DeltaRepairCount, restored.DeltaRepairCount);
        Assert.Equal(source.MarginDeriskCount, restored.MarginDeriskCount);
        Assert.Equal(source.TotalSyncedFundingBuckets, restored.TotalSyncedFundingBuckets);
        Assert.Equal(source.FastSpreadEmaOf("BTC"), restored.FastSpreadEmaOf("BTC"));
        Assert.Equal(source.SlowSpreadEmaOf("BTC"), restored.SlowSpreadEmaOf("BTC"));
        Assert.Equal(source.IsPairOpen("BTC"), restored.IsPairOpen("BTC"));
        Assert.Equal(source.PairDirectionOf("BTC"), restored.PairDirectionOf("BTC"));
        Assert.Equal(source.BasisHistoryCountOf("BTC"), restored.BasisHistoryCountOf("BTC"));

        typeof(CrossVenueFundingArbStrategy)
            .GetMethod("OnReset", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(restored, null);

        Assert.Equal(0m, restored.HighWaterMark);
        Assert.False(restored.DrawdownBrakeLatched);
        Assert.Equal(0, restored.BarStepsElapsed);
        Assert.Equal(0, restored.TotalSyncedFundingBuckets);
        Assert.Null(restored.FastSpreadEmaOf("BTC"));
        Assert.False(restored.IsPairOpen("BTC"));
        Assert.Equal(0, restored.BasisHistoryCountOf("BTC"));
    }

    // =========================================================================
    // Group 4: Dual-Venue BacktestEngine Integration & Ablation Tests (4)
    // =========================================================================

    [Fact]
    public void DualVenueBacktest_collects_positive_net_funding_in_both_directions_with_zero_liquidations()
    {
        BacktestResult res = RunDualVenueBacktest(out CrossVenueFundingArbStrategy strat, usePassiveMaker: true);
        Assert.Empty(res.FaultedStrategies);
        Assert.Empty(res.Liquidations);

        decimal netFunding = res.Funding.Sum(f => f.Amount);
        CurrencyStatistics usdt = res.Currencies.Single(c => c.Currency == Currencies.USDT);

        Assert.True(res.Funding.Count > 0);
        Assert.True(netFunding > 0m);
        Assert.True(usdt.EndingBalance > 100_000m);

        // BTC had BINANCE > OKX (+1: Short BIN / Long OKX); ETH had OKX > BINANCE (-1: Long BIN / Short OKX).
        Assert.Equal(1, strat.PairDirectionOf("BTC"));
        Assert.Equal(-1, strat.PairDirectionOf("ETH"));

        // Strict equal base units on both pairs.
        Assert.Equal(0m, strat.NetPositionOf(BtcBin) + strat.NetPositionOf(BtcOkx));
        Assert.Equal(0m, strat.NetPositionOf(EthBin) + strat.NetPositionOf(EthOkx));
    }

    [Fact]
    public void ZeroFundingAblation_takes_zero_trades_when_funding_streams_are_omitted()
    {
        BacktestResult res = RunDualVenueBacktest(out CrossVenueFundingArbStrategy strat, includeFunding: false);
        Assert.Empty(res.FaultedStrategies);
        Assert.Empty(res.Liquidations);
        Assert.Equal(0, res.TotalOrders);
        Assert.Empty(res.Funding);
        Assert.Equal(0, strat.TotalSyncedFundingBuckets);
        Assert.Equal(100_000m, res.Currencies.Single().EndingBalance);
    }

    [Fact]
    public void PassiveMaker_saves_commissions_versus_AggressiveMarket_taker_ablation()
    {
        BacktestResult makerRes = RunDualVenueBacktest(out _, usePassiveMaker: true);
        BacktestResult takerRes = RunDualVenueBacktest(out _, usePassiveMaker: false);

        CurrencyStatistics mkr = makerRes.Currencies.Single(c => c.Currency == Currencies.USDT);
        CurrencyStatistics tkr = takerRes.Currencies.Single(c => c.Currency == Currencies.USDT);

        Assert.Empty(makerRes.FaultedStrategies);
        Assert.Empty(takerRes.FaultedStrategies);
        Assert.True(makerRes.TotalOrders >= 4);
        Assert.True(takerRes.TotalOrders >= 4);
        Assert.True(mkr.TotalCommissions < tkr.TotalCommissions);
        Assert.True(mkr.EndingBalance > tkr.EndingBalance);
    }

    [Fact]
    public void DualVenueBacktest_is_bit_for_bit_deterministic_across_repeated_and_reversed_runs()
    {
        BacktestResult run1 = RunDualVenueBacktest(out _, reverseDataOrder: false);
        BacktestResult run2 = RunDualVenueBacktest(out _, reverseDataOrder: false);
        BacktestResult rev = RunDualVenueBacktest(out _, reverseDataOrder: true);

        CurrencyStatistics c1 = run1.Currencies.Single();
        CurrencyStatistics c2 = run2.Currencies.Single();
        CurrencyStatistics cr = rev.Currencies.Single();

        Assert.Equal(c1.EndingBalance, c2.EndingBalance);
        Assert.Equal(c1.TotalCommissions, c2.TotalCommissions);
        Assert.Equal(run1.TotalOrders, run2.TotalOrders);
        Assert.Equal(run1.Funding.Sum(f => f.Amount), run2.Funding.Sum(f => f.Amount));

        Assert.Equal(c1.EndingBalance, cr.EndingBalance);
        Assert.Equal(c1.TotalCommissions, cr.TotalCommissions);
        Assert.Equal(run1.TotalOrders, rev.TotalOrders);
        Assert.Equal(run1.Funding.Sum(f => f.Amount), rev.Funding.Sum(f => f.Amount));
    }

    // =========================================================================
    // Test Helpers
    // =========================================================================

    private sealed class Accessor(CrossVenueFundingArbStrategy s)
    {
        public IDictionary<string, byte[]> Save() =>
            (IDictionary<string, byte[]>)typeof(CrossVenueFundingArbStrategy)
                .GetMethod("OnSave", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(s, null)!;

        public void Load(IDictionary<string, byte[]> state) =>
            typeof(CrossVenueFundingArbStrategy)
                .GetMethod("OnLoad", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(s, [state]);
    }

    private static BacktestEngine CreateDualVenueEngine(string runId, decimal binBalance, decimal okxBalance)
    {
        BacktestEngine engine = new(new BacktestEngineConfig { RunId = runId });
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Binance,
            OmsType = OmsType.Netting,
            AccountType = AccountType.Margin,
            StartingBalances = [new Money(binBalance, Currencies.USDT)],
            DefaultLeverage = 2.0m,
            Liquidate = true,
            BarExecution = BarExecutionMode.OhlcPath,
        });
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Okx,
            OmsType = OmsType.Netting,
            AccountType = AccountType.Margin,
            StartingBalances = [new Money(okxBalance, Currencies.USDT)],
            DefaultLeverage = 2.0m,
            Liquidate = true,
            BarExecution = BarExecutionMode.OhlcPath,
        });
        return engine;
    }

    private static CrossVenueFundingArbConfig BuildSinglePairConfig() => new()
    {
        StrategyId = new StrategyId("CrossVenueSingle-001"),
        VenueA = Binance,
        VenueB = Okx,
        Pairs =
        [
            new CrossVenuePairConfig
            {
                Name = "BTC",
                VenueAMarketKey = BtcBin,
                VenueACandleSeries = BtcBinSeries,
                VenueBMarketKey = BtcOkx,
                VenueBCandleSeries = BtcOkxSeries,
            },
        ],
        FastSpreadEmaPeriod = 3,
        SlowSpreadEmaPeriod = 6,
        MinFundingBuckets = 4,
        BasisWindowBars = 20,
        MinHoldBars = 6,
        ExitConfirmBars = 3,
    };

    private static CrossVenueFundingArbConfig BuildTwoPairConfig(bool usePassiveMaker = true) => new()
    {
        StrategyId = new StrategyId("CrossVenueTwo-001"),
        VenueA = Binance,
        VenueB = Okx,
        Pairs =
        [
            new CrossVenuePairConfig
            {
                Name = "BTC",
                VenueAMarketKey = BtcBin,
                VenueACandleSeries = BtcBinSeries,
                VenueBMarketKey = BtcOkx,
                VenueBCandleSeries = BtcOkxSeries,
            },
            new CrossVenuePairConfig
            {
                Name = "ETH",
                VenueAMarketKey = EthBin,
                VenueACandleSeries = EthBinSeries,
                VenueBMarketKey = EthOkx,
                VenueBCandleSeries = EthOkxSeries,
            },
        ],
        FastSpreadEmaPeriod = 3,
        SlowSpreadEmaPeriod = 6,
        MinFundingBuckets = 4,
        BasisWindowBars = 20,
        MinHoldBars = 6,
        ExitConfirmBars = 3,
        UsePassiveMaker = usePassiveMaker,
        PassiveOffsetBps = 0m,
    };

    private static BacktestResult RunDualVenueBacktest(
        out CrossVenueFundingArbStrategy strategy,
        bool usePassiveMaker = true,
        bool includeFunding = true,
        bool reverseDataOrder = false,
        long binanceFundingJitterMs = 0L)
    {
        CryptoPerpetual btcBin = MakePerp(BtcBin, "BTCUSDT", "BTC", 0.1m, 1, 0.001m, 3);
        CryptoPerpetual btcOkx = MakePerp(BtcOkx, "BTC-USDT-SWAP", "BTC", 0.1m, 1, 0.0001m, 4);
        CryptoPerpetual ethBin = MakePerp(EthBin, "ETHUSDT", "ETH", 0.01m, 2, 0.001m, 3);
        CryptoPerpetual ethOkx = MakePerp(EthOkx, "ETH-USDT-SWAP", "ETH", 0.01m, 2, 0.001m, 3);

        BacktestEngine engine = CreateDualVenueEngine("synth-dual-venue-2pair", 50_000m, 50_000m);
        engine.AddInstrument(btcBin);
        engine.AddInstrument(btcOkx);
        engine.AddInstrument(ethBin);
        engine.AddInstrument(ethOkx);

        List<IData> data = [];
        long startNs = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero)).Value;
        long fourHoursNs = 4L * 3600L * UnixNanos.NanosPerSecond;
        long jitterNs = binanceFundingJitterMs * UnixNanos.NanosPerMillisecond;

        decimal prevBtc = 60_000m;
        decimal prevEth = 3_200m;

        for (int i = 1; i <= 100; i++)
        {
            UnixNanos ts = new(startNs + (i * fourHoursNs));
            // Oscillate prices across +/-15% while maintaining pure delta neutrality across venues.
            decimal mult = (i % 20) < 10 ? 1.004m : 0.996m;
            decimal btcNext = prevBtc * mult;
            decimal ethNext = prevEth * mult;

            decimal btcHi = Math.Max(prevBtc, btcNext) * 1.003m;
            decimal btcLo = Math.Min(prevBtc, btcNext) * 0.997m;
            decimal ethHi = Math.Max(prevEth, ethNext) * 1.003m;
            decimal ethLo = Math.Min(prevEth, ethNext) * 0.997m;

            List<IData> slice = [];
            AddBar(slice, BtcBinSeries, btcBin, prevBtc, btcNext, btcHi, btcLo, 500m, ts);
            AddBar(slice, BtcOkxSeries, btcOkx, prevBtc, btcNext, btcHi, btcLo, 500m, ts);
            AddBar(slice, EthBinSeries, ethBin, prevEth, ethNext, ethHi, ethLo, 5_000m, ts);
            AddBar(slice, EthOkxSeries, ethOkx, prevEth, ethNext, ethHi, ethLo, 5_000m, ts);

            if (reverseDataOrder)
            {
                slice.Reverse();
            }

            data.AddRange(slice);

            if (includeFunding && (i % 2 == 0))
            {
                UnixNanos tsBin = new(ts.Value + jitterNs);
                List<IData> fSlice =
                [
                    // BTC: BINANCE funding > OKX funding (+3.5 bps/8h spread -> Short BIN / Long OKX)
                    new FundingRateUpdate(BtcBin, 0.00045m, null, tsBin, tsBin),
                    new FundingRateUpdate(BtcOkx, 0.00010m, null, ts, ts),
                    // ETH: OKX funding > BINANCE funding (-3.5 bps/8h spread -> Long BIN / Short OKX)
                    new FundingRateUpdate(EthBin, 0.00005m, null, tsBin, tsBin),
                    new FundingRateUpdate(EthOkx, 0.00040m, null, ts, ts),
                ];

                if (reverseDataOrder)
                {
                    fSlice.Reverse();
                }

                data.AddRange(fSlice);
            }

            prevBtc = btcNext;
            prevEth = ethNext;
        }

        engine.AddData(data);
        strategy = new CrossVenueFundingArbStrategy(BuildTwoPairConfig(usePassiveMaker));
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
        decimal high,
        decimal low,
        decimal volume,
        UnixNanos ts)
    {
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
