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

namespace Newgodev.Strategies.SpotCoreCrisisHedge.Tests;

public sealed class SpotCoreCrisisHedgeTests
{
    private static readonly Venue BinanceSpot = new("BINANCE");
    private static readonly Venue BinanceUsdm = new("BINANCEUSDM");

    private static readonly MarketKey BtcSpot = MarketKey.Parse("bx-market:v2/BINANCE/BTCUSDT");
    private static readonly MarketKey EthSpot = MarketKey.Parse("bx-market:v2/BINANCE/ETHUSDT");
    private static readonly MarketKey SolSpot = MarketKey.Parse("bx-market:v2/BINANCE/SOLUSDT");
    private static readonly MarketKey BnbSpot = MarketKey.Parse("bx-market:v2/BINANCE/BNBUSDT");

    private static readonly CandleSeries BtcSpotSeries = CandleSeries.Parse("bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider");
    private static readonly CandleSeries EthSpotSeries = CandleSeries.Parse("bx-candle:v2/BINANCE/ETHUSDT/hour/4/last/provider");
    private static readonly CandleSeries SolSpotSeries = CandleSeries.Parse("bx-candle:v2/BINANCE/SOLUSDT/hour/4/last/provider");
    private static readonly CandleSeries BnbSpotSeries = CandleSeries.Parse("bx-candle:v2/BINANCE/BNBUSDT/hour/4/last/provider");

    private static readonly MarketKey BtcPerp = MarketKey.Parse("bx-market:v2/BINANCEUSDM/BTCUSDT-PERP");
    private static readonly MarketKey EthPerp = MarketKey.Parse("bx-market:v2/BINANCEUSDM/ETHUSDT-PERP");
    private static readonly CandleSeries BtcPerpSeries = CandleSeries.Parse("bx-candle:v2/BINANCEUSDM/BTCUSDT-PERP/hour/4/last/provider");
    private static readonly CandleSeries EthPerpSeries = CandleSeries.Parse("bx-candle:v2/BINANCEUSDM/ETHUSDT-PERP/hour/4/last/provider");

    private static readonly CrisisHedgeRules DefaultRules = new();

    private static CurrencyPair MakeSpot(MarketKey key, string rawSymbol) => new(new InstrumentSpec
    {
        Id = key,
        RawSymbol = new Symbol(rawSymbol),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Spot,
        BaseCurrency = Currency.FromCode(rawSymbol.Replace("USDT", string.Empty, StringComparison.Ordinal)),
        QuoteCurrency = Currencies.USDT,
        SettlementCurrency = Currencies.USDT,
        PricePrecision = 2,
        SizePrecision = 4,
        PriceIncrement = new Price(0.01m, 2),
        SizeIncrement = new Quantity(0.0001m, 4),
        MinQuantity = new Quantity(0.0001m, 4),
        MinNotional = new Money(5m, Currencies.USDT),
        MakerFee = 0.001m,
        TakerFee = 0.001m,
    });

    private static CryptoPerpetual MakePerp(MarketKey key, string rawSymbol) => new(new InstrumentSpec
    {
        Id = key,
        RawSymbol = new Symbol(rawSymbol),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Swap,
        BaseCurrency = Currency.FromCode(rawSymbol.Replace("USDT", string.Empty, StringComparison.Ordinal)),
        QuoteCurrency = Currencies.USDT,
        SettlementCurrency = Currencies.USDT,
        PricePrecision = 2,
        SizePrecision = 3,
        PriceIncrement = new Price(0.01m, 2),
        SizeIncrement = new Quantity(0.001m, 3),
        MinQuantity = new Quantity(0.001m, 3),
        MinNotional = new Money(5m, Currencies.USDT),
        MakerFee = 0.0002m,
        TakerFee = 0.0005m,
        MarginInit = 0.05m,
        MarginMaint = 0.025m,
        MaxLeverage = 20m,
    });

    private static SpotAssetMetrics MakeMetrics(decimal trendZ = 1.50m, decimal annVol = 0.80m, decimal volRatio = 1.00m) => new(
        IsValid: true,
        FastVol: 0.012m * volRatio,
        SlowVol: 0.012m,
        EffectiveAnnVol: annVol,
        VolRatio: volRatio,
        ShortTrendZ: trendZ,
        LongTrendZ: trendZ,
        CompositeTrendZ: trendZ);

    [Fact]
    public void DecimalLn_DecimalSqrt_and_UpdateEma_match_analytical_identities()
    {
        Assert.Equal(0m, CrisisHedgeMath.ComputeDecimalLn(1m));
        Assert.True(Math.Abs(CrisisHedgeMath.ComputeDecimalLn(2m) - 0.6931471805599453094m) < 1e-16m);
        Assert.True(Math.Abs(CrisisHedgeMath.ComputeDecimalLn(10m) - 2.3025850929940456840m) < 1e-15m);
        Assert.Throws<ArgumentOutOfRangeException>(() => CrisisHedgeMath.ComputeDecimalLn(0m));
        Assert.Throws<ArgumentOutOfRangeException>(() => CrisisHedgeMath.ComputeDecimalLn(-5m));

        Assert.Equal(0m, CrisisHedgeMath.ComputeDecimalSqrt(0m));
        Assert.Equal(0m, CrisisHedgeMath.ComputeDecimalSqrt(-1m));
        Assert.True(Math.Abs(CrisisHedgeMath.ComputeDecimalSqrt(25m) - 5m) < 1e-15m);
        Assert.True(Math.Abs(CrisisHedgeMath.ComputeDecimalSqrt(0.0009m) - 0.03m) < 1e-15m);

        Assert.Equal(0m, CrisisHedgeMath.ComputeSafeLogRange(100m, 100m));
        Assert.Equal(0m, CrisisHedgeMath.ComputeSafeLogRange(99m, 100m));
        Assert.True(CrisisHedgeMath.ComputeSafeLogRange(104m, 96m) > 0.08m);

        decimal? ema = null;
        ema = CrisisHedgeMath.UpdateEma(ema, 0.0001m, 9);
        Assert.Equal(0.0001m, ema);
        ema = CrisisHedgeMath.UpdateEma(ema, 0.0006m, 9);
        Assert.Equal(0.0002m, ema);
    }

