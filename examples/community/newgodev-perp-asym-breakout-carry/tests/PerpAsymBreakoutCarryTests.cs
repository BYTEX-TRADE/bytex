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

namespace Newgodev.Strategies.PerpAsymBreakoutCarry.Tests;

public sealed class PerpAsymBreakoutCarryTests
{
    private static readonly Venue Binance = new("BINANCE");
    private static readonly MarketKey BtcKey = MarketKey.Parse("bx-market:v2/BINANCE/BTCUSDT-PERP");
    private static readonly MarketKey EthKey = MarketKey.Parse("bx-market:v2/BINANCE/ETHUSDT-PERP");
    private static readonly CandleSeries BtcSeries = CandleSeries.Parse("bx-candle:v2/BINANCE/BTCUSDT-PERP/hour/4/last/provider");
    private static readonly CandleSeries EthSeries = CandleSeries.Parse("bx-candle:v2/BINANCE/ETHUSDT-PERP/hour/4/last/provider");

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
    public void DecimalSqrt_UpdateEma_and_WilderAtr_match_exact_decimal_values()
    {
        Assert.Equal(0m, AsymBreakoutMath.ComputeDecimalSqrt(0m));
        Assert.Equal(0m, AsymBreakoutMath.ComputeDecimalSqrt(-1m));
        Assert.True(Math.Abs(AsymBreakoutMath.ComputeDecimalSqrt(81m) - 9m) < 1e-15m);
        Assert.True(Math.Abs(AsymBreakoutMath.ComputeDecimalSqrt(0.0009m) - 0.03m) < 1e-15m);

        decimal? ema = AsymBreakoutMath.UpdateEma(null, 100m, 9);
        Assert.Equal(100m, ema);
        ema = AsymBreakoutMath.UpdateEma(ema, 105m, 9);
        Assert.Equal(101m, ema);

        decimal? atr = AsymBreakoutMath.UpdateWilderAtr(null, 10m, 5);
        Assert.Equal(10m, atr);
        atr = AsymBreakoutMath.UpdateWilderAtr(atr, 15m, 5);
        Assert.Equal(11m, atr);
    }

    [Fact]
    public void ComputeTrueRange_captures_gaps_and_intraday_ranges()
    {
        Assert.Equal(6m, AsymBreakoutMath.ComputeTrueRange(105m, 99m, null));
        Assert.Equal(6m, AsymBreakoutMath.ComputeTrueRange(105m, 99m, 100m));
        Assert.Equal(12m, AsymBreakoutMath.ComputeTrueRange(112m, 108m, 100m));
        Assert.Equal(15m, AsymBreakoutMath.ComputeTrueRange(90m, 85m, 100m));
    }

    [Fact]
    public void ComputeCloseLocationValue_measures_bar_conviction_and_handles_flat_bar()
    {
        Assert.Equal(1.0m, AsymBreakoutMath.ComputeCloseLocationValue(110m, 100m, 110m));
        Assert.Equal(0.0m, AsymBreakoutMath.ComputeCloseLocationValue(110m, 100m, 100m));
        Assert.Equal(0.7m, AsymBreakoutMath.ComputeCloseLocationValue(110m, 100m, 107m));
        Assert.Equal(0.5m, AsymBreakoutMath.ComputeCloseLocationValue(100m, 100m, 100m));
    }

    [Fact]
    public void PriorHighestHigh_and_PriorLowestLow_slice_tail_window_accurately()
    {
        decimal[] highs = [200m, 101m, 105m, 103m];
        decimal[] lows = [50m, 99m, 95m, 97m];
        Assert.Equal(105m, AsymBreakoutMath.ComputePriorHighestHigh(highs, 3));
        Assert.Equal(95m, AsymBreakoutMath.ComputePriorLowestLow(lows, 3));
    }

    [Fact]
    public void ComputeFundingCrowding_computes_exact_mean_std_and_zscore()
    {
        decimal[] hist = [0.0001m, 0.0001m, 0.0001m, 0.0003m, 0.0003m, 0.0003m];
        Assert.False(AsymBreakoutMath.ComputeFundingCrowding(hist, 0.0004m, 10).IsReady);

        FundingCrowdingStats st = AsymBreakoutMath.ComputeFundingCrowding(hist, 0.0004m, 4);
        Assert.True(st.IsReady);
        Assert.Equal(0.0002m, st.RollingMean);
        Assert.True(Math.Abs(st.RollingStd - 0.0001m) < 1e-12m);
        Assert.True(Math.Abs(st.ZScore - 2.0m) < 1e-9m);
    }

