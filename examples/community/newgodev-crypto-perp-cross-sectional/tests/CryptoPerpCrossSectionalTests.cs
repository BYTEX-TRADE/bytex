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

namespace Newgodev.Strategies.CryptoPerpCrossSectional.Tests;

public sealed class CryptoPerpCrossSectionalTests
{
    private static readonly Venue Binance = new("BINANCE");
    private static readonly MarketKey BtcPerp = MarketKey.Parse("bx-market:v2/BINANCE/BTCUSDT-PERP");
    private static readonly MarketKey EthPerp = MarketKey.Parse("bx-market:v2/BINANCE/ETHUSDT-PERP");
    private static readonly MarketKey SolPerp = MarketKey.Parse("bx-market:v2/BINANCE/SOLUSDT-PERP");
    private static readonly MarketKey BnbPerp = MarketKey.Parse("bx-market:v2/BINANCE/BNBUSDT-PERP");
    private static readonly CandleSeries BtcSeries = CandleSeries.Parse("bx-candle:v2/BINANCE/BTCUSDT-PERP/hour/4/last/provider");
    private static readonly CandleSeries EthSeries = CandleSeries.Parse("bx-candle:v2/BINANCE/ETHUSDT-PERP/hour/4/last/provider");
    private static readonly CandleSeries SolSeries = CandleSeries.Parse("bx-candle:v2/BINANCE/SOLUSDT-PERP/hour/4/last/provider");
    private static readonly CandleSeries BnbSeries = CandleSeries.Parse("bx-candle:v2/BINANCE/BNBUSDT-PERP/hour/4/last/provider");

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

    [Fact]
    public void DecimalLn_and_DecimalSqrt_match_analytical_identities()
    {
        Assert.Equal(0m, CrossSectionalFactorMath.ComputeDecimalLn(1m));
        Assert.True(Math.Abs(CrossSectionalFactorMath.ComputeDecimalLn(2m) - 0.6931471805599453094m) < 1e-16m);
        Assert.True(Math.Abs(CrossSectionalFactorMath.ComputeDecimalLn(10m) - 2.3025850929940456840m) < 1e-15m);
        Assert.True(Math.Abs(CrossSectionalFactorMath.ComputeDecimalLn(0.25m) + 1.3862943611198906188m) < 1e-15m);
        Assert.Throws<ArgumentOutOfRangeException>(() => CrossSectionalFactorMath.ComputeDecimalLn(0m));
        Assert.Throws<ArgumentOutOfRangeException>(() => CrossSectionalFactorMath.ComputeDecimalLn(-1m));

        Assert.Equal(0m, CrossSectionalFactorMath.ComputeDecimalSqrt(0m));
        Assert.Equal(0m, CrossSectionalFactorMath.ComputeDecimalSqrt(-4m));
        Assert.True(Math.Abs(CrossSectionalFactorMath.ComputeDecimalSqrt(16m) - 4m) < 1e-15m);
        Assert.True(Math.Abs(CrossSectionalFactorMath.ComputeDecimalSqrt(0.0004m) - 0.02m) < 1e-15m);
    }

    [Fact]
    public void UpdateEma_converges_cleanly_in_pure_decimal()
    {
        decimal? ema = null;
        ema = CrossSectionalFactorMath.UpdateEma(ema, 0.0001m, 9);
        Assert.Equal(0.0001m, ema);
        ema = CrossSectionalFactorMath.UpdateEma(ema, 0.0006m, 9);
        Assert.Equal(0.0002m, ema);
    }

    [Fact]
    public void MultiHorizonMomentum_computes_positive_negative_and_vol_normalized_scores()
    {
        List<decimal> up = new();
        List<decimal> down = new();
        decimal lpUp = 10.0m;
        decimal lpDown = 10.0m;
        for (int i = 0; i < 30; i++)
        {
            decimal jitter = (i % 2 == 0) ? 0.002m : -0.002m;
            lpUp += 0.005m + jitter;
            lpDown += -0.005m + jitter;
            up.Add(lpUp);
            down.Add(lpDown);
        }

        MomentumStats sUp = CrossSectionalFactorMath.ComputeMultiHorizonMomentum(up, 4, 12, 24, 12);
        MomentumStats sDown = CrossSectionalFactorMath.ComputeMultiHorizonMomentum(down, 4, 12, 24, 12);

        Assert.True(sUp.IsValid);
        Assert.True(sDown.IsValid);
        Assert.True(sUp.VolAdjustedScore > 0m);
        Assert.True(sDown.VolAdjustedScore < 0m);
        Assert.True(Math.Abs(sUp.RealizedVol - sDown.RealizedVol) < 1e-9m);
        Assert.True(Math.Abs(sUp.VolAdjustedScore + sDown.VolAdjustedScore) < 1e-6m);
    }