    [Fact]
    public void SpotAssetMetrics_computes_composite_parkinson_vol_and_dual_horizon_trend()
    {
        List<decimal> up = new();
        List<decimal> down = new();
        List<decimal> calmRange = new();
        List<decimal> shockRange = new();

        decimal lpU = 10m;
        decimal lpD = 10m;
        for (int i = 0; i < 30; i++)
        {
            decimal j = (i % 2 == 0) ? 0.002m : -0.002m;
            lpU += 0.004m + j;
            lpD += -0.004m + j;
            up.Add(lpU);
            down.Add(lpD);
            calmRange.Add(0.006m);
            shockRange.Add(i >= 24 ? 0.050m : 0.006m);
        }

        SpotAssetMetrics mUp = CrisisHedgeMath.ComputeSpotAssetMetrics(up, calmRange, 6, 24, 12, 24, 2190m, 0.5m);
        SpotAssetMetrics mDown = CrisisHedgeMath.ComputeSpotAssetMetrics(down, calmRange, 6, 24, 12, 24, 2190m, 0.5m);
        SpotAssetMetrics mShock = CrisisHedgeMath.ComputeSpotAssetMetrics(up, shockRange, 6, 24, 12, 24, 2190m, 0.5m);

        Assert.True(mUp.IsValid);
        Assert.True(mDown.IsValid);
        Assert.True(mUp.CompositeTrendZ > 0m);
        Assert.True(mDown.CompositeTrendZ < 0m);
        Assert.True(Math.Abs(mUp.CompositeTrendZ + mDown.CompositeTrendZ) < 1e-6m);
        Assert.True(mShock.VolRatio > 1.70m);
    }

    [Fact]
    public void SpotAssetMetrics_rejects_short_or_flat_buffers()
    {
        Assert.False(CrisisHedgeMath.ComputeSpotAssetMetrics([1m, 2m], [0m, 0m], 6, 24, 12, 24, 2190m, 0.5m).IsValid);

        decimal[] flat = Enumerable.Repeat(10m, 30).ToArray();
        decimal[] zero = Enumerable.Repeat(0m, 30).ToArray();
        Assert.False(CrisisHedgeMath.ComputeSpotAssetMetrics(flat, zero, 6, 24, 12, 24, 2190m, 0.5m).IsValid);
        Assert.False(CrisisHedgeMath.ComputeSpotAssetMetrics(flat, [0.01m], 6, 24, 12, 24, 2190m, 0.5m).IsValid);
    }

    [Fact]
    public void SpotCoreWeights_enforces_hysteresis_vol_targeting_and_cash_wallet_cap()
    {
        // All 4 assets strong uptrend with low vol (0.40) -> uncapped sum = 4 * 0.25 = 1.00, must scale down to MaxTotalSpotWeight (0.60).
        SpotCoreSnapshot[] strong =
        [
            new(BtcSpot, true, false, 60_000m, 0.6m, MakeMetrics(1.6m, 0.40m), 1.0m),
            new(EthSpot, true, false, 3_000m, 0.4m, MakeMetrics(1.6m, 0.40m), 1.1m),
            new(SolSpot, true, false, 150m, 0m, MakeMetrics(1.6m, 0.40m), 1.4m),
            new(BnbSpot, true, false, 500m, 0m, MakeMetrics(1.6m, 0.40m), 0.9m),
        ];

        var wCap = CrisisHedgeMath.ComputeSpotCoreWeights(strong, 1.0m, DefaultRules);
        Assert.True(Math.Abs(wCap.Values.Sum() - 0.60m) < 1e-12m);
        Assert.All(wCap.Values, w => Assert.True(Math.Abs(w - 0.15m) < 1e-12m));

        // Hysteresis check: trendZ = 0.25 (between Exit=0.05 and Entry=0.40) -> flat stays 0, held stays positive.
        SpotCoreSnapshot flatMild = new(BtcSpot, true, CurrentlyHeld: false, 60_000m, 0.6m, MakeMetrics(0.25m, 0.80m), 1.0m);
        SpotCoreSnapshot heldMild = new(EthSpot, true, CurrentlyHeld: true, 3_000m, 0.4m, MakeMetrics(0.25m, 0.80m), 1.0m);
        var wHyst = CrisisHedgeMath.ComputeSpotCoreWeights([flatMild, heldMild], 1.0m, DefaultRules);
        Assert.Equal(0m, wHyst[BtcSpot]);
        Assert.True(wHyst[EthSpot] > 0m);
    }

    [Fact]
    public void PairwiseCorrelation_identifies_idiosyncratic_dispersion_vs_crash_absorption()
    {
        // Synchronized crash: all 4 series move identically -> avg pairwise correlation == 1.0.
        List<decimal> synced = [10m];
        for (int i = 1; i <= 20; i++)
        {
            synced.Add(synced[^1] + ((i % 3 == 0) ? -0.04m : 0.01m));
        }

        var (syncValid, syncCorr) = CrisisHedgeMath.ComputeAveragePairwiseCorrelation([synced, synced, synced, synced], 16);
        Assert.True(syncValid);
        Assert.True(syncCorr > 0.999m);

        // Orthogonal / alternating pairs -> average correlation strictly negative/low.
        List<decimal> s1 = [10m], s2 = [10m], s3 = [10m], s4 = [10m];
        for (int i = 1; i <= 20; i++)
        {
            decimal a = (i % 2 == 0) ? 0.02m : -0.02m;
            decimal b = ((i / 2) % 2 == 0) ? 0.02m : -0.02m;
            s1.Add(s1[^1] + a);
            s2.Add(s2[^1] - a);
            s3.Add(s3[^1] + b);
            s4.Add(s4[^1] - b);
        }

        var (dispValid, dispCorr) = CrisisHedgeMath.ComputeAveragePairwiseCorrelation([s1, s2, s3, s4], 16);
        Assert.True(dispValid);
        Assert.True(dispCorr < 0.25m, $"Expected low dispersed correlation, got {dispCorr}");
    }