    [Fact]
    public void FundingCarryGate_vetoes_crowded_entries_and_tilts_positive_carry()
    {
        FundingCrowdingStats crowdedLong = new(true, 0.0002m, 0.00005m, 0.00005m, 2.5m);
        Assert.Equal(0m, AsymBreakoutMath.EvaluateFundingCarryGate(1, crowdedLong, 0.00045m, 2.0m, 0.00035m, -1.75m, 1.0m, 1.15m, 0.75m));
        // Short earns positive carry on crowded-long regime -> bonus multiplier!
        Assert.Equal(1.15m, AsymBreakoutMath.EvaluateFundingCarryGate(-1, crowdedLong, 0.00045m, 2.0m, 0.00035m, -1.75m, 1.0m, 1.15m, 0.75m));

        FundingCrowdingStats crowdedShort = new(true, -0.0002m, 0.00005m, 0.0001m, -2.0m);
        Assert.Equal(0m, AsymBreakoutMath.EvaluateFundingCarryGate(-1, crowdedShort, 0.00045m, 2.0m, 0.00035m, -1.75m, 1.0m, 1.15m, 0.75m));
        Assert.Equal(1.15m, AsymBreakoutMath.EvaluateFundingCarryGate(1, crowdedShort, 0.00045m, 2.0m, 0.00035m, -1.75m, 1.0m, 1.15m, 0.75m));

        FundingCrowdingStats mildLong = new(true, 0.00015m, 0.00008m, 0.00005m, 1.4m);
        Assert.Equal(0.75m, AsymBreakoutMath.EvaluateFundingCarryGate(1, mildLong, 0.00045m, 2.0m, 0.00035m, -1.75m, 1.0m, 1.15m, 0.75m));
    }

    [Fact]
    public void BreakoutEntry_triggers_long_with_atr_buffer_and_positive_carry_tilt()
    {
        decimal[] highs = Enumerable.Repeat(100m, 10).ToArray();
        decimal[] lows = Enumerable.Repeat(90m, 10).ToArray();
        FundingCrowdingStats negCarryForShort = new(true, -0.00005m, 0m, 0.00005m, -1.0m);

        // Prior HH = 100, ATR = 2, buffer = 0.25 -> trigger = 100.50; close = 102.0 (inside maxChase 104.0), CLV = 0.80.
        EntryEvaluation res = AsymBreakoutMath.EvaluateBreakoutEntry(
            high: 102.5m, low: 100.0m, close: 102.0m, fastEma: 99m, slowEma: 95m,
            atr: 2m, baselineAtr: 2m, priorHighs: highs, priorLows: lows, funding: negCarryForShort,
            longLookback: 5, shortLookback: 4, entryAtrBuffer: 0.25m, maxChaseAtr: 2.0m,
            maxVolExpansionRatio: 1.85m, minCloseConviction: 0.55m, longStopAtrMult: 2.5m, shortStopAtrMult: 2.25m,
            longRiskPct: 0.01m, shortRiskPct: 0.0075m, maxLongFundingRate: 0.00045m, maxLongFundingZ: 2.0m,
            maxShortAdverseFundingRate: 0.00035m, minShortFundingZ: -1.75m, mildCrowdingZ: 1.0m,
            positiveCarryBonusMult: 1.15m, mildCrowdingScaleMult: 0.75m, longInCooldown: false, shortInCooldown: false);

        Assert.Equal(BreakoutSignal.LongBreakout, res.Signal);
        Assert.Equal(97.0m, res.InitialStopPrice);
        Assert.Equal(5.0m, res.InitialRiskPerUnit);
        Assert.Equal(1.15m, res.FundingRiskMultiplier);
        Assert.Equal(0.01m, res.BaseRiskPct);
    }