    [Fact]
    public void MultiHorizonMomentum_returns_invalid_on_short_or_flat_buffers()
    {
        Assert.False(CrossSectionalFactorMath.ComputeMultiHorizonMomentum([1m, 2m, 3m], 4, 12, 24, 12).IsValid);

        decimal[] constant = Enumerable.Repeat(10.0m, 30).ToArray();
        Assert.False(CrossSectionalFactorMath.ComputeMultiHorizonMomentum(constant, 4, 12, 24, 12).IsValid);
    }

    [Fact]
    public void DollarNeutralWeights_produces_exact_zero_net_exposure_and_inverse_vol_balance()
    {
        CrossSectionalAssetSnapshot sol = new(SolPerp, true, 0, 150m, 2.5m, 0.04m, 0.0001m, true);
        CrossSectionalAssetSnapshot btc = new(BtcPerp, true, 0, 60000m, 1.5m, 0.02m, 0.0001m, true);
        CrossSectionalAssetSnapshot bnb = new(BnbPerp, true, 0, 500m, -1.0m, 0.02m, 0.0001m, true);
        CrossSectionalAssetSnapshot eth = new(EthPerp, true, 0, 3000m, -2.0m, 0.04m, 0.0001m, true);

        var w = CrossSectionalFactorMath.ComputeDollarNeutralWeights(
            [sol, btc, bnb, eth], legsPerSide: 2, fundingPenaltyWeight: 0.25m, minFundingDispersion: 0.00001m,
            maxLongFundingRate: 0.0005m, maxShortNegativeFundingRate: 0.0003m, extremeFundingPenaltyZ: 0.5m,
            scoreHysteresis: 0m, minMomentumSpread: 0.25m, targetGrossExposure: 1.20m,
            maxSingleAssetWeight: 0.50m, exposureScale: 1.0m);

        // Long basket: BTC (vol 0.02 -> inv 50) & SOL (vol 0.04 -> inv 25) => 2/3 & 1/3 of 0.60 = 0.40 & 0.20.
        Assert.True(Math.Abs(w[BtcPerp] - 0.40m) < 1e-9m);
        Assert.True(Math.Abs(w[SolPerp] - 0.20m) < 1e-9m);
        Assert.True(Math.Abs(w[BnbPerp] + 0.40m) < 1e-9m);
        Assert.True(Math.Abs(w[EthPerp] + 0.20m) < 1e-9m);
        Assert.True(Math.Abs(w.Values.Sum()) < 1e-12m);
        Assert.True(Math.Abs(w.Values.Sum(Math.Abs) - 1.20m) < 1e-9m);
    }

    [Fact]
    public void DollarNeutralWeights_preserves_exact_zero_net_exposure_when_single_asset_cap_binds()
    {
        // BTC has 10x lower vol than SOL, so uncapped BTC would want > 0.54; cap at 0.35 must redistribute and keep sum == 0.
        CrossSectionalAssetSnapshot btc = new(BtcPerp, true, 0, 60000m, 2.0m, 0.005m, 0.0001m, true);
        CrossSectionalAssetSnapshot sol = new(SolPerp, true, 0, 150m, 1.5m, 0.050m, 0.0001m, true);
        CrossSectionalAssetSnapshot eth = new(EthPerp, true, 0, 3000m, -1.0m, 0.025m, 0.0001m, true);
        CrossSectionalAssetSnapshot bnb = new(BnbPerp, true, 0, 500m, -2.0m, 0.025m, 0.0001m, true);

        var w = CrossSectionalFactorMath.ComputeDollarNeutralWeights(
            [btc, sol, eth, bnb], 2, 0.25m, 0.00001m, 0.0005m, 0.0003m, 0.5m,
            0m, 0.25m, targetGrossExposure: 1.20m, maxSingleAssetWeight: 0.35m, exposureScale: 1.0m);

        Assert.All(w.Values, weight => Assert.True(Math.Abs(weight) <= 0.350000001m));
        Assert.True(Math.Abs(w.Values.Sum()) < 1e-12m, $"Expected exact dollar neutrality, got net {w.Values.Sum()}");
    }

    [Fact]
    public void FundingCrowdingPenalty_penalizes_overcrowded_longs_and_favors_negative_funding_assets()
    {
        // Two assets tied in momentum (1.0 vs 1.0), but ETH has extreme high funding (+0.0008) while SOL has negative funding (-0.0002).
        CrossSectionalAssetSnapshot btc = new(BtcPerp, true, 0, 60000m, 2.0m, 0.02m, 0.0001m, true);
        CrossSectionalAssetSnapshot eth = new(EthPerp, true, 0, 3000m, 1.0m, 0.02m, 0.0008m, true);
        CrossSectionalAssetSnapshot sol = new(SolPerp, true, 0, 150m, 1.0m, 0.02m, -0.0002m, true);
        CrossSectionalAssetSnapshot bnb = new(BnbPerp, true, 0, 500m, -2.0m, 0.02m, 0.0001m, true);

        var w = CrossSectionalFactorMath.ComputeDollarNeutralWeights(
            [btc, eth, sol, bnb], legsPerSide: 2, fundingPenaltyWeight: 0.30m, minFundingDispersion: 0.00001m,
            maxLongFundingRate: 0.0005m, maxShortNegativeFundingRate: 0.0003m, extremeFundingPenaltyZ: 0.5m,
            scoreHysteresis: 0m, minMomentumSpread: 0.25m, targetGrossExposure: 1.20m,
            maxSingleAssetWeight: 0.45m, exposureScale: 1.0m);

        // SOL must enter the Long basket while overcrowded ETH is demoted into the Short basket.
        Assert.True(w[SolPerp] > 0m);
        Assert.True(w[EthPerp] < 0m);
        Assert.True(Math.Abs(w.Values.Sum()) < 1e-12m);
    }