    [Fact]
    public void RollingBeta_estimates_exact_ols_slope_and_clamps_bounds()
    {
        List<decimal> bench = new();
        List<decimal> alt15 = [10m];
        List<decimal> altExtreme = [10m];
        for (int i = 1; i <= 25; i++)
        {
            decimal rb = (i % 2 == 0 ? 0.015m : -0.012m) + ((i % 5 - 2) * 0.003m);
            bench.Add(rb);
            alt15.Add(alt15[^1] + (1.5m * rb));
            altExtreme.Add(altExtreme[^1] + (3.2m * rb));
        }

        decimal beta15 = CrisisHedgeMath.ComputeRollingBeta(alt15, bench, 0.5m, 2.0m);
        decimal betaClamped = CrisisHedgeMath.ComputeRollingBeta(altExtreme, bench, 0.5m, 2.0m);

        Assert.True(Math.Abs(beta15 - 1.5m) < 1e-9m, $"Expected beta 1.5, got {beta15}");
        Assert.Equal(2.0m, betaClamped);
    }

    [Fact]
    public void SystemicStress_ramps_smoothly_and_latches_crisis_defense_with_hysteresis()
    {
        // Calm vol (1.0) & calm corr (0.50) -> 0 stress.
        var calm = CrisisHedgeMath.EvaluateSystemicStress([1.0m, 1.0m], true, 0.50m, false, DefaultRules);
        Assert.True(calm.IsValid);
        Assert.Equal(0m, calm.StressScore);
        Assert.False(calm.CrisisLatched);

        // Mid vol stress: 1.45 is midpoint of [1.20, 1.70] -> 0.50.
        var mid = CrisisHedgeMath.EvaluateSystemicStress([1.45m, 1.45m], true, 0.50m, false, DefaultRules);
        Assert.Equal(0.50m, mid.StressScore);
        Assert.False(mid.CrisisLatched);

        // Correlation spike 0.87 -> (0.87 - 0.72) / 0.16 = 0.9375 >= 0.85 -> latches crisis defense!
        var spike = CrisisHedgeMath.EvaluateSystemicStress([1.0m, 1.0m], true, 0.87m, false, DefaultRules);
        Assert.True(spike.CrisisLatched);
        Assert.True(spike.StressScore >= 0.85m);

        // Latched stays active when raw stress cools to 0.50 (above exit 0.40).
        var stayLatched = CrisisHedgeMath.EvaluateSystemicStress([1.45m, 1.45m], true, 0.50m, true, DefaultRules);
        Assert.True(stayLatched.CrisisLatched);
        Assert.Equal(0.85m, stayLatched.StressScore);

        // Unlatches cleanly when raw stress drops to 0.30 (<= 0.40).
        var released = CrisisHedgeMath.EvaluateSystemicStress([1.35m, 1.35m], true, 0.50m, true, DefaultRules);
        Assert.False(released.CrisisLatched);
        Assert.Equal(0.30m, released.StressScore);
    }

    [Fact]
    public void PerpOverlay_harvests_positive_bull_carry_and_drops_to_zero_when_funding_flat()
    {
        SpotCoreSnapshot[] snaps =
        [
            new(BtcSpot, true, true, 60_000m, 0.6m, MakeMetrics(1.5m), 1.0m),
            new(EthSpot, true, true, 3_000m, 0.4m, MakeMetrics(1.5m), 1.0m),
        ];
        Dictionary<MarketKey, decimal> spotW = new() { [BtcSpot] = 0.30m, [EthSpot] = 0.20m }; // portBeta = 0.50
        SystemicStressResult calm = new(true, 1.0m, 0.50m, 0m, 0m, 0m, false);

        // High positive funding (+0.00025/8h) -> CarryHedgeMax = 0.40 -> short = 0.50 * 0.40 = 0.20.
        var carry = CrisisHedgeMath.ComputePerpOverlay(snaps, spotW, calm, 1.5m, 1.5m, 0.60m, 0.00025m, true, 0.00025m, true, 1.0m, DefaultRules);
        Assert.Equal(HedgeRegime.BullCarryOverlay, carry.Regime);
        Assert.Equal(0.40m, carry.EffectiveHedgeRatio);
        Assert.Equal(0.20m, carry.TargetTotalShortWeight);

        // Flat/zero funding -> Carry drops cleanly to 0.00.
        var flat = CrisisHedgeMath.ComputePerpOverlay(snaps, spotW, calm, 1.5m, 1.5m, 0.60m, 0.00001m, true, 0.00001m, true, 1.0m, DefaultRules);
        Assert.Equal(HedgeRegime.CalmUnhedged, flat.Regime);
        Assert.Equal(0m, flat.TargetTotalShortWeight);
    }

    [Fact]
    public void PerpOverlay_ramps_to_full_beta_neutral_shield_on_vol_or_correlation_spike()
    {
        SpotCoreSnapshot[] snaps =
        [
            new(BtcSpot, true, true, 60_000m, 0.6m, MakeMetrics(0.5m), 1.0m),
            new(SolSpot, true, true, 150m, 0m, MakeMetrics(0.5m), 1.5m),
        ];
        // portBeta = 0.20*1.0 + 0.20*1.5 = 0.50.
        Dictionary<MarketKey, decimal> spotW = new() { [BtcSpot] = 0.20m, [SolSpot] = 0.20m };
        SystemicStressResult crisis = new(true, 1.85m, 0.92m, 1.0m, 1.0m, 1.0m, true);

        var shield = CrisisHedgeMath.ComputePerpOverlay(snaps, spotW, crisis, 0.5m, 0.5m, 0.80m, 0m, true, 0m, true, 1.0m, DefaultRules);
        Assert.Equal(HedgeRegime.SystemicStressShield, shield.Regime);
        Assert.Equal(1.00m, shield.EffectiveHedgeRatio);
        Assert.Equal(0.50m, shield.TargetTotalShortWeight);
    }