    [Fact]
    public void BreakoutEntry_blocks_noise_wick_overchase_vol_blowoff_and_cooldown()
    {
        decimal[] highs = Enumerable.Repeat(100m, 10).ToArray();
        decimal[] lows = Enumerable.Repeat(90m, 10).ToArray();
        FundingCrowdingStats neutral = default;

        // 1. Inside ATR buffer (100.40 <= 100.50).
        Assert.Equal(BreakoutSignal.None, AsymBreakoutMath.EvaluateBreakoutEntry(
            100.5m, 99.5m, 100.4m, 99m, 95m, 2m, 2m, highs, lows, neutral,
            5, 4, 0.25m, 2.0m, 1.85m, 0.55m, 2.5m, 2.25m, 0.01m, 0.0075m,
            0.00045m, 2.0m, 0.00035m, -1.75m, 1.0m, 1.15m, 0.75m, false, false).Signal);

        // 2. Weak close conviction (shooting star rejection: CLV = 0.25 < 0.55).
        Assert.Equal(BreakoutSignal.None, AsymBreakoutMath.EvaluateBreakoutEntry(
            105m, 101m, 102m, 99m, 95m, 2m, 2m, highs, lows, neutral,
            5, 4, 0.25m, 2.0m, 1.85m, 0.55m, 2.5m, 2.25m, 0.01m, 0.0075m,
            0.00045m, 2.0m, 0.00035m, -1.75m, 1.0m, 1.15m, 0.75m, false, false).Signal);

        // 3. Over-chased extension (105 - 100 = 5 > 2.0 * 2 = 4).
        Assert.Equal(BreakoutSignal.None, AsymBreakoutMath.EvaluateBreakoutEntry(
            105.5m, 103m, 105m, 99m, 95m, 2m, 2m, highs, lows, neutral,
            5, 4, 0.25m, 2.0m, 1.85m, 0.55m, 2.5m, 2.25m, 0.01m, 0.0075m,
            0.00045m, 2.0m, 0.00035m, -1.75m, 1.0m, 1.15m, 0.75m, false, false).Signal);

        // 4. Volatility blow-off (ATR 4 / baseline 2 = 2.0 > 1.85).
        Assert.Equal(BreakoutSignal.None, AsymBreakoutMath.EvaluateBreakoutEntry(
            102.5m, 100m, 102m, 99m, 95m, 4m, 2m, highs, lows, neutral,
            5, 4, 0.25m, 2.0m, 1.85m, 0.55m, 2.5m, 2.25m, 0.01m, 0.0075m,
            0.00045m, 2.0m, 0.00035m, -1.75m, 1.0m, 1.15m, 0.75m, false, false).Signal);

        // 5. Long cooldown active.
        Assert.Equal(BreakoutSignal.None, AsymBreakoutMath.EvaluateBreakoutEntry(
            102.5m, 100m, 102m, 99m, 95m, 2m, 2m, highs, lows, neutral,
            5, 4, 0.25m, 2.0m, 1.85m, 0.55m, 2.5m, 2.25m, 0.01m, 0.0075m,
            0.00045m, 2.0m, 0.00035m, -1.75m, 1.0m, 1.15m, 0.75m, longInCooldown: true, shortInCooldown: false).Signal);
    }

    [Fact]
    public void BreakoutEntry_triggers_asymmetric_short_with_shorter_lookback()
    {
        decimal[] highs = Enumerable.Repeat(110m, 10).ToArray();
        decimal[] lows = Enumerable.Repeat(100m, 10).ToArray();
        FundingCrowdingStats positiveFunding = new(true, 0.00010m, 0.00005m, 0.00005m, 1.0m);

        // Only 4 bars of lows available (shortLookback=4 passes even though longLookback=8 would not).
        EntryEvaluation res = AsymBreakoutMath.EvaluateBreakoutEntry(
            high: 100.2m, low: 97.5m, close: 98.0m, fastEma: 102m, slowEma: 106m,
            atr: 2m, baselineAtr: 2m, priorHighs: highs[..4], priorLows: lows[..4], funding: positiveFunding,
            longLookback: 8, shortLookback: 4, entryAtrBuffer: 0.25m, maxChaseAtr: 2.0m,
            maxVolExpansionRatio: 1.85m, minCloseConviction: 0.55m, longStopAtrMult: 2.5m, shortStopAtrMult: 2.25m,
            longRiskPct: 0.01m, shortRiskPct: 0.0075m, maxLongFundingRate: 0.00045m, maxLongFundingZ: 2.0m,
            maxShortAdverseFundingRate: 0.00035m, minShortFundingZ: -1.75m, mildCrowdingZ: 1.0m,
            positiveCarryBonusMult: 1.15m, mildCrowdingScaleMult: 0.75m, longInCooldown: false, shortInCooldown: false);

        Assert.Equal(BreakoutSignal.ShortBreakdown, res.Signal);
        Assert.Equal(102.5m, res.InitialStopPrice);
        Assert.Equal(4.5m, res.InitialRiskPerUnit);
        Assert.Equal(1.15m, res.FundingRiskMultiplier);
        Assert.Equal(0.0075m, res.BaseRiskPct);
    }