    [Fact]
    public void ExtremeShortSqueezeGuard_protects_against_shorting_heavily_negative_funding_perps()
    {
        // Two weak assets tied in momentum (-1.0 vs -1.0), but SOL has deep negative funding (-0.0006, squeeze trap) while ETH is +0.0002.
        CrossSectionalAssetSnapshot btc = new(BtcPerp, true, 0, 60000m, 2.0m, 0.02m, 0.0001m, true);
        CrossSectionalAssetSnapshot bnb = new(BnbPerp, true, 0, 500m, 1.5m, 0.02m, 0.0001m, true);
        CrossSectionalAssetSnapshot sol = new(SolPerp, true, 0, 150m, -1.0m, 0.02m, -0.0006m, true);
        CrossSectionalAssetSnapshot eth = new(EthPerp, true, 0, 3000m, -1.0m, 0.02m, 0.0002m, true);

        var w = CrossSectionalFactorMath.ComputeDollarNeutralWeights(
            [btc, bnb, sol, eth], legsPerSide: 1, fundingPenaltyWeight: 0.25m, minFundingDispersion: 0.00001m,
            maxLongFundingRate: 0.0005m, maxShortNegativeFundingRate: 0.0003m, extremeFundingPenaltyZ: 0.6m,
            scoreHysteresis: 0m, minMomentumSpread: 0.25m, targetGrossExposure: 1.00m,
            maxSingleAssetWeight: 0.60m, exposureScale: 1.0m);

        // ETH (positive funding) is chosen as the single short leg instead of squeeze-trap SOL.
        Assert.True(w[EthPerp] < 0m);
        Assert.Equal(0m, w[SolPerp]);
    }

    [Fact]
    public void ScoreHysteresis_prevents_rank_flip_on_negligible_momentum_ties()
    {
        CrossSectionalAssetSnapshot btc = new(BtcPerp, true, 1, 60000m, 0.98m, 0.02m, 0.0001m, true);
        CrossSectionalAssetSnapshot eth = new(EthPerp, true, -1, 3000m, 1.02m, 0.02m, 0.0001m, true);
        CrossSectionalAssetSnapshot sol = new(SolPerp, true, 1, 150m, 2.00m, 0.02m, 0.0001m, true);
        CrossSectionalAssetSnapshot bnb = new(BnbPerp, true, -1, 500m, -2.00m, 0.02m, 0.0001m, true);

        var w = CrossSectionalFactorMath.ComputeDollarNeutralWeights(
            [btc, eth, sol, bnb], legsPerSide: 2, fundingPenaltyWeight: 0m, minFundingDispersion: 0.00001m,
            maxLongFundingRate: 0.0005m, maxShortNegativeFundingRate: 0.0003m, extremeFundingPenaltyZ: 0m,
            scoreHysteresis: 0.20m, minMomentumSpread: 0.25m, targetGrossExposure: 1.20m,
            maxSingleAssetWeight: 0.45m, exposureScale: 1.0m);

        Assert.True(w[BtcPerp] > 0m);
        Assert.True(w[EthPerp] < 0m);
    }

    [Fact]
    public void DollarNeutralWeights_stays_flat_when_momentum_dispersion_is_below_minimum_spread()
    {
        CrossSectionalAssetSnapshot a = new(BtcPerp, true, 0, 60000m, 0.50m, 0.02m, 0.0001m, true);
        CrossSectionalAssetSnapshot b = new(EthPerp, true, 0, 3000m, 0.55m, 0.02m, 0.0001m, true);
        CrossSectionalAssetSnapshot c = new(SolPerp, true, 0, 150m, 0.58m, 0.02m, 0.0001m, true);
        CrossSectionalAssetSnapshot d = new(BnbPerp, true, 0, 500m, 0.60m, 0.02m, 0.0001m, true);

        var w = CrossSectionalFactorMath.ComputeDollarNeutralWeights(
            [a, b, c, d], 2, 0.25m, 0.00001m, 0.0005m, 0.0003m, 0.5m,
            0.15m, minMomentumSpread: 0.25m, targetGrossExposure: 1.20m, maxSingleAssetWeight: 0.45m, exposureScale: 1.0m);

        Assert.All(w.Values, x => Assert.Equal(0m, x));
    }