    [Fact]
    public void PerpOverlay_engages_crisis_alpha_short_in_confirmed_bear_and_vetoes_squeeze_funding()
    {
        SpotCoreSnapshot[] snaps =
        [
            new(BtcSpot, true, false, 30_000m, 0.6m, MakeMetrics(-1.2m), 1.0m),
            new(EthSpot, true, false, 1_500m, 0.4m, MakeMetrics(-1.1m), 1.1m),
        ];
        Dictionary<MarketKey, decimal> flatSpot = new() { [BtcSpot] = 0m, [EthSpot] = 0m };
        SystemicStressResult calm = new(true, 1.0m, 0.60m, 0m, 0m, 0m, false);

        // Bear with neutral funding -> Crisis-Alpha short (target 0.10 / annVol 0.50 = 0.20).
        var bearOk = CrisisHedgeMath.ComputePerpOverlay(snaps, flatSpot, calm, -1.2m, -1.1m, 0.50m, 0.00005m, true, 0.00005m, true, 1.0m, DefaultRules);
        Assert.Equal(HedgeRegime.BearCrisisAlpha, bearOk.Regime);
        Assert.Equal(0.20m, bearOk.TargetTotalShortWeight);

        // Bear with deeply negative squeeze funding (-0.00040 < -0.00025) -> vetoed cleanly!
        var bearVeto = CrisisHedgeMath.ComputePerpOverlay(snaps, flatSpot, calm, -1.2m, -1.1m, 0.50m, -0.00040m, true, -0.00040m, true, 1.0m, DefaultRules);
        Assert.Equal(HedgeRegime.CalmUnhedged, bearVeto.Regime);
        Assert.Equal(0m, bearVeto.TargetTotalShortWeight);
        Assert.False(bearVeto.EmergencyShortFunding);

        // Emergency negative funding (-0.00060 < -0.00050) -> sets EmergencyShortFunding = true!
        var bearEmerg = CrisisHedgeMath.ComputePerpOverlay(snaps, flatSpot, calm, -1.2m, -1.1m, 0.50m, -0.00060m, true, -0.00060m, true, 1.0m, DefaultRules);
        Assert.True(bearEmerg.EmergencyShortFunding);
        Assert.Equal(0m, bearEmerg.TargetTotalShortWeight);
    }

    [Fact]
    public void PerpOverlay_tilts_btc_eth_split_toward_superior_funding_carry()
    {
        SpotCoreSnapshot[] snaps = [new(BtcSpot, true, true, 60_000m, 0.6m, MakeMetrics(1.5m), 1.0m)];
        Dictionary<MarketKey, decimal> spotW = new() { [BtcSpot] = 0.40m };
        SystemicStressResult calm = new(true, 1.0m, 0.50m, 0m, 0m, 0m, false);

        // BTC funding (+0.00050) >> ETH funding (+0.00010) -> tilt = +0.15 -> BTC share = 0.75.
        var btcFavored = CrisisHedgeMath.ComputePerpOverlay(snaps, spotW, calm, 1.5m, 1.5m, 0.60m, 0.00050m, true, 0.00010m, true, 1.0m, DefaultRules);
        Assert.Equal(0.75m, btcFavored.BtcShare);

        // ETH funding (+0.00050) >> BTC funding (+0.00010) -> tilt = -0.15 -> BTC share = 0.45.
        var ethFavored = CrisisHedgeMath.ComputePerpOverlay(snaps, spotW, calm, 1.5m, 1.5m, 0.60m, 0.00010m, true, 0.00050m, true, 1.0m, DefaultRules);
        Assert.Equal(0.45m, ethFavored.BtcShare);
    }

    [Fact]
    public void IsolatedPerpWalletShield_caps_notional_and_triggers_margin_trim_below_buffer()
    {
        // Perp wallet = 35,000, maxRatio = 1.25 -> maxAllowed = 43,750. Desired = 60,000 (36k BTC + 24k ETH) -> scaled proportionally.
        var (btcCap, ethCap, trimNo) = CrisisHedgeMath.ApplyIsolatedPerpWalletShield(36_000m, 24_000m, 20_000m, 35_000m, 1.25m, 0.55m);
        Assert.False(trimNo);
        Assert.True(Math.Abs((btcCap + ethCap) - 43_750m) < 1e-9m);
        Assert.True(Math.Abs(btcCap - 26_250m) < 1e-9m);

        // Equity drops to 25,000 while open notional is 50,000 (ratio 0.50 < 0.55 buffer) -> MarginTrimNeeded = true!
        var (btcTrim, ethTrim, trimYes) = CrisisHedgeMath.ApplyIsolatedPerpWalletShield(30_000m, 20_000m, 50_000m, 25_000m, 1.25m, 0.55m);
        Assert.True(trimYes);
        Assert.True((btcTrim + ethTrim) <= 25_000m * 1.25m * 0.85m + 1e-9m);
    }

    [Fact]
    public void DrawdownBrake_and_Deadband_enforce_exact_hysteresis_rules()
    {
        var ok = CrisisHedgeMath.EvaluateDrawdownBrake(100_000m, 100_000m, false, 0.06m, 0.12m, 0.03m, 0.40m);
        Assert.Equal(1m, ok.ExposureScale);
        Assert.False(ok.DefensiveMode);

        // 9% DD is midpoint of [6%, 12%] -> scale = 0.70.
        var mid = CrisisHedgeMath.EvaluateDrawdownBrake(91_000m, 100_000m, false, 0.06m, 0.12m, 0.03m, 0.40m);
        Assert.Equal(0.70m, mid.ExposureScale);
        Assert.False(mid.DefensiveMode);

        var hard = CrisisHedgeMath.EvaluateDrawdownBrake(87_000m, 100_000m, false, 0.06m, 0.12m, 0.03m, 0.40m);
        Assert.Equal(0.40m, hard.ExposureScale);
        Assert.True(hard.DefensiveMode);

        var stay = CrisisHedgeMath.EvaluateDrawdownBrake(95_000m, 100_000m, true, 0.06m, 0.12m, 0.03m, 0.40m);
        Assert.Equal(0.40m, stay.ExposureScale);
        Assert.True(stay.DefensiveMode);

        var recover = CrisisHedgeMath.EvaluateDrawdownBrake(98_000m, 100_000m, true, 0.06m, 0.12m, 0.03m, 0.40m);
        Assert.Equal(1m, recover.ExposureScale);
        Assert.False(recover.DefensiveMode);

        Assert.False(CrisisHedgeMath.ShouldRebalanceWeight(0m, 0m, 0.06m));
        Assert.True(CrisisHedgeMath.ShouldRebalanceWeight(0m, 0.02m, 0.06m));
        Assert.True(CrisisHedgeMath.ShouldRebalanceWeight(0.02m, 0m, 0.06m));
        Assert.False(CrisisHedgeMath.ShouldRebalanceWeight(0.20m, 0.24m, 0.06m));
        Assert.True(CrisisHedgeMath.ShouldRebalanceWeight(0.20m, 0.27m, 0.06m));
    }