    [Fact]
    public void OpenPositionExit_locks_fee_buffered_breakeven_and_never_loosens_stop()
    {
        FundingCrowdingStats neutral = default;
        // Long entry 100, risk 5 (stop 95), close jumps to 108 (+1.6R >= 1.5R trigger, >= 1.0R trail arm).
        ExitEvaluation ev1 = AsymBreakoutMath.EvaluateOpenPositionExit(
            1, 108m, 100m, 5m, 95m, 100m, false, 2m, 90m, neutral,
            1.5m, 0.0025m, 1.0m, 3.5m, 3.0m, 2.5m, -2.2m, 2.0m, 1.75m, 0.0008m, true);
        Assert.Equal(PositionExitReason.None, ev1.Reason);
        Assert.True(ev1.BreakevenLocked);
        // Trail = 108 - 3.5*2 = 101 > BE 100.25 -> monotonic trail wins.
        Assert.Equal(101m, ev1.UpdatedStopPrice);
        Assert.Equal(108m, ev1.UpdatedPeakOrTrough);

        // Pullback to 104: stop must NOT loosen below 101.
        ExitEvaluation ev2 = AsymBreakoutMath.EvaluateOpenPositionExit(
            1, 104m, 100m, 5m, ev1.UpdatedStopPrice, ev1.UpdatedPeakOrTrough, ev1.BreakevenLocked, 2m, 90m, neutral,
            1.5m, 0.0025m, 1.0m, 3.5m, 3.0m, 2.5m, -2.2m, 2.0m, 1.75m, 0.0008m, true);
        Assert.Equal(PositionExitReason.None, ev2.Reason);
        Assert.Equal(101m, ev2.UpdatedStopPrice);
    }

    [Fact]
    public void OpenPositionExit_tightens_trail_dynamically_on_funding_climax()
    {
        FundingCrowdingStats euphoria = new(true, 0.0003m, 0.00005m, 0.00008m, 2.8m);
        // Long entry 100, peak 120, ATR 2: normal trail = 113 (3.5x), climax trail = 116 (2.0x).
        ExitEvaluation ev = AsymBreakoutMath.EvaluateOpenPositionExit(
            1, 120m, 100m, 5m, 100.25m, 118m, true, 2m, 90m, euphoria,
            1.5m, 0.0025m, 1.0m, 3.5m, 3.0m, 2.5m, -2.2m, 2.0m, 1.75m, 0.0008m, true);
        Assert.True(ev.ClimaxTrailTightened);
        Assert.Equal(116m, ev.UpdatedStopPrice);

        FundingCrowdingStats panic = new(true, -0.0003m, -0.00005m, 0.00008m, -2.5m);
        // Short entry 100, trough 80, ATR 2: normal trail = 86 (3.0x), climax trail = 83.5 (1.75x).
        ExitEvaluation shortEv = AsymBreakoutMath.EvaluateOpenPositionExit(
            -1, 80m, 100m, 5m, 99.75m, 82m, true, 2m, 110m, panic,
            1.5m, 0.0025m, 1.0m, 3.5m, 3.0m, 2.5m, -2.2m, 2.0m, 1.75m, 0.0008m, true);
        Assert.True(shortEv.ClimaxTrailTightened);
        Assert.Equal(83.5m, shortEv.UpdatedStopPrice);
    }

    [Fact]
    public void OpenPositionExit_fires_emergency_funding_stop_trailing_and_trend_flip()
    {
        FundingCrowdingStats bleedLong = new(true, 0.0009m, 0.0001m, 0.0001m, 3.0m);
        Assert.Equal(PositionExitReason.EmergencyFunding, AsymBreakoutMath.EvaluateOpenPositionExit(
            1, 105m, 100m, 5m, 95m, 105m, false, 2m, 90m, bleedLong,
            1.5m, 0.0025m, 1.0m, 3.5m, 3.0m, 2.5m, -2.2m, 2.0m, 1.75m, 0.0008m, true).Reason);

        FundingCrowdingStats neutral = default;
        Assert.Equal(PositionExitReason.StopLoss, AsymBreakoutMath.EvaluateOpenPositionExit(
            1, 94m, 100m, 5m, 95m, 102m, false, 2m, 90m, neutral,
            1.5m, 0.0025m, 1.0m, 3.5m, 3.0m, 2.5m, -2.2m, 2.0m, 1.75m, 0.0008m, true).Reason);

        Assert.Equal(PositionExitReason.TrailingStop, AsymBreakoutMath.EvaluateOpenPositionExit(
            1, 103m, 100m, 5m, 104m, 110m, true, 2m, 90m, neutral,
            1.5m, 0.0025m, 1.0m, 3.5m, 3.0m, 2.5m, -2.2m, 2.0m, 1.75m, 0.0008m, true).Reason);

        Assert.Equal(PositionExitReason.TrendFlip, AsymBreakoutMath.EvaluateOpenPositionExit(
            1, 99m, 100m, 5m, 95m, 101m, false, 2m, 99.5m, neutral,
            1.5m, 0.0025m, 1.0m, 3.5m, 3.0m, 2.5m, -2.2m, 2.0m, 1.75m, 0.0008m, true).Reason);
    }