    [Fact]
    public void DollarNeutralWeights_scales_down_proportionally_under_drawdown_brake()
    {
        CrossSectionalAssetSnapshot[] snaps =
        [
            new(BtcPerp, true, 0, 60000m, 2.0m, 0.02m, 0.0001m, true),
            new(SolPerp, true, 0, 150m, 1.5m, 0.03m, 0.0001m, true),
            new(EthPerp, true, 0, 3000m, -1.0m, 0.02m, 0.0001m, true),
            new(BnbPerp, true, 0, 500m, -2.0m, 0.03m, 0.0001m, true),
        ];

        var full = CrossSectionalFactorMath.ComputeDollarNeutralWeights(snaps, 2, 0.25m, 0.00001m, 0.0005m, 0.0003m, 0.5m, 0m, 0.25m, 1.20m, 0.45m, 1.0m);
        var half = CrossSectionalFactorMath.ComputeDollarNeutralWeights(snaps, 2, 0.25m, 0.00001m, 0.0005m, 0.0003m, 0.5m, 0m, 0.25m, 1.20m, 0.45m, 0.5m);

        foreach (MarketKey k in full.Keys)
        {
            Assert.True(Math.Abs((full[k] * 0.5m) - half[k]) < 1e-12m);
        }
    }

    [Fact]
    public void DrawdownBrake_and_ShouldRebalance_enforce_exact_hysteresis_rules()
    {
        var ok = CrossSectionalFactorMath.EvaluateDrawdownBrake(100_000m, 100_000m, false, 0.12m, 0.22m, 0.06m, 0.50m);
        Assert.Equal(1m, ok.ExposureScale);
        Assert.False(ok.DefensiveMode);

        var mid = CrossSectionalFactorMath.EvaluateDrawdownBrake(83_000m, 100_000m, false, 0.12m, 0.22m, 0.06m, 0.50m);
        Assert.Equal(0.75m, mid.ExposureScale);
        Assert.False(mid.DefensiveMode);

        var hard = CrossSectionalFactorMath.EvaluateDrawdownBrake(77_000m, 100_000m, false, 0.12m, 0.22m, 0.06m, 0.50m);
        Assert.Equal(0.50m, hard.ExposureScale);
        Assert.True(hard.DefensiveMode);

        var latched = CrossSectionalFactorMath.EvaluateDrawdownBrake(90_000m, 100_000m, true, 0.12m, 0.22m, 0.06m, 0.50m);
        Assert.Equal(0.50m, latched.ExposureScale);
        Assert.True(latched.DefensiveMode);

        var recovered = CrossSectionalFactorMath.EvaluateDrawdownBrake(95_000m, 100_000m, true, 0.12m, 0.22m, 0.06m, 0.50m);
        Assert.Equal(1m, recovered.ExposureScale);
        Assert.False(recovered.DefensiveMode);

        Assert.False(CrossSectionalFactorMath.ShouldRebalance(0m, 0m, 0.05m));
        Assert.True(CrossSectionalFactorMath.ShouldRebalance(0m, 0.02m, 0.05m));
        Assert.True(CrossSectionalFactorMath.ShouldRebalance(0.02m, 0m, 0.05m));
        Assert.True(CrossSectionalFactorMath.ShouldRebalance(0.20m, -0.20m, 0.05m));
        Assert.False(CrossSectionalFactorMath.ShouldRebalance(0.30m, 0.33m, 0.05m));
        Assert.True(CrossSectionalFactorMath.ShouldRebalance(0.30m, 0.36m, 0.05m));
    }

    [Fact]
    public void Constructor_rejects_invalid_configurations_and_duplicate_assets()
    {
        Assert.Throws<ArgumentException>(() => new CryptoPerpCrossSectionalStrategy(new CryptoPerpCrossSectionalConfig
        {
            Venue = Binance,
            Assets = [new PerpAssetConfig { MarketKey = BtcPerp, CandleSeries = BtcSeries }],
        }));

        Assert.Throws<ArgumentException>(() => new CryptoPerpCrossSectionalStrategy(new CryptoPerpCrossSectionalConfig
        {
            Venue = Binance,
            Assets =
            [
                new PerpAssetConfig { MarketKey = BtcPerp, CandleSeries = BtcSeries },
                new PerpAssetConfig { MarketKey = BtcPerp, CandleSeries = BtcSeries },
            ],
            LegsPerSide = 1,
        }));

        Assert.Throws<ArgumentOutOfRangeException>(() => new CryptoPerpCrossSectionalStrategy(BuildTestConfig() with
        {
            ShortLookbackBars = 20,
            MediumLookbackBars = 10,
        }));

        Assert.Throws<ArgumentOutOfRangeException>(() => new CryptoPerpCrossSectionalStrategy(BuildTestConfig() with
        {
            LegsPerSide = 3,
        }));

        Assert.Throws<ArgumentOutOfRangeException>(() => new CryptoPerpCrossSectionalStrategy(BuildTestConfig() with
        {
            SoftDrawdownLimit = 0.25m,
            HardDrawdownLimit = 0.20m,
        }));
    }