    [Fact]
    public void Constructor_rejects_invalid_bounds_and_duplicate_market_keys()
    {
        Assert.Throws<ArgumentException>(() => new SpotCoreCrisisHedgeStrategy(BuildTestConfig() with
        {
            SpotAssets = [new SpotCoreAssetConfig { Name = "BTC", MarketKey = BtcSpot, CandleSeries = BtcSpotSeries, BenchmarkWeight = 1.0m }],
        }));

        Assert.Throws<ArgumentException>(() => new SpotCoreCrisisHedgeStrategy(BuildTestConfig() with
        {
            SpotAssets =
            [
                new SpotCoreAssetConfig { Name = "BTC", MarketKey = BtcSpot, CandleSeries = BtcSpotSeries, BenchmarkWeight = 0.5m },
                new SpotCoreAssetConfig { Name = "BTC2", MarketKey = BtcSpot, CandleSeries = BtcSpotSeries, BenchmarkWeight = 0.5m },
            ],
        }));

        Assert.Throws<ArgumentException>(() => new SpotCoreCrisisHedgeStrategy(BuildTestConfig() with
        {
            EthPerpMarketKey = BtcPerp,
        }));

        Assert.Throws<ArgumentOutOfRangeException>(() => new SpotCoreCrisisHedgeStrategy(BuildTestConfig() with
        {
            TrendEntryZ = 0.02m,
            TrendExitZ = 0.10m,
        }));

        Assert.Throws<ArgumentOutOfRangeException>(() => new SpotCoreCrisisHedgeStrategy(BuildTestConfig() with
        {
            RebalanceIntervalBars = 12,
            RebalancePhaseOffset = 12,
        }));
    }

    [Fact]
    public void Plugin_exposes_expected_id_and_version()
    {
        SpotCoreCrisisHedgePlugin plugin = new();
        Assert.Equal("newgodev.spot-core-crisis-hedge", plugin.Id);
        Assert.Equal("1.0.0", plugin.Version);
    }

    [Fact]
    public void DualVenue_synthetic_bull_run_profits_collects_positive_funding_with_zero_liquidations()
    {
        BacktestResult res = RunDualVenueBullBacktest(BuildTestConfig(), includeFunding: true, out SpotCoreCrisisHedgeStrategy strat);

        Assert.Empty(res.FaultedStrategies);
        Assert.Empty(res.Liquidations);
        Assert.Equal(2, res.Accounts.Select(a => a.AccountId).Distinct().Count());
        Assert.True(strat.TotalFundingUpdatesObserved >= 40);
        Assert.True(res.TotalOrders >= 6);
        Assert.True(res.Orders.All(o => o.Type == OrderType.Limit));
        Assert.Contains(res.Positions, p => p.MarketKey == BtcSpot && p.EntrySide == PositionSide.Long);
        Assert.Contains(res.Positions, p => p.MarketKey == BtcPerp && p.EntrySide == PositionSide.Short);

        decimal netFunding = res.Funding.Sum(f => f.Amount);
        Assert.True(netFunding > 0m, $"Expected positive funding collected by short perp carry overlay, got {netFunding}");

        var usdt = res.Currencies.Single(c => c.Currency == Currencies.USDT);
        Assert.True(usdt.TotalPnl > 0m, $"Expected net positive bull PnL, got {usdt.TotalPnl}");
    }

    [Fact]
    public void DualVenue_synthetic_2022_style_crash_neutralizes_beta_and_earns_crisis_alpha()
    {
        BacktestResult res = RunDualVenueCrashBacktest(BuildTestConfig(), out SpotCoreCrisisHedgeStrategy strat);

        Assert.Empty(res.FaultedStrategies);
        Assert.Empty(res.Liquidations);
        Assert.Contains(res.Positions, p => p.MarketKey == BtcPerp && p.EntrySide == PositionSide.Short);
        Assert.Contains(res.Positions, p => p.MarketKey == EthPerp && p.EntrySide == PositionSide.Short);
        Assert.Equal(HedgeRegime.BearCrisisAlpha, strat.LastRegime);

        var usdt = res.Currencies.Single(c => c.Currency == Currencies.USDT);
        Assert.True(usdt.TotalPnl > 0m, $"Expected Crisis-Alpha + Stress Shield to finish positive through crash, got {usdt.TotalPnl}");
    }

    [Fact]
    public void DualVenue_isolated_perp_margin_survives_sharp_rally_without_liquidation()
    {
        // +60% rally on isolated 35k perp wallet with liquidate: true must trigger zero liquidations.
        BacktestResult res = RunDualVenueVerticalRallyBacktest(BuildTestConfig());
        Assert.Empty(res.FaultedStrategies);
        Assert.Empty(res.Liquidations);
        Assert.True(res.Currencies.Single(c => c.Currency == Currencies.USDT).TotalPnl > 0m);
    }

    [Fact]
    public void DualVenue_zero_funding_ablation_disables_bull_carry_hedge_and_records_zero_funding()
    {
        BacktestResult withFunding = RunDualVenueBullBacktest(BuildTestConfig(), includeFunding: true, out _);
        BacktestResult noFunding = RunDualVenueBullBacktest(BuildTestConfig(), includeFunding: false, out _);

        Assert.Empty(withFunding.FaultedStrategies);
        Assert.Empty(noFunding.FaultedStrategies);
        Assert.Empty(noFunding.Funding);
        Assert.DoesNotContain(noFunding.Positions, p => p.MarketKey == BtcPerp || p.MarketKey == EthPerp);
        Assert.True(withFunding.Funding.Sum(f => f.Amount) > 0m);
    }