    [Fact]
    public void TargetPositionWeight_normalizes_by_stop_distance_and_enforces_cap()
    {
        // entry = 100, risk = 5 (stopPct = 0.05), baseRisk = 0.01 -> raw weight = 0.20.
        decimal w = AsymBreakoutMath.ComputeTargetPositionWeight(100m, 5m, 0.01m, 1.0m, 1.0m, 0.40m);
        Assert.Equal(0.20m, w);

        // Positive carry tilt 1.15x -> 0.23.
        Assert.Equal(0.23m, AsymBreakoutMath.ComputeTargetPositionWeight(100m, 5m, 0.01m, 1.15m, 1.0m, 0.40m));

        // Tight stop (stopPct = 0.01) -> raw 1.00 clamped to maxSingleAssetWeight 0.40 * drawdownScale 0.5 = 0.20.
        Assert.Equal(0.20m, AsymBreakoutMath.ComputeTargetPositionWeight(100m, 1m, 0.01m, 1.0m, 0.5m, 0.40m));
    }

    [Fact]
    public void DrawdownBrake_latches_and_recovers_with_hysteresis()
    {
        var ok = AsymBreakoutMath.EvaluateDrawdownBrake(100_000m, 100_000m, false, 0.10m, 0.20m, 0.05m, 0.45m);
        Assert.Equal(1m, ok.ExposureScale);
        Assert.False(ok.DefensiveMode);

        var mid = AsymBreakoutMath.EvaluateDrawdownBrake(85_000m, 100_000m, false, 0.10m, 0.20m, 0.05m, 0.45m);
        Assert.Equal(0.725m, mid.ExposureScale);
        Assert.False(mid.DefensiveMode);

        var hard = AsymBreakoutMath.EvaluateDrawdownBrake(79_000m, 100_000m, false, 0.10m, 0.20m, 0.05m, 0.45m);
        Assert.True(hard.DefensiveMode);
        Assert.Equal(0.45m, hard.ExposureScale);

        var stillDefensive = AsymBreakoutMath.EvaluateDrawdownBrake(92_000m, 100_000m, true, 0.10m, 0.20m, 0.05m, 0.45m);
        Assert.True(stillDefensive.DefensiveMode);

        var recovered = AsymBreakoutMath.EvaluateDrawdownBrake(96_000m, 100_000m, true, 0.10m, 0.20m, 0.05m, 0.45m);
        Assert.False(recovered.DefensiveMode);
        Assert.Equal(1m, recovered.ExposureScale);
    }

    [Fact]
    public void Config_validation_rejects_invalid_ema_conviction_and_duplicate_assets()
    {
        PerpAssetConfig[] btc = [new() { MarketKey = BtcKey, CandleSeries = BtcSeries }];

        Assert.Throws<ArgumentOutOfRangeException>(() => new PerpAsymBreakoutCarryStrategy(new PerpAsymBreakoutCarryConfig
        {
            Venue = Binance,
            Assets = btc,
            FastEmaPeriod = 200,
            SlowEmaPeriod = 100,
        }));

        Assert.Throws<ArgumentOutOfRangeException>(() => new PerpAsymBreakoutCarryStrategy(new PerpAsymBreakoutCarryConfig
        {
            Venue = Binance,
            Assets = btc,
            MinCloseConviction = 0.30m,
        }));

        Assert.Throws<ArgumentException>(() => new PerpAsymBreakoutCarryStrategy(new PerpAsymBreakoutCarryConfig
        {
            Venue = Binance,
            Assets = [btc[0], btc[0]],
        }));
    }

    [Fact]
    public void Plugin_metadata_matches_expected_id_and_version()
    {
        PerpAsymBreakoutCarryPlugin plugin = new();
        Assert.Equal("newgodev.perp-asym-breakout-carry", plugin.Id);
        Assert.Equal("1.0.0", plugin.Version);
    }

    [Fact]
    public void Synthetic_bull_breakout_and_bear_breakdown_both_execute_and_collect_funding()
    {
        BacktestResult res = RunSyntheticBacktest(out PerpAsymBreakoutCarryStrategy strat, reverseArrival: false);
        Assert.Empty(res.FaultedStrategies);
        Assert.True(res.TotalOrders >= 4, $"Expected >=4 orders across long & short cycles, got {res.TotalOrders}");
        Assert.NotEmpty(res.Funding);
        Assert.True(strat.TotalFundingUpdatesObserved > 0);
        Assert.True(strat.BarsObservedOf(BtcKey) > 0);
    }