    [Fact]
    public void Plugin_exposes_expected_id_and_version()
    {
        CryptoPerpCrossSectionalPlugin plugin = new();
        Assert.Equal("newgodev.crypto-perp-cross-sectional", plugin.Id);
        Assert.Equal("1.0.0", plugin.Version);
    }

    [Fact]
    public void Synthetic_four_perp_momentum_rotation_backtest_profits_uses_both_sides_and_is_deterministic()
    {
        BacktestResult run1 = RunSyntheticRotationBacktest(out CryptoPerpCrossSectionalStrategy strat1);
        BacktestResult run2 = RunSyntheticRotationBacktest(out CryptoPerpCrossSectionalStrategy strat2);

        Assert.Empty(run1.FaultedStrategies);
        Assert.Empty(run1.Liquidations);
        Assert.True(strat1.TotalFundingUpdatesObserved >= 200);
        Assert.True(run1.TotalOrders >= 12, $"Expected cross-sectional rotations across both halves, got {run1.TotalOrders} orders.");
        Assert.True(run1.Orders.All(o => o.Type == OrderType.Limit));
        Assert.Contains(run1.Positions, p => p.EntrySide == PositionSide.Long);
        Assert.Contains(run1.Positions, p => p.EntrySide == PositionSide.Short);
        Assert.Contains(run1.Positions, p => p.MarketKey == BtcPerp);
        Assert.Contains(run1.Positions, p => p.MarketKey == EthPerp);
        Assert.Contains(run1.Positions, p => p.MarketKey == SolPerp);
        Assert.Contains(run1.Positions, p => p.MarketKey == BnbPerp);
        Assert.True(run1.Funding.Count > 0);
        Assert.True(run1.Currencies[0].TotalPnl > 0m, $"Expected positive dollar-neutral factor PnL, observed {run1.Currencies[0].TotalPnl}");

        // Bit-for-bit determinism across runs.
        Assert.Equal(run1.TotalOrders, run2.TotalOrders);
        Assert.Equal(run1.TotalPositions, run2.TotalPositions);
        Assert.Equal(run1.Funding.Count, run2.Funding.Count);
        Assert.Equal(run1.Currencies[0].EndingBalance, run2.Currencies[0].EndingBalance);
        Assert.Equal(run1.Currencies[0].TotalPnl, run2.Currencies[0].TotalPnl);
        Assert.Equal(strat1.HighWaterMark, strat2.HighWaterMark);
        Assert.Equal(strat1.FundingEmaOf(BtcPerp), strat2.FundingEmaOf(BtcPerp));
        Assert.Equal(strat1.FundingEmaOf(SolPerp), strat2.FundingEmaOf(SolPerp));
    }

    [Fact]
    public void Synthetic_backtest_is_invariant_to_intra_timestamp_bar_arrival_order()
    {
        BacktestResult normal = RunSyntheticRotationBacktest(out CryptoPerpCrossSectionalStrategy s1, reverseIntraTimestampOrder: false);
        BacktestResult reversed = RunSyntheticRotationBacktest(out CryptoPerpCrossSectionalStrategy s2, reverseIntraTimestampOrder: true);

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
    public void Synthetic_funding_crowding_penalty_improves_net_funding_carry_in_ablation()
    {
        // High positive funding on SOL/BTC and negative funding on ETH/BNB while prices have near-identical moderate trends.
        CryptoPerpCrossSectionalConfig withPenalty = BuildTestConfig() with { FundingPenaltyWeight = 1.5m, MinMomentumSpread = 0.05m };
        CryptoPerpCrossSectionalConfig noPenalty = BuildTestConfig() with { FundingPenaltyWeight = 0m, ExtremeFundingPenaltyZ = 0m, MinMomentumSpread = 0.05m };

        BacktestResult penalizedRun = RunSyntheticFundingAblationBacktest(withPenalty);
        BacktestResult unpenalizedRun = RunSyntheticFundingAblationBacktest(noPenalty);

        Assert.Empty(penalizedRun.FaultedStrategies);
        Assert.Empty(unpenalizedRun.FaultedStrategies);
        decimal penalizedFunding = penalizedRun.Funding.Sum(f => f.Amount);
        decimal unpenalizedFunding = unpenalizedRun.Funding.Sum(f => f.Amount);
        Assert.True(penalizedFunding > unpenalizedFunding,
            $"Expected funding-crowding penalty ({penalizedFunding}) to earn better net funding than unpenalized ({unpenalizedFunding}).");
    }

    [Fact]
    public void Synthetic_bear_crash_remains_dollar_neutral_without_liquidations()
    {
        // All 4 perpetuals crash 40-70% simultaneously; dollar-neutral book must survive with 0 liquidations and positive relative PnL.
        CryptoPerpetual btc = MakePerp(BtcPerp, "BTCUSDT");
        CryptoPerpetual eth = MakePerp(EthPerp, "ETHUSDT");
        CryptoPerpetual sol = MakePerp(SolPerp, "SOLUSDT");
        CryptoPerpetual bnb = MakePerp(BnbPerp, "BNBUSDT");

        BacktestEngine engine = new(new BacktestEngineConfig { RunId = "synth-bear-crash" });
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
        engine.AddInstrument(sol);
        engine.AddInstrument(bnb);

        List<IData> data = new();
        long startNs = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero)).Value;
        long fourHoursNs = 4L * 3600L * UnixNanos.NanosPerSecond;
        decimal btcPx = 50_000m, ethPx = 3_500m, solPx = 180m, bnbPx = 500m;
        for (int i = 1; i <= 90; i++)
        {
            UnixNanos ts = new(startNs + (i * fourHoursNs));
            decimal j = (i % 2 == 0) ? 0.002m : -0.002m;
            decimal btcNext = btcPx * (1m - 0.003m + j);
            decimal bnbNext = bnbPx * (1m - 0.004m - j);
            decimal ethNext = ethPx * (1m - 0.010m + j);
            decimal solNext = solPx * (1m - 0.013m - j);

            AddBar(data, BtcSeries, btc, btcPx, btcNext, 50m, ts);
            AddBar(data, EthSeries, eth, ethPx, ethNext, 500m, ts);
            AddBar(data, SolSeries, sol, solPx, solNext, 2_000m, ts);
            AddBar(data, BnbSeries, bnb, bnbPx, bnbNext, 300m, ts);
            btcPx = btcNext; ethPx = ethNext; solPx = solNext; bnbPx = bnbNext;
        }