    [Fact]
    public void DualVenue_no_hedge_ablation_increases_crash_drawdown_vs_hedged()
    {
        BacktestResult hedged = RunDualVenueCrashBacktest(BuildTestConfig(), out _);
        SpotCoreCrisisHedgeConfig noHedgeCfg = BuildTestConfig() with
        {
            CarryHedgeMin = 0m,
            CarryHedgeMax = 0m,
            StressHedgeMaxRatio = 0m,
            MinCrisisShortWeight = 0m,
            MaxCrisisShortWeight = 0m,
        };
        BacktestResult unhedged = RunDualVenueCrashBacktest(noHedgeCfg, out _);

        Assert.Empty(hedged.FaultedStrategies);
        Assert.Empty(unhedged.FaultedStrategies);
        Assert.DoesNotContain(unhedged.Positions, p => p.MarketKey == BtcPerp || p.MarketKey == EthPerp);

        decimal hedgedPnl = hedged.Currencies.Single(c => c.Currency == Currencies.USDT).TotalPnl;
        decimal unhedgedPnl = unhedged.Currencies.Single(c => c.Currency == Currencies.USDT).TotalPnl;
        Assert.True(hedgedPnl > unhedgedPnl, $"Expected hedged crash PnL ({hedgedPnl}) > unhedged ({unhedgedPnl}).");
    }

    [Fact]
    public void DualVenue_backtest_is_bit_for_bit_deterministic_across_runs()
    {
        BacktestResult r1 = RunDualVenueCrashBacktest(BuildTestConfig(), out SpotCoreCrisisHedgeStrategy s1);
        BacktestResult r2 = RunDualVenueCrashBacktest(BuildTestConfig(), out SpotCoreCrisisHedgeStrategy s2);

        var u1 = r1.Currencies.Single(c => c.Currency == Currencies.USDT);
        var u2 = r2.Currencies.Single(c => c.Currency == Currencies.USDT);

        Assert.Equal(r1.TotalOrders, r2.TotalOrders);
        Assert.Equal(r1.TotalPositions, r2.TotalPositions);
        Assert.Equal(r1.Funding.Count, r2.Funding.Count);
        Assert.Equal(u1.EndingBalance, u2.EndingBalance);
        Assert.Equal(u1.TotalPnl, u2.TotalPnl);
        Assert.Equal(s1.HighWaterMark, s2.HighWaterMark);
        Assert.Equal(s1.FundingEmaOf(BtcPerp), s2.FundingEmaOf(BtcPerp));
    }

    [Fact]
    public void DualVenue_backtest_is_invariant_to_intra_timestamp_bar_arrival_order()
    {
        BacktestResult normal = RunDualVenueCrashBacktest(BuildTestConfig(), out SpotCoreCrisisHedgeStrategy s1, reverseOrder: false);
        BacktestResult reversed = RunDualVenueCrashBacktest(BuildTestConfig(), out SpotCoreCrisisHedgeStrategy s2, reverseOrder: true);

        var u1 = normal.Currencies.Single(c => c.Currency == Currencies.USDT);
        var u2 = reversed.Currencies.Single(c => c.Currency == Currencies.USDT);

        Assert.Empty(normal.FaultedStrategies);
        Assert.Empty(reversed.FaultedStrategies);
        Assert.Equal(normal.TotalOrders, reversed.TotalOrders);
        Assert.Equal(normal.TotalPositions, reversed.TotalPositions);
        Assert.Equal(u1.EndingBalance, u2.EndingBalance);
        Assert.Equal(u1.TotalPnl, u2.TotalPnl);
        Assert.Equal(s1.HighWaterMark, s2.HighWaterMark);
        Assert.Equal(s1.BarStepsElapsed, s2.BarStepsElapsed);
    }

    [Fact]
    public void OnSave_and_OnLoad_roundtrip_preserves_dual_venue_state_latches_and_buffers()
    {
        _ = RunDualVenueCrashBacktest(BuildTestConfig(), out SpotCoreCrisisHedgeStrategy source);
        IDictionary<string, byte[]> saved = InvokeSave(source);
        Assert.Single(saved);

        SpotCoreCrisisHedgeStrategy restored = new(BuildTestConfig());
        InvokeLoad(restored, saved);

        Assert.Equal(source.HighWaterMark, restored.HighWaterMark);
        Assert.Equal(source.DrawdownBrakeLatched, restored.DrawdownBrakeLatched);
        Assert.Equal(source.CrisisStressLatched, restored.CrisisStressLatched);
        Assert.Equal(source.BarStepsElapsed, restored.BarStepsElapsed);
        Assert.Equal(source.LastRegime, restored.LastRegime);
        Assert.Equal(source.TotalFundingUpdatesObserved, restored.TotalFundingUpdatesObserved);
        Assert.Equal(source.FundingEmaOf(BtcPerp), restored.FundingEmaOf(BtcPerp));
        Assert.Equal(source.SpotHistoryCountOf(BtcSpot), restored.SpotHistoryCountOf(BtcSpot));
        Assert.Equal(source.SpotHistoryCountOf(SolSpot), restored.SpotHistoryCountOf(SolSpot));
    }

    [Fact]
    public void OnReset_clears_all_spot_perp_funding_correlation_and_brake_state()
    {
        _ = RunDualVenueCrashBacktest(BuildTestConfig(), out SpotCoreCrisisHedgeStrategy strat);
        Assert.True(strat.BarStepsElapsed > 0);
        Assert.True(strat.SpotHistoryCountOf(BtcSpot) > 0);
        Assert.True(strat.TotalFundingUpdatesObserved > 0);

        InvokeReset(strat);

        Assert.Equal(0m, strat.HighWaterMark);
        Assert.False(strat.DrawdownBrakeLatched);
        Assert.False(strat.CrisisStressLatched);
        Assert.Equal(0, strat.BarStepsElapsed);
        Assert.Equal(HedgeRegime.CalmUnhedged, strat.LastRegime);
        Assert.Equal(0, strat.TotalFundingUpdatesObserved);
        Assert.Null(strat.FundingEmaOf(BtcPerp));
        Assert.Equal(0, strat.SpotHistoryCountOf(BtcSpot));
    }