    [Fact]
    public void Synthetic_backtest_is_invariant_to_intra_timestamp_bar_arrival_order()
    {
        BacktestResult r1 = RunSyntheticBacktest(out PerpAsymBreakoutCarryStrategy s1, reverseArrival: false);
        BacktestResult r2 = RunSyntheticBacktest(out PerpAsymBreakoutCarryStrategy s2, reverseArrival: true);

        Assert.Empty(r1.FaultedStrategies);
        Assert.Empty(r2.FaultedStrategies);
        Assert.Equal(r1.TotalOrders, r2.TotalOrders);
        Assert.Equal(r1.TotalPositions, r2.TotalPositions);
        Assert.Equal(
            r1.Currencies.Single(c => c.Currency == Currencies.USDT).EndingBalance,
            r2.Currencies.Single(c => c.Currency == Currencies.USDT).EndingBalance);
        Assert.Equal(s1.HighWaterMark, s2.HighWaterMark);
        Assert.Equal(s1.BarStepsElapsed, s2.BarStepsElapsed);
    }

    [Fact]
    public void Synthetic_extreme_adverse_funding_triggers_emergency_exit()
    {
        CryptoPerpetual btc = MakePerp(BtcKey, "BTCUSDT");
        BacktestEngine engine = new(new BacktestEngineConfig { RunId = "synth-emerg-funding" });
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Binance,
            OmsType = OmsType.Netting,
            AccountType = AccountType.Margin,
            StartingBalances = [new Money(100_000m, Currencies.USDT)],
            DefaultLeverage = 2.0m,
            BarExecution = BarExecutionMode.OhlcPath,
        });
        engine.AddInstrument(btc);

        List<IData> data = new();
        long startNs = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero)).Value;
        long fourHoursNs = 4L * 3600L * UnixNanos.NanosPerSecond;
        decimal px = 50_000m;

        for (int i = 1; i <= 70; i++)
        {
            UnixNanos ts = new(startNs + (i * fourHoursNs));
            decimal next = i switch
            {
                <= 30 => px * 1.002m,
                31 => px * 1.022m, // Strong breakout above prior 10-bar high.
                _ => px * 1.001m,
            };

            AddBar(data, BtcSeries, btc, px, next, Math.Max(px, next) * 1.001m, Math.Min(px, next) * 0.999m, 50m, ts);
            if (i % 2 == 0)
            {
                decimal rate = i <= 36 ? 0.00005m : 0.00150m; // Spikes far above emergency 0.00080.
                data.Add(new FundingRateUpdate(BtcKey, rate, null, ts, ts));
            }

            px = next;
        }

        engine.AddData(data);
        PerpAsymBreakoutCarryStrategy strat = new(BuildTestConfig([new() { MarketKey = BtcKey, CandleSeries = BtcSeries }]));
        engine.AddStrategy(strat);
        engine.Run();

        BacktestResult res = engine.GetResult();
        Assert.Empty(res.FaultedStrategies);
        Assert.True(res.TotalOrders >= 2, $"Expected enter + emergency exit, got {res.TotalOrders}");
        Assert.Equal(0, strat.ActiveSideOf(BtcKey));
        Assert.All(res.Positions, p => Assert.True(p.TsClosed.HasValue));
    }

    [Fact]
    public void Synthetic_crowded_long_funding_vetoes_breakout_entry()
    {
        CryptoPerpetual btc = MakePerp(BtcKey, "BTCUSDT");
        BacktestEngine engine = new(new BacktestEngineConfig { RunId = "synth-crowded-veto" });
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Binance,
            OmsType = OmsType.Netting,
            AccountType = AccountType.Margin,
            StartingBalances = [new Money(100_000m, Currencies.USDT)],
            DefaultLeverage = 2.0m,
            BarExecution = BarExecutionMode.OhlcPath,
        });
        engine.AddInstrument(btc);

        List<IData> data = new();
        long startNs = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero)).Value;
        long fourHoursNs = 4L * 3600L * UnixNanos.NanosPerSecond;
        decimal px = 50_000m;

        for (int i = 1; i <= 50; i++)
        {
            UnixNanos ts = new(startNs + (i * fourHoursNs));
            decimal next = i == 31 ? px * 1.022m : px * 1.002m;
            AddBar(data, BtcSeries, btc, px, next, Math.Max(px, next) * 1.001m, Math.Min(px, next) * 0.999m, 50m, ts);
            if (i % 2 == 0)
            {
                // Persistent euphoric funding far above MaxLongFundingRate (0.00045).
                data.Add(new FundingRateUpdate(BtcKey, 0.00090m, null, ts, ts));
            }

            px = next;
        }

        engine.AddData(data);
        engine.AddStrategy(new PerpAsymBreakoutCarryStrategy(BuildTestConfig([new() { MarketKey = BtcKey, CandleSeries = BtcSeries }])));
        engine.Run();

        BacktestResult res = engine.GetResult();
        Assert.Empty(res.FaultedStrategies);
        Assert.Equal(0, res.TotalOrders);
    }

    [Fact]
    public void OnSave_and_OnLoad_roundtrip_preserves_full_strategy_state()
    {
        _ = RunSyntheticBacktest(out PerpAsymBreakoutCarryStrategy original, reverseArrival: false);
        IDictionary<string, byte[]> saved = InvokeSave(original);
        Assert.Single(saved);

        PerpAsymBreakoutCarryStrategy restored = new(BuildTestConfig([
            new() { MarketKey = BtcKey, CandleSeries = BtcSeries },
            new() { MarketKey = EthKey, CandleSeries = EthSeries },
        ]));
        InvokeLoad(restored, saved);

        Assert.Equal(original.HighWaterMark, restored.HighWaterMark);
        Assert.Equal(original.DrawdownBrakeLatched, restored.DrawdownBrakeLatched);
        Assert.Equal(original.BarStepsElapsed, restored.BarStepsElapsed);
        Assert.Equal(original.TotalFundingUpdatesObserved, restored.TotalFundingUpdatesObserved);
        Assert.Equal(original.FundingEmaOf(BtcKey), restored.FundingEmaOf(BtcKey));
        Assert.Equal(original.BarsObservedOf(BtcKey), restored.BarsObservedOf(BtcKey));
        Assert.Equal(original.ActiveSideOf(BtcKey), restored.ActiveSideOf(BtcKey));
        Assert.Equal(original.StopPriceOf(BtcKey), restored.StopPriceOf(BtcKey));
    }

    [Fact]
    public void OnReset_clears_all_indicators_funding_and_position_state()
    {
        _ = RunSyntheticBacktest(out PerpAsymBreakoutCarryStrategy strat, reverseArrival: false);
        Assert.True(strat.BarStepsElapsed > 0);
        Assert.True(strat.TotalFundingUpdatesObserved > 0);

        InvokeReset(strat);
        Assert.Equal(0, strat.BarStepsElapsed);
        Assert.Equal(0, strat.TotalFundingUpdatesObserved);
        Assert.Equal(0m, strat.HighWaterMark);
        Assert.False(strat.DrawdownBrakeLatched);
        Assert.Equal(0, strat.BarsObservedOf(BtcKey));
        Assert.Equal(0, strat.ActiveSideOf(BtcKey));
        Assert.Equal(0m, strat.StopPriceOf(BtcKey));
        Assert.Null(strat.FundingEmaOf(BtcKey));
    }

    private static PerpAsymBreakoutCarryConfig BuildTestConfig(IReadOnlyList<PerpAssetConfig> assets) => new()
    {
        StrategyId = new StrategyId("TestPerpAsymBreakout-001"),
        Venue = Binance,
        Assets = assets,
        FastEmaPeriod = 6,
        SlowEmaPeriod = 18,
        AtrPeriod = 5,
        BaselineAtrEmaPeriod = 15,
        LongEntryLookbackBars = 8,
        ShortEntryLookbackBars = 6,
        EntryAtrBuffer = 0.15m,
        MaxChaseAtr = 4.0m,
        MaxVolExpansionRatio = 3.0m,
        MinCloseConviction = 0.55m,
        LongStopAtrMult = 2.5m,
        ShortStopAtrMult = 2.25m,
        LongRiskPct = 0.015m,
        ShortRiskPct = 0.012m,
        BreakevenTriggerR = 1.5m,
        BreakevenFeeBufferPct = 0.0025m,
        TrailArmR = 1.0m,
        LongTrailAtrMult = 3.0m,
        ShortTrailAtrMult = 2.5m,
        LongClimaxFundingZ = 2.5m,
        ShortClimaxFundingZ = -2.2m,
        LongClimaxTrailAtrMult = 1.8m,
        ShortClimaxTrailAtrMult = 1.6m,
        ExitOnSlowEmaFlip = true,
        CooldownBarsAfterLoss = 4,
        FundingEmaPeriod = 5,
        FundingHistoryWindow = 30,
        MinFundingSamples = 4,
        MaxLongFundingRate = 0.00045m,
        MaxLongFundingZ = 2.5m,
        MaxShortAdverseFundingRate = 0.00035m,
        MinShortFundingZ = -2.5m,
        MildCrowdingZ = 1.0m,
        PositiveCarryBonusMult = 1.15m,
        MildCrowdingScaleMult = 0.75m,
        EmergencyAdverseFundingRate = 0.00080m,
        MaxSingleAssetWeight = 0.40m,
        MaxPortfolioGrossExposure = 1.40m,
        Leverage = 2.0m,
    };

    private static BacktestResult RunSyntheticBacktest(out PerpAsymBreakoutCarryStrategy strategy, bool reverseArrival)
    {
        CryptoPerpetual btc = MakePerp(BtcKey, "BTCUSDT");
        CryptoPerpetual eth = MakePerp(EthKey, "ETHUSDT");

        BacktestEngine engine = new(new BacktestEngineConfig { RunId = "synth-perp-asym-breakout" });
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Binance,
            OmsType = OmsType.Netting,
            AccountType = AccountType.Margin,
            StartingBalances = [new Money(100_000m, Currencies.USDT)],
            DefaultLeverage = 2.0m,
            BarExecution = BarExecutionMode.OhlcPath,
        });
        engine.AddInstrument(btc);
        engine.AddInstrument(eth);

        List<IData> data = new();
        long startNs = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero)).Value;
        long fourHoursNs = 4L * 3600L * UnixNanos.NanosPerSecond;
        decimal btcPx = 50_000m, ethPx = 2_500m;

        for (int i = 1; i <= 110; i++)
        {
            UnixNanos ts = new(startNs + (i * fourHoursNs));
            // BTC: mild climb -> breakout at bar 25 -> uptrend -> reversal breakdown at bar 68 -> downtrend.
            decimal btcMult = i switch
            {
                < 25 => 1.001m,
                25 => 1.022m,
                <= 45 => 1.006m,
                <= 67 => 0.994m,
                68 => 0.976m,
                <= 95 => 0.992m,
                _ => 1.004m,
            };
            // ETH: opposite offset wave to trigger multi-asset portfolio behavior.
            decimal ethMult = i switch
            {
                < 30 => 1.001m,
                30 => 1.024m,
                <= 52 => 1.007m,
                <= 74 => 0.993m,
                75 => 0.975m,
                _ => 0.995m,
            };

            decimal btcNext = Math.Round(btcPx * btcMult, 2);
            decimal ethNext = Math.Round(ethPx * ethMult, 2);
            decimal btcHi = Math.Max(btcPx, btcNext) * 1.001m;
            decimal btcLo = Math.Min(btcPx, btcNext) * 0.999m;
            decimal ethHi = Math.Max(ethPx, ethNext) * 1.001m;
            decimal ethLo = Math.Min(ethPx, ethNext) * 0.999m;

            if (!reverseArrival)
            {
                AddBar(data, BtcSeries, btc, btcPx, btcNext, btcHi, btcLo, 100m, ts);
                AddBar(data, EthSeries, eth, ethPx, ethNext, ethHi, ethLo, 1000m, ts);
            }
            else
            {
                AddBar(data, EthSeries, eth, ethPx, ethNext, ethHi, ethLo, 1000m, ts);
                AddBar(data, BtcSeries, btc, btcPx, btcNext, btcHi, btcLo, 100m, ts);
            }

            if (i % 2 == 0)
            {
                data.Add(new FundingRateUpdate(BtcKey, 0.00008m, null, ts, ts));
                data.Add(new FundingRateUpdate(EthKey, 0.00010m, null, ts, ts));
            }

            btcPx = btcNext;
            ethPx = ethNext;
        }

        engine.AddData(data);
        strategy = new PerpAsymBreakoutCarryStrategy(BuildTestConfig([
            new() { MarketKey = BtcKey, CandleSeries = BtcSeries },
            new() { MarketKey = EthKey, CandleSeries = EthSeries },
        ]));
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

    private static IDictionary<string, byte[]> InvokeSave(PerpAsymBreakoutCarryStrategy s) =>
        (IDictionary<string, byte[]>)typeof(PerpAsymBreakoutCarryStrategy)
            .GetMethod("OnSave", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(s, null)!;

    private static void InvokeLoad(PerpAsymBreakoutCarryStrategy s, IDictionary<string, byte[]> state) =>
        typeof(PerpAsymBreakoutCarryStrategy)
            .GetMethod("OnLoad", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(s, [state]);

    private static void InvokeReset(PerpAsymBreakoutCarryStrategy s) =>
        typeof(PerpAsymBreakoutCarryStrategy)
            .GetMethod("OnReset", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(s, null);
}