        engine.AddData(data);
        engine.AddStrategy(new CryptoPerpCrossSectionalStrategy(BuildTestConfig()));
        engine.Run();
        BacktestResult result = engine.GetResult();

        Assert.Empty(result.FaultedStrategies);
        Assert.Empty(result.Liquidations);
        Assert.True(result.TotalOrders > 0);
        Assert.True(result.Currencies[0].TotalPnl > 0m, $"Expected dollar-neutral profit in bear crash dispersion, got {result.Currencies[0].TotalPnl}");
    }

    [Fact]
    public void Checkpoint_Save_and_Load_roundtrip_preserves_log_buffers_funding_and_risk_state()
    {
        _ = RunSyntheticRotationBacktest(out CryptoPerpCrossSectionalStrategy source);
        IDictionary<string, byte[]> saved = ((IStatefulAccessor)new Accessor(source)).Save();

        CryptoPerpCrossSectionalStrategy restored = new(BuildTestConfig());
        ((IStatefulAccessor)new Accessor(restored)).Load(saved);

        Assert.Equal(source.HighWaterMark, restored.HighWaterMark);
        Assert.Equal(source.DrawdownBrakeLatched, restored.DrawdownBrakeLatched);
        Assert.Equal(source.BarStepsElapsed, restored.BarStepsElapsed);
        Assert.Equal(source.TotalFundingUpdatesObserved, restored.TotalFundingUpdatesObserved);
        Assert.Equal(source.FundingEmaOf(BtcPerp), restored.FundingEmaOf(BtcPerp));
        Assert.Equal(source.FundingEmaOf(SolPerp), restored.FundingEmaOf(SolPerp));
        Assert.Equal(source.LogHistoryCountOf(BtcPerp), restored.LogHistoryCountOf(BtcPerp));
        Assert.Equal(source.LogHistoryCountOf(EthPerp), restored.LogHistoryCountOf(EthPerp));
    }

    [Fact]
    public void OnReset_clears_all_log_buffers_funding_and_risk_state()
    {
        _ = RunSyntheticRotationBacktest(out CryptoPerpCrossSectionalStrategy strat);
        Assert.True(strat.BarStepsElapsed > 0);
        Assert.True(strat.LogHistoryCountOf(BtcPerp) > 0);
        Assert.True(strat.TotalFundingUpdatesObserved > 0);

        typeof(CryptoPerpCrossSectionalStrategy)
            .GetMethod("OnReset", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(strat, null);

        Assert.Equal(0m, strat.HighWaterMark);
        Assert.False(strat.DrawdownBrakeLatched);
        Assert.Equal(0, strat.BarStepsElapsed);
        Assert.Equal(0, strat.TotalFundingUpdatesObserved);
        Assert.Null(strat.FundingEmaOf(BtcPerp));
        Assert.Equal(0, strat.LogHistoryCountOf(BtcPerp));
        Assert.Equal(0, strat.LogHistoryCountOf(SolPerp));
    }

    [Fact]
    public void Unready_assets_are_cleanly_excluded_without_breaking_dollar_neutrality()
    {
        CrossSectionalAssetSnapshot ready1 = new(BtcPerp, true, 0, 60000m, 2.0m, 0.02m, 0.0001m, true);
        CrossSectionalAssetSnapshot ready2 = new(EthPerp, true, 0, 3000m, -2.0m, 0.02m, 0.0001m, true);
        CrossSectionalAssetSnapshot unready1 = new(SolPerp, false, 0, 150m, 5.0m, 0.04m, 0.0001m, true);
        CrossSectionalAssetSnapshot unready2 = new(BnbPerp, false, 0, 500m, -5.0m, 0.03m, 0.0001m, true);

        var w = CrossSectionalFactorMath.ComputeDollarNeutralWeights(
            [ready1, ready2, unready1, unready2], legsPerSide: 2, 0.25m, 0.00001m, 0.0005m, 0.0003m, 0.5m,
            0m, 0.25m, targetGrossExposure: 1.00m, maxSingleAssetWeight: 0.60m, exposureScale: 1.0m);

        Assert.Equal(0.50m, w[BtcPerp]);
        Assert.Equal(-0.50m, w[EthPerp]);
        Assert.Equal(0m, w[SolPerp]);
        Assert.Equal(0m, w[BnbPerp]);
    }

    [Fact]
    public void Tie_breaking_is_deterministic_by_market_key_ordinal_independent_of_snapshot_order()
    {
        CrossSectionalAssetSnapshot a = new(BtcPerp, true, 0, 60000m, 1.0m, 0.02m, 0.0001m, true);
        CrossSectionalAssetSnapshot b = new(EthPerp, true, 0, 3000m, 1.0m, 0.02m, 0.0001m, true);
        CrossSectionalAssetSnapshot c = new(SolPerp, true, 0, 150m, -1.0m, 0.02m, 0.0001m, true);
        CrossSectionalAssetSnapshot d = new(BnbPerp, true, 0, 500m, -1.0m, 0.02m, 0.0001m, true);

        var w1 = CrossSectionalFactorMath.ComputeDollarNeutralWeights([a, b, c, d], 1, 0m, 0.00001m, 0.0005m, 0.0003m, 0m, 0m, 0.25m, 1.0m, 0.6m, 1.0m);
        var w2 = CrossSectionalFactorMath.ComputeDollarNeutralWeights([d, c, b, a], 1, 0m, 0.00001m, 0.0005m, 0.0003m, 0m, 0m, 0.25m, 1.0m, 0.6m, 1.0m);

        foreach (MarketKey k in w1.Keys)
        {
            Assert.Equal(w1[k], w2[k]);
        }
    }

    private interface IStatefulAccessor
    {
        IDictionary<string, byte[]> Save();
        void Load(IDictionary<string, byte[]> state);
    }

    private sealed class Accessor(CryptoPerpCrossSectionalStrategy s) : IStatefulAccessor
    {
        public IDictionary<string, byte[]> Save() =>
            (IDictionary<string, byte[]>)typeof(CryptoPerpCrossSectionalStrategy)
                .GetMethod("OnSave", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(s, null)!;

        public void Load(IDictionary<string, byte[]> state) =>
            typeof(CryptoPerpCrossSectionalStrategy)
                .GetMethod("OnLoad", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(s, [state]);
    }

    private static CryptoPerpCrossSectionalConfig BuildTestConfig() => new()
    {
        StrategyId = new StrategyId("CrossSectionalTest-001"),
        Venue = Binance,
        Assets =
        [
            new PerpAssetConfig { MarketKey = BtcPerp, CandleSeries = BtcSeries },
            new PerpAssetConfig { MarketKey = EthPerp, CandleSeries = EthSeries },
            new PerpAssetConfig { MarketKey = SolPerp, CandleSeries = SolSeries },
            new PerpAssetConfig { MarketKey = BnbPerp, CandleSeries = BnbSeries },
        ],
        ShortLookbackBars = 4,
        MediumLookbackBars = 12,
        LongLookbackBars = 24,
        VolWindowBars = 12,
        LegsPerSide = 2,
        FundingEmaPeriod = 5,
        MinFundingSamples = 4,
        RebalanceIntervalBars = 6,
    };

    private static BacktestResult RunSyntheticRotationBacktest(
        out CryptoPerpCrossSectionalStrategy strategy,
        bool reverseIntraTimestampOrder = false)
    {
        CryptoPerpetual btc = MakePerp(BtcPerp, "BTCUSDT");
        CryptoPerpetual eth = MakePerp(EthPerp, "ETHUSDT");
        CryptoPerpetual sol = MakePerp(SolPerp, "SOLUSDT");
        CryptoPerpetual bnb = MakePerp(BnbPerp, "BNBUSDT");

        BacktestEngine engine = new(new BacktestEngineConfig { RunId = "synth-xsec-rotation" });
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
        engine.AddInstrument(sol);
        engine.AddInstrument(bnb);

        List<IData> data = new();
        long startNs = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero)).Value;
        long fourHoursNs = 4L * 3600L * UnixNanos.NanosPerSecond;

        decimal btcPx = 40_000m, ethPx = 2_400m, solPx = 100m, bnbPx = 350m;
        for (int i = 1; i <= 120; i++)
        {
            UnixNanos ts = new(startNs + (i * fourHoursNs));
            decimal j = (i % 2 == 0) ? 0.002m : -0.002m;
            bool firstHalf = i <= 60;

            decimal btcNext = btcPx * (1m + (firstHalf ? 0.0045m : -0.0045m) + j);
            decimal solNext = solPx * (1m + (firstHalf ? 0.0065m : -0.0065m) - j);
            decimal ethNext = ethPx * (1m + (firstHalf ? -0.0045m : 0.0045m) + j);
            decimal bnbNext = bnbPx * (1m + (firstHalf ? -0.0060m : 0.0060m) - j);

            if (!reverseIntraTimestampOrder)
            {
                AddBar(data, BtcSeries, btc, btcPx, btcNext, 50m, ts);
                AddBar(data, EthSeries, eth, ethPx, ethNext, 500m, ts);
                AddBar(data, SolSeries, sol, solPx, solNext, 2_000m, ts);
                AddBar(data, BnbSeries, bnb, bnbPx, bnbNext, 300m, ts);
            }
            else
            {
                AddBar(data, BnbSeries, bnb, bnbPx, bnbNext, 300m, ts);
                AddBar(data, SolSeries, sol, solPx, solNext, 2_000m, ts);
                AddBar(data, EthSeries, eth, ethPx, ethNext, 500m, ts);
                AddBar(data, BtcSeries, btc, btcPx, btcNext, 50m, ts);
            }

            if (i % 2 == 0)
            {
                data.Add(new FundingRateUpdate(BtcPerp, 0.00010m, null, ts, ts));
                data.Add(new FundingRateUpdate(EthPerp, 0.00015m, null, ts, ts));
                data.Add(new FundingRateUpdate(SolPerp, 0.00005m, null, ts, ts));
                data.Add(new FundingRateUpdate(BnbPerp, 0.00020m, null, ts, ts));
            }

            btcPx = btcNext; ethPx = ethNext; solPx = solNext; bnbPx = bnbNext;
        }

        engine.AddData(data);
        strategy = new CryptoPerpCrossSectionalStrategy(BuildTestConfig());
        engine.AddStrategy(strategy);
        engine.Run();
        return engine.GetResult();
    }

    private static BacktestResult RunSyntheticFundingAblationBacktest(CryptoPerpCrossSectionalConfig cfg)
    {
        CryptoPerpetual btc = MakePerp(BtcPerp, "BTCUSDT");
        CryptoPerpetual eth = MakePerp(EthPerp, "ETHUSDT");
        CryptoPerpetual sol = MakePerp(SolPerp, "SOLUSDT");
        CryptoPerpetual bnb = MakePerp(BnbPerp, "BNBUSDT");

        BacktestEngine engine = new(new BacktestEngineConfig { RunId = "synth-xsec-funding-ablation" });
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
        engine.AddInstrument(sol);
        engine.AddInstrument(bnb);

        List<IData> data = new();
        long startNs = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero)).Value;
        long fourHoursNs = 4L * 3600L * UnixNanos.NanosPerSecond;

        decimal btcPx = 40_000m, ethPx = 2_400m, solPx = 100m, bnbPx = 350m;
        for (int i = 1; i <= 80; i++)
        {
            UnixNanos ts = new(startNs + (i * fourHoursNs));
            decimal j = (i % 2 == 0) ? 0.002m : -0.002m;
            // BTC & SOL have slightly higher momentum than ETH & BNB, but BTC & SOL have toxic positive funding (+0.0008).
            decimal btcNext = btcPx * (1m + 0.0012m + j);
            decimal solNext = solPx * (1m + 0.0011m - j);
            decimal ethNext = ethPx * (1m + 0.0008m + j);
            decimal bnbNext = bnbPx * (1m + 0.0007m - j);

            AddBar(data, BtcSeries, btc, btcPx, btcNext, 50m, ts);
            AddBar(data, EthSeries, eth, ethPx, ethNext, 500m, ts);
            AddBar(data, SolSeries, sol, solPx, solNext, 2_000m, ts);
            AddBar(data, BnbSeries, bnb, bnbPx, bnbNext, 300m, ts);

            if (i % 2 == 0)
            {
                data.Add(new FundingRateUpdate(BtcPerp, 0.00080m, null, ts, ts));
                data.Add(new FundingRateUpdate(SolPerp, 0.00080m, null, ts, ts));
                data.Add(new FundingRateUpdate(EthPerp, -0.00025m, null, ts, ts));
                data.Add(new FundingRateUpdate(BnbPerp, -0.00025m, null, ts, ts));
            }

            btcPx = btcNext; ethPx = ethNext; solPx = solNext; bnbPx = bnbNext;
        }

        engine.AddData(data);
        engine.AddStrategy(new CryptoPerpCrossSectionalStrategy(cfg));
        engine.Run();
        return engine.GetResult();
    }

    private static void AddBar(
        List<IData> data,
        CandleSeries series,
        CryptoPerpetual inst,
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