    private static SpotCoreCrisisHedgeConfig BuildTestConfig() => new()
    {
        StrategyId = new StrategyId("SpotCoreCrisisHedgeTest-001"),
        SpotVenue = BinanceSpot,
        PerpVenue = BinanceUsdm,
        SpotAssets =
        [
            new SpotCoreAssetConfig { Name = "BTC", MarketKey = BtcSpot, CandleSeries = BtcSpotSeries, BenchmarkWeight = 0.6m },
            new SpotCoreAssetConfig { Name = "ETH", MarketKey = EthSpot, CandleSeries = EthSpotSeries, BenchmarkWeight = 0.4m },
            new SpotCoreAssetConfig { Name = "SOL", MarketKey = SolSpot, CandleSeries = SolSpotSeries, BenchmarkWeight = 0m },
            new SpotCoreAssetConfig { Name = "BNB", MarketKey = BnbSpot, CandleSeries = BnbSpotSeries, BenchmarkWeight = 0m },
        ],
        BtcPerpMarketKey = BtcPerp,
        BtcPerpCandleSeries = BtcPerpSeries,
        EthPerpMarketKey = EthPerp,
        EthPerpCandleSeries = EthPerpSeries,
        FastVolWindowBars = 6,
        SlowVolWindowBars = 24,
        CorrelationWindowBars = 12,
        BetaWindowBars = 24,
        ShortTrendBars = 12,
        LongTrendBars = 24,
        FundingEmaPeriod = 5,
        MinFundingSamples = 4,
        RebalanceIntervalBars = 6,
    };

    private static BacktestEngine CreateDualVenueEngine(string runId, out CurrencyPair btcS, out CurrencyPair ethS, out CurrencyPair solS, out CurrencyPair bnbS, out CryptoPerpetual btcP, out CryptoPerpetual ethP)
    {
        BacktestEngine engine = new(new BacktestEngineConfig { RunId = runId });
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = BinanceSpot,
            OmsType = OmsType.Netting,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(65_000m, Currencies.USDT)],
            BarExecution = BarExecutionMode.OhlcPath,
        });
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = BinanceUsdm,
            OmsType = OmsType.Netting,
            AccountType = AccountType.Margin,
            StartingBalances = [new Money(35_000m, Currencies.USDT)],
            DefaultLeverage = 2.0m,
            Liquidate = true,
            BarExecution = BarExecutionMode.OhlcPath,
        });

        btcS = MakeSpot(BtcSpot, "BTCUSDT");
        ethS = MakeSpot(EthSpot, "ETHUSDT");
        solS = MakeSpot(SolSpot, "SOLUSDT");
        bnbS = MakeSpot(BnbSpot, "BNBUSDT");
        btcP = MakePerp(BtcPerp, "BTCUSDT");
        ethP = MakePerp(EthPerp, "ETHUSDT");

        engine.AddInstrument(btcS);
        engine.AddInstrument(ethS);
        engine.AddInstrument(solS);
        engine.AddInstrument(bnbS);
        engine.AddInstrument(btcP);
        engine.AddInstrument(ethP);
        return engine;
    }

    private static BacktestResult RunDualVenueBullBacktest(
        SpotCoreCrisisHedgeConfig cfg,
        bool includeFunding,
        out SpotCoreCrisisHedgeStrategy strategy)
    {
        BacktestEngine engine = CreateDualVenueEngine("synth-niche-b-bull", out var btcS, out var ethS, out var solS, out var bnbS, out var btcP, out var ethP);
        List<IData> data = new();
        long startNs = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero)).Value;
        long fourHoursNs = 4L * 3600L * UnixNanos.NanosPerSecond;

        decimal btcPx = 40_000m, ethPx = 2_400m, solPx = 100m, bnbPx = 350m;
        for (int i = 1; i <= 90; i++)
        {
            UnixNanos ts = new(startNs + (i * fourHoursNs));
            decimal j1 = (i % 2 == 0) ? 0.0025m : -0.0025m;
            decimal j2 = ((i / 2) % 2 == 0) ? 0.0025m : -0.0025m;

            decimal btcNext = btcPx * (1m + 0.0035m + j1);
            decimal ethNext = ethPx * (1m + 0.0034m + j2);
            decimal solNext = solPx * (1m + 0.0040m - j1);
            decimal bnbNext = bnbPx * (1m + 0.0032m - j2);

            AddBar(data, BtcSpotSeries, btcS, btcPx, btcNext, 0.003m, 50m, ts);
            AddBar(data, EthSpotSeries, ethS, ethPx, ethNext, 0.003m, 500m, ts);
            AddBar(data, SolSpotSeries, solS, solPx, solNext, 0.003m, 2_000m, ts);
            AddBar(data, BnbSpotSeries, bnbS, bnbPx, bnbNext, 0.003m, 300m, ts);
            AddBar(data, BtcPerpSeries, btcP, btcPx, btcNext, 0.003m, 50m, ts);
            AddBar(data, EthPerpSeries, ethP, ethPx, ethNext, 0.003m, 500m, ts);

            if (includeFunding && i % 2 == 0)
            {
                data.Add(new FundingRateUpdate(BtcPerp, 0.00025m, null, ts, ts));
                data.Add(new FundingRateUpdate(EthPerp, 0.00020m, null, ts, ts));
            }

            btcPx = btcNext; ethPx = ethNext; solPx = solNext; bnbPx = bnbNext;
        }

        engine.AddData(data);
        strategy = new SpotCoreCrisisHedgeStrategy(cfg);
        engine.AddStrategy(strategy);
        engine.Run();
        return engine.GetResult();
    }

    private static BacktestResult RunDualVenueCrashBacktest(
        SpotCoreCrisisHedgeConfig cfg,
        out SpotCoreCrisisHedgeStrategy strategy,
        bool reverseOrder = false)
    {
        BacktestEngine engine = CreateDualVenueEngine("synth-niche-b-crash", out var btcS, out var ethS, out var solS, out var bnbS, out var btcP, out var ethP);
        List<IData> data = new();
        long startNs = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero)).Value;
        long fourHoursNs = 4L * 3600L * UnixNanos.NanosPerSecond;

        decimal btcPx = 40_000m, ethPx = 2_400m, solPx = 100m, bnbPx = 350m;
        for (int i = 1; i <= 108; i++)
        {
            UnixNanos ts = new(startNs + (i * fourHoursNs));
            bool bull = i <= 42;
            decimal wick = bull ? 0.003m : 0.020m;

            decimal btcNext, ethNext, solNext, bnbNext;
            if (bull)
            {
                decimal j1 = (i % 2 == 0) ? 0.0025m : -0.0025m;
                decimal j2 = ((i / 2) % 2 == 0) ? 0.0025m : -0.0025m;
                btcNext = btcPx * (1m + 0.0035m + j1);
                ethNext = ethPx * (1m + 0.0034m + j2);
                solNext = solPx * (1m + 0.0040m - j1);
                bnbNext = bnbPx * (1m + 0.0032m - j2);
            }
            else
            {
                // Synchronized systemic crash with high correlation & high volatility.
                decimal j = (i % 2 == 0) ? 0.015m : -0.015m;
                btcNext = btcPx * (1m - 0.0080m + j);
                ethNext = ethPx * (1m - 0.0090m + j);
                solNext = solPx * (1m - 0.0110m + j);
                bnbNext = bnbPx * (1m - 0.0075m + j);
            }

            if (!reverseOrder)
            {
                AddBar(data, BtcSpotSeries, btcS, btcPx, btcNext, wick, 50m, ts);
                AddBar(data, EthSpotSeries, ethS, ethPx, ethNext, wick, 500m, ts);
                AddBar(data, SolSpotSeries, solS, solPx, solNext, wick, 2_000m, ts);
                AddBar(data, BnbSpotSeries, bnbS, bnbPx, bnbNext, wick, 300m, ts);
                AddBar(data, BtcPerpSeries, btcP, btcPx, btcNext, wick, 50m, ts);
                AddBar(data, EthPerpSeries, ethP, ethPx, ethNext, wick, 500m, ts);
            }
            else
            {
                AddBar(data, EthPerpSeries, ethP, ethPx, ethNext, wick, 500m, ts);
                AddBar(data, BtcPerpSeries, btcP, btcPx, btcNext, wick, 50m, ts);
                AddBar(data, BnbSpotSeries, bnbS, bnbPx, bnbNext, wick, 300m, ts);
                AddBar(data, SolSpotSeries, solS, solPx, solNext, wick, 2_000m, ts);
                AddBar(data, EthSpotSeries, ethS, ethPx, ethNext, wick, 500m, ts);
                AddBar(data, BtcSpotSeries, btcS, btcPx, btcNext, wick, 50m, ts);
            }

            if (i % 2 == 0)
            {
                decimal rate = bull ? 0.00020m : 0.00005m;
                data.Add(new FundingRateUpdate(BtcPerp, rate, null, ts, ts));
                data.Add(new FundingRateUpdate(EthPerp, rate, null, ts, ts));
            }

            btcPx = btcNext; ethPx = ethNext; solPx = solNext; bnbPx = bnbNext;
        }

        engine.AddData(data);
        strategy = new SpotCoreCrisisHedgeStrategy(cfg);
        engine.AddStrategy(strategy);
        engine.Run();
        return engine.GetResult();
    }

    private static BacktestResult RunDualVenueVerticalRallyBacktest(SpotCoreCrisisHedgeConfig cfg)
    {
        BacktestEngine engine = CreateDualVenueEngine("synth-niche-b-rally", out var btcS, out var ethS, out var solS, out var bnbS, out var btcP, out var ethP);
        List<IData> data = new();
        long startNs = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero)).Value;
        long fourHoursNs = 4L * 3600L * UnixNanos.NanosPerSecond;

        decimal btcPx = 40_000m, ethPx = 2_400m, solPx = 100m, bnbPx = 350m;
        for (int i = 1; i <= 72; i++)
        {
            UnixNanos ts = new(startNs + (i * fourHoursNs));
            decimal drift = i <= 42 ? 0.0035m : 0.0170m;
            decimal j = (i % 2 == 0) ? 0.003m : -0.003m;

            decimal btcNext = btcPx * (1m + drift + j);
            decimal ethNext = ethPx * (1m + drift - j);
            decimal solNext = solPx * (1m + drift + j);
            decimal bnbNext = bnbPx * (1m + drift - j);

            AddBar(data, BtcSpotSeries, btcS, btcPx, btcNext, 0.005m, 50m, ts);
            AddBar(data, EthSpotSeries, ethS, ethPx, ethNext, 0.005m, 500m, ts);
            AddBar(data, SolSpotSeries, solS, solPx, solNext, 0.005m, 2_000m, ts);
            AddBar(data, BnbSpotSeries, bnbS, bnbPx, bnbNext, 0.005m, 300m, ts);
            AddBar(data, BtcPerpSeries, btcP, btcPx, btcNext, 0.005m, 50m, ts);
            AddBar(data, EthPerpSeries, ethP, ethPx, ethNext, 0.005m, 500m, ts);

            if (i % 2 == 0)
            {
                data.Add(new FundingRateUpdate(BtcPerp, 0.00030m, null, ts, ts));
                data.Add(new FundingRateUpdate(EthPerp, 0.00030m, null, ts, ts));
            }

            btcPx = btcNext; ethPx = ethNext; solPx = solNext; bnbPx = bnbNext;
        }

        engine.AddData(data);
        engine.AddStrategy(new SpotCoreCrisisHedgeStrategy(cfg));
        engine.Run();
        return engine.GetResult();
    }

    private static void AddBar(
        List<IData> data,
        CandleSeries series,
        Instrument inst,
        decimal open,
        decimal close,
        decimal wickPct,
        decimal volume,
        UnixNanos ts)
    {
        decimal high = Math.Max(open, close) * (1m + wickPct);
        decimal low = Math.Min(open, close) * (1m - wickPct);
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

    private static IDictionary<string, byte[]> InvokeSave(SpotCoreCrisisHedgeStrategy s)
    {
        var method = typeof(SpotCoreCrisisHedgeStrategy)
            .GetMethod("OnSave", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        return (IDictionary<string, byte[]>)method.Invoke(s, null)!;
    }

    private static void InvokeLoad(SpotCoreCrisisHedgeStrategy s, IDictionary<string, byte[]> state)
    {
        var method = typeof(SpotCoreCrisisHedgeStrategy)
            .GetMethod("OnLoad", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        method.Invoke(s, [state]);
    }

    private static void InvokeReset(SpotCoreCrisisHedgeStrategy s)
    {
        var method = typeof(SpotCoreCrisisHedgeStrategy)
            .GetMethod("OnReset", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        method.Invoke(s, null);
    }
}
