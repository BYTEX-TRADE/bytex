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

namespace Newgodev.Strategies.FundingCarryRegime.Tests;

public sealed class FundingCarryRegimeTests
{
    private static readonly Venue Binance = new("BINANCE");
    private static readonly MarketKey BtcPerp = MarketKey.Parse("bx-market:v2/BINANCE/BTCUSDT-PERP");
    private static readonly MarketKey EthPerp = MarketKey.Parse("bx-market:v2/BINANCE/ETHUSDT-PERP");
    private static readonly MarketKey SolPerp = MarketKey.Parse("bx-market:v2/BINANCE/SOLUSDT-PERP");
    private static readonly MarketKey BnbPerp = MarketKey.Parse("bx-market:v2/BINANCE/BNBUSDT-PERP");
    private static readonly CandleSeries BtcSeries = CandleSeries.Parse("bx-candle:v2/BINANCE/BTCUSDT-PERP/hour/4/last/provider");
    private static readonly CandleSeries EthSeries = CandleSeries.Parse("bx-candle:v2/BINANCE/ETHUSDT-PERP/hour/4/last/provider");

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
    public void UpdateEma_converges_monotonically_in_pure_decimal()
    {
        decimal? ema = null;
        for (int i = 0; i < 10; i++)
        {
            ema = FundingCarryMath.UpdateEma(ema, 0.0002m, 15);
        }

        Assert.Equal(0.0002m, ema);

        decimal next = FundingCarryMath.UpdateEma(ema, 0.0010m, 15);
        Assert.Equal(0.0003m, next);
    }

    [Fact]
    public void DecimalSqrt_and_FundingZScore_match_analytical_values()
    {
        Assert.Equal(0m, FundingCarryMath.ComputeDecimalSqrt(0m));
        Assert.Equal(0m, FundingCarryMath.ComputeDecimalSqrt(-5m));
        Assert.True(Math.Abs(FundingCarryMath.ComputeDecimalSqrt(4m) - 2m) < 1e-12m);
        Assert.True(Math.Abs(FundingCarryMath.ComputeDecimalSqrt(0.000004m) - 0.002m) < 1e-12m);

        decimal[] rates = [0.0001m, 0.0001m, 0.0001m, 0.0003m, 0.0003m, 0.0003m];
        decimal z = FundingCarryMath.ComputeFundingZScore(rates, 0.0004m);
        Assert.True(Math.Abs(z - 2m) < 1e-9m);
    }

    [Fact]
    public void FundingZScore_returns_zero_on_insufficient_or_flat_history()
    {
        Assert.Equal(0m, FundingCarryMath.ComputeFundingZScore([0.0001m, 0.0002m], 0.0005m));
        Assert.Equal(0m, FundingCarryMath.ComputeFundingZScore([0.0001m, 0.0001m, 0.0001m, 0.0001m, 0.0001m, 0.0001m], 0.0005m));
    }

    [Fact]
    public void ComputeMacroBreadth_reports_exact_bull_bear_and_mixed_fractions()
    {
        FundingAssetSnapshot bull = new(BtcPerp, true, 0, false, 110m, 105m, 100m, 2m, 0.0001m, 0m, 20);
        FundingAssetSnapshot bear = new(EthPerp, true, 0, false, 90m, 95m, 100m, 2m, 0.0001m, 0m, 20);
        FundingAssetSnapshot flat = new(SolPerp, true, 0, false, 102m, 98m, 100m, 2m, 0.0001m, 0m, 20);
        FundingAssetSnapshot unready = new(BnbPerp, false, 0, false, 100m, 100m, 100m, 2m, 0.0001m, 0m, 20);

        MacroBreadthResult res = FundingCarryMath.ComputeMacroBreadth([bull, bear, flat, unready]);
        Assert.Equal(3, res.ReadyCount);
        Assert.Equal(1m / 3m, res.BullBreadth);
        Assert.Equal(1m / 3m, res.BearBreadth);
    }

    [Fact]
    public void CoreSleeve_produces_exact_dollar_neutral_Asness_linear_rank_weights()
    {
        FundingAssetSnapshot bnb = new(BnbPerp, true, 0, false, 400m, 405m, 390m, 8m, -0.00020m, -1.5m, 30);
        FundingAssetSnapshot sol = new(SolPerp, true, 0, false, 100m, 102m, 95m, 3m, 0.00002m, 0m, 30);
        FundingAssetSnapshot btc = new(BtcPerp, true, 0, false, 50000m, 49000m, 51000m, 800m, 0.00010m, 0.5m, 30);
        FundingAssetSnapshot eth = new(EthPerp, true, 0, false, 3000m, 2900m, 3100m, 60m, 0.00025m, 1.8m, 30);

        var w = FundingCarryMath.ComputeTargetSignedWeights(
            [btc, eth, sol, bnb],
            minFundingSamples: 10,
            minFundingSpreadRate: 0.00001m,
            rankHysteresisRate: 0m,
            coreGrossExposure: 1.00m,
            overlayGrossExposure: 0.40m,
            overlayTopLegs: 2,
            bullBreadthThreshold: 1.00m,
            bearBreadthThreshold: 1.00m,
            maxLongFundingRate: 0.00030m,
            maxShortNegativeFundingRate: 0.00002m,
            maxSingleAssetWeight: 0.65m,
            maxGrossExposure: 1.50m,
            exposureScale: 1.00m);

        Assert.Equal(0.375m, w[BnbPerp]);
        Assert.Equal(0.125m, w[SolPerp]);
        Assert.Equal(-0.125m, w[BtcPerp]);
        Assert.Equal(-0.375m, w[EthPerp]);
        Assert.Equal(0m, w.Values.Sum());
    }

    [Fact]
    public void CoreSleeve_stays_flat_when_funding_dispersion_is_below_minimum_spread()
    {
        FundingAssetSnapshot a = new(BtcPerp, true, 0, false, 50000m, 49000m, 50000m, 800m, 0.000100m, 0m, 30);
        FundingAssetSnapshot b = new(EthPerp, true, 0, false, 3000m, 3050m, 3000m, 60m, 0.000105m, 0m, 30);

        var w = FundingCarryMath.ComputeTargetSignedWeights(
            [a, b], 10, minFundingSpreadRate: 0.00002m, 0m, 1.0m, 0m, 2, 1.0m, 1.0m, 0.0003m, 0.00002m, 0.65m, 1.5m, 1.0m);

        Assert.Equal(0m, w[BtcPerp]);
        Assert.Equal(0m, w[EthPerp]);
    }

    [Fact]
    public void RankHysteresis_prevents_flip_on_negligible_funding_ties()
    {
        FundingAssetSnapshot btc = new(BtcPerp, true, 1, false, 50000m, 50500m, 50000m, 800m, 0.000105m, 0m, 30);
        FundingAssetSnapshot eth = new(EthPerp, true, -1, false, 3000m, 2950m, 3000m, 60m, 0.000100m, 0m, 30);

        var w = FundingCarryMath.ComputeTargetSignedWeights(
            [btc, eth], 10, minFundingSpreadRate: 0.000001m, rankHysteresisRate: 0.000015m,
            1.0m, 0m, 2, 1.0m, 1.0m, 0.0003m, 0.00002m, 0.65m, 1.5m, 1.0m);

        Assert.True(w[BtcPerp] > 0m);
        Assert.True(w[EthPerp] < 0m);
    }

    [Fact]
    public void MacroBreadthOverlay_adds_net_long_in_unanimous_bull_and_net_short_in_unanimous_bear()
    {
        FundingAssetSnapshot bullA = new(BnbPerp, true, 0, false, 420m, 410m, 390m, 8m, -0.00010m, -1m, 30);
        FundingAssetSnapshot bullB = new(BtcPerp, true, 0, false, 55000m, 53000m, 50000m, 800m, 0.00010m, 0.5m, 30);

        var bullW = FundingCarryMath.ComputeTargetSignedWeights(
            [bullA, bullB], 10, 0.00001m, 0m, 1.0m, 0.40m, 1, 1.0m, 1.0m, 0.00030m, 0.00002m, 0.90m, 1.60m, 1.0m);
        Assert.Equal(0.40m, bullW.Values.Sum());

        FundingAssetSnapshot bearA = new(BnbPerp, true, 0, false, 360m, 370m, 390m, 8m, 0.00005m, 0m, 30);
        FundingAssetSnapshot bearB = new(BtcPerp, true, 0, false, 45000m, 47000m, 50000m, 800m, 0.00015m, 1m, 30);

        var bearW = FundingCarryMath.ComputeTargetSignedWeights(
            [bearA, bearB], 10, 0.00001m, 0m, 1.0m, 0.40m, 1, 1.0m, 1.0m, 0.00030m, 0.00002m, 0.90m, 1.60m, 1.0m);
        Assert.Equal(-0.40m, bearW.Values.Sum());
    }

    [Fact]
    public void MacroBreadthOverlay_respects_funding_crowding_and_squeeze_gates()
    {
        FundingAssetSnapshot bearA = new(BnbPerp, true, 0, false, 360m, 370m, 390m, 8m, -0.00025m, -2m, 30);
        FundingAssetSnapshot bearB = new(BtcPerp, true, 0, false, 45000m, 47000m, 50000m, 800m, -0.00015m, -1m, 30);

        var w = FundingCarryMath.ComputeTargetSignedWeights(
            [bearA, bearB], 10, 0.00001m, 0m, 1.0m, 0.40m, 2, 1.0m, 1.0m, 0.00030m, 0.00002m, 0.90m, 1.60m, 1.0m);
        Assert.Equal(0m, w.Values.Sum());
    }

    [Fact]
    public void ComputeTargetSignedWeights_enforces_single_asset_and_gross_exposure_caps()
    {
        FundingAssetSnapshot a = new(BnbPerp, true, 0, false, 420m, 410m, 390m, 8m, -0.00020m, -1m, 30);
        FundingAssetSnapshot b = new(BtcPerp, true, 0, false, 55000m, 53000m, 50000m, 800m, 0.00020m, 1m, 30);

        var w = FundingCarryMath.ComputeTargetSignedWeights(
            [a, b], 10, 0.00001m, 0m,
            coreGrossExposure: 1.20m, overlayGrossExposure: 0.80m, overlayTopLegs: 1,
            bullBreadthThreshold: 1.00m, bearBreadthThreshold: 1.00m,
            maxLongFundingRate: 0.00030m, maxShortNegativeFundingRate: 0.00002m,
            maxSingleAssetWeight: 0.65m, maxGrossExposure: 1.10m, exposureScale: 1.0m);

        Assert.True(Math.Abs(w[BnbPerp]) <= 0.650000001m);
        Assert.True(Math.Abs(w[BtcPerp]) <= 0.650000001m);
        Assert.True(Math.Abs(w[BnbPerp]) + Math.Abs(w[BtcPerp]) <= 1.100000001m);
    }

    [Fact]
    public void ComputeTargetSignedWeights_scales_down_proportionally_under_drawdown_brake()
    {
        FundingAssetSnapshot a = new(BnbPerp, true, 0, false, 400m, 405m, 390m, 8m, -0.00010m, -1m, 30);
        FundingAssetSnapshot b = new(BtcPerp, true, 0, false, 50000m, 49000m, 51000m, 800m, 0.00015m, 1m, 30);

        var full = FundingCarryMath.ComputeTargetSignedWeights([a, b], 10, 0.00001m, 0m, 1.0m, 0.4m, 2, 1.0m, 1.0m, 0.0003m, 0.00002m, 0.65m, 1.5m, 1.0m);
        var half = FundingCarryMath.ComputeTargetSignedWeights([a, b], 10, 0.00001m, 0m, 1.0m, 0.4m, 2, 1.0m, 1.0m, 0.0003m, 0.00002m, 0.65m, 1.5m, 0.5m);

        Assert.Equal(full[BnbPerp] * 0.5m, half[BnbPerp]);
        Assert.Equal(full[BtcPerp] * 0.5m, half[BtcPerp]);
    }

    [Fact]
    public void ComputeTargetSignedWeights_excludes_assets_in_cooldown_or_unready()
    {
        FundingAssetSnapshot a = new(BnbPerp, true, 0, true, 400m, 405m, 390m, 8m, -0.00010m, -1m, 30);
        FundingAssetSnapshot b = new(BtcPerp, true, 0, false, 50000m, 49000m, 51000m, 800m, 0.00015m, 1m, 30);

        var w = FundingCarryMath.ComputeTargetSignedWeights([a, b], 10, 0.00001m, 0m, 1.0m, 0.4m, 2, 1.0m, 1.0m, 0.0003m, 0.00002m, 0.65m, 1.5m, 1.0m);
        Assert.Equal(0m, w[BnbPerp]);
        Assert.Equal(0m, w[BtcPerp]);
    }

    [Fact]
    public void DrawdownBrake_enforces_linear_taper_and_latch_hysteresis()
    {
        var ok = FundingCarryMath.EvaluateDrawdownBrake(100_000m, 100_000m, false, 0.10m, 0.20m, 0.06m, 0.50m);
        Assert.Equal(1m, ok.ExposureScale);
        Assert.False(ok.DefensiveMode);

        var mid = FundingCarryMath.EvaluateDrawdownBrake(85_000m, 100_000m, false, 0.10m, 0.20m, 0.06m, 0.50m);
        Assert.Equal(0.75m, mid.ExposureScale);
        Assert.False(mid.DefensiveMode);

        var hard = FundingCarryMath.EvaluateDrawdownBrake(78_000m, 100_000m, false, 0.10m, 0.20m, 0.06m, 0.50m);
        Assert.Equal(0.50m, hard.ExposureScale);
        Assert.True(hard.DefensiveMode);

        var still = FundingCarryMath.EvaluateDrawdownBrake(92_000m, 100_000m, true, 0.10m, 0.20m, 0.06m, 0.50m);
        Assert.Equal(0.50m, still.ExposureScale);
        Assert.True(still.DefensiveMode);

        var rel = FundingCarryMath.EvaluateDrawdownBrake(95_000m, 100_000m, true, 0.10m, 0.20m, 0.06m, 0.50m);
        Assert.Equal(1m, rel.ExposureScale);
        Assert.False(rel.DefensiveMode);
    }

    [Fact]
    public void Bidirectional_stop_ratchets_monotonically_and_guards_nonpositive_long_stop()
    {
        decimal l1 = FundingCarryMath.ComputeRatchetedStop(true, null, 100m, 2m, 4m);
        Assert.Equal(92m, l1);
        Assert.Equal(97m, FundingCarryMath.ComputeRatchetedStop(true, l1, 105m, 2m, 4m));
        Assert.Equal(97m, FundingCarryMath.ComputeRatchetedStop(true, 97m, 101m, 2m, 4m));
        Assert.Equal(0m, FundingCarryMath.ComputeRatchetedStop(true, null, 10m, 5m, 4m));

        decimal s1 = FundingCarryMath.ComputeRatchetedStop(false, null, 100m, 2m, 4m);
        Assert.Equal(108m, s1);
        Assert.Equal(103m, FundingCarryMath.ComputeRatchetedStop(false, s1, 95m, 2m, 4m));
        Assert.Equal(103m, FundingCarryMath.ComputeRatchetedStop(false, 103m, 99m, 2m, 4m));
    }

    [Fact]
    public void ShouldRebalance_fires_on_flat_transitions_direction_flips_and_deadband_breaches()
    {
        Assert.True(FundingCarryMath.ShouldRebalance(0m, 0.05m, 0.10m));
        Assert.True(FundingCarryMath.ShouldRebalance(0.05m, 0m, 0.10m));
        Assert.True(FundingCarryMath.ShouldRebalance(0.05m, -0.05m, 0.10m));
        Assert.False(FundingCarryMath.ShouldRebalance(0.25m, 0.30m, 0.10m));
        Assert.True(FundingCarryMath.ShouldRebalance(0.25m, 0.40m, 0.10m));
        Assert.False(FundingCarryMath.ShouldRebalance(0m, 0m, 0.10m));
    }

    [Fact]
    public void Constructor_rejects_invalid_configuration_parameters()
    {
        Assert.Throws<ArgumentException>(() => new FundingCarryRegimeStrategy(new FundingCarryRegimeConfig
        {
            Venue = Binance,
            Assets = [new PerpLegConfig { MarketKey = BtcPerp, CandleSeries = BtcSeries }],
        }));

        Assert.Throws<ArgumentOutOfRangeException>(() => new FundingCarryRegimeStrategy(new FundingCarryRegimeConfig
        {
            Venue = Binance,
            Assets =
            [
                new PerpLegConfig { MarketKey = BtcPerp, CandleSeries = BtcSeries },
                new PerpLegConfig { MarketKey = EthPerp, CandleSeries = EthSeries },
            ],
            FastEmaPeriod = 50,
            SlowEmaPeriod = 20,
        }));

        Assert.Throws<ArgumentOutOfRangeException>(() => new FundingCarryRegimeStrategy(new FundingCarryRegimeConfig
        {
            Venue = Binance,
            Assets =
            [
                new PerpLegConfig { MarketKey = BtcPerp, CandleSeries = BtcSeries },
                new PerpLegConfig { MarketKey = EthPerp, CandleSeries = EthSeries },
            ],
            RebalanceIntervalBars = 0,
        }));

        Assert.Throws<ArgumentOutOfRangeException>(() => new FundingCarryRegimeStrategy(new FundingCarryRegimeConfig
        {
            Venue = Binance,
            Assets =
            [
                new PerpLegConfig { MarketKey = BtcPerp, CandleSeries = BtcSeries },
                new PerpLegConfig { MarketKey = EthPerp, CandleSeries = EthSeries },
            ],
            SoftDrawdownLimit = 0.15m,
            HardDrawdownLimit = 0.10m,
        }));
    }

    [Fact]
    public void Plugin_registers_expected_id_and_version()
    {
        FundingCarryRegimePlugin plugin = new();
        Assert.Equal("newgodev.funding-carry-regime", plugin.Id);
        Assert.Equal("1.0.0", plugin.Version);
    }

    [Fact]
    public void Backtest_receives_funding_earns_positive_net_carry_and_is_deterministic()
    {
        BacktestResult run1 = RunSyntheticBacktest(out FundingCarryRegimeStrategy strat1);
        BacktestResult run2 = RunSyntheticBacktest(out FundingCarryRegimeStrategy strat2);

        Assert.True(strat1.TotalFundingUpdatesObserved >= 100);
        Assert.True(run1.TotalOrders > 0);
        Assert.True(run1.Funding.Count > 0);
        Assert.Empty(run1.Liquidations);
        Assert.Empty(run1.FaultedStrategies);

        decimal netFunding = run1.Funding.Sum(f => f.Amount);
        Assert.True(netFunding > 0m, $"Expected positive net funding carry, observed {netFunding}.");

        Assert.Contains(run1.Positions, p => p.EntrySide == PositionSide.Long);
        Assert.Contains(run1.Positions, p => p.EntrySide == PositionSide.Short);

        Assert.Equal(run1.TotalOrders, run2.TotalOrders);
        Assert.Equal(run1.TotalPositions, run2.TotalPositions);
        Assert.Equal(run1.Funding.Count, run2.Funding.Count);
        Assert.Equal(run1.Currencies[0].EndingBalance, run2.Currencies[0].EndingBalance);
        Assert.Equal(strat1.HighWaterMark, strat2.HighWaterMark);
        Assert.Equal(strat1.FundingEmaOf(BtcPerp), strat2.FundingEmaOf(BtcPerp));
        Assert.Equal(strat1.FundingEmaOf(EthPerp), strat2.FundingEmaOf(EthPerp));
    }

    [Fact]
    public void Backtest_respects_stop_atr_protection_when_enabled_without_faults()
    {
        FundingCarryRegimeConfig cfg = BuildTestConfig() with { StopAtrMultiple = 3.0m };
        CryptoPerpetual btc = MakePerp(BtcPerp, "BTCUSDT");
        CryptoPerpetual eth = MakePerp(EthPerp, "ETHUSDT");

        BacktestEngine engine = new(new BacktestEngineConfig { RunId = "synth-stop-check" });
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
        decimal btcPx = 40_000m, ethPx = 3_000m;
        for (int i = 1; i <= 80; i++)
        {
            UnixNanos ts = new(startNs + (i * fourHoursNs));
            decimal btcNext = i == 50 ? btcPx * 0.85m : btcPx * 1.001m;
            decimal ethNext = ethPx * 1.001m;
            data.Add(new Bar(BtcSeries, btc.MakePrice(btcPx), btc.MakePrice(Math.Max(btcPx, btcNext) * 1.003m),
                btc.MakePrice(Math.Min(btcPx, btcNext) * 0.997m), btc.MakePrice(btcNext), btc.MakeQuantity(50m), ts, ts));
            data.Add(new Bar(EthSeries, eth.MakePrice(ethPx), eth.MakePrice(Math.Max(ethPx, ethNext) * 1.003m),
                eth.MakePrice(Math.Min(ethPx, ethNext) * 0.997m), eth.MakePrice(ethNext), eth.MakeQuantity(500m), ts, ts));
            if (i % 2 == 0)
            {
                data.Add(new FundingRateUpdate(BtcPerp, -0.00020m, null, ts, ts));
                data.Add(new FundingRateUpdate(EthPerp, 0.00030m, null, ts, ts));
            }
            btcPx = btcNext;
            ethPx = ethNext;
        }

        engine.AddData(data);
        engine.AddStrategy(new FundingCarryRegimeStrategy(cfg));
        engine.Run();
        BacktestResult result = engine.GetResult();
        Assert.Empty(result.FaultedStrategies);
        Assert.Empty(result.Liquidations);
        Assert.Contains(result.Orders, o => o.Type == OrderType.StopMarket);
    }

    [Fact]
    public void Checkpoint_Save_and_Load_roundtrip_preserves_funding_and_risk_state()
    {
        _ = RunSyntheticBacktest(out FundingCarryRegimeStrategy source);
        IDictionary<string, byte[]> saved = ((IStatefulStrategyAccessor)new Accessor(source)).Save();

        FundingCarryRegimeStrategy restored = new(BuildTestConfig());
        ((IStatefulStrategyAccessor)new Accessor(restored)).Load(saved);

        Assert.Equal(source.HighWaterMark, restored.HighWaterMark);
        Assert.Equal(source.DrawdownBrakeLatched, restored.DrawdownBrakeLatched);
        Assert.Equal(source.BarStepsElapsed, restored.BarStepsElapsed);
        Assert.Equal(source.TotalFundingUpdatesObserved, restored.TotalFundingUpdatesObserved);
        Assert.Equal(source.FundingEmaOf(BtcPerp), restored.FundingEmaOf(BtcPerp));
        Assert.Equal(source.FundingEmaOf(EthPerp), restored.FundingEmaOf(EthPerp));
    }

    private interface IStatefulStrategyAccessor
    {
        IDictionary<string, byte[]> Save();
        void Load(IDictionary<string, byte[]> state);
    }

    private sealed class Accessor(FundingCarryRegimeStrategy s) : IStatefulStrategyAccessor
    {
        public IDictionary<string, byte[]> Save() =>
            (IDictionary<string, byte[]>)typeof(FundingCarryRegimeStrategy)
                .GetMethod("OnSave", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(s, null)!;

        public void Load(IDictionary<string, byte[]> state) =>
            typeof(FundingCarryRegimeStrategy)
                .GetMethod("OnLoad", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(s, [state]);
    }

    private static FundingCarryRegimeConfig BuildTestConfig() => new()
    {
        StrategyId = new StrategyId("FundingCarryTest-001"),
        Venue = Binance,
        Assets =
        [
            new PerpLegConfig { MarketKey = BtcPerp, CandleSeries = BtcSeries },
            new PerpLegConfig { MarketKey = EthPerp, CandleSeries = EthSeries },
        ],
        FastEmaPeriod = 5,
        SlowEmaPeriod = 15,
        AtrPeriod = 5,
        FundingEmaPeriod = 5,
        FundingHistoryWindow = 12,
        MinFundingSamples = 5,
        MinFundingSpreadRate = 0.00001m,
        RankHysteresisRate = 0.00001m,
        CoreGrossExposure = 1.00m,
        OverlayGrossExposure = 0.20m,
        OverlayTopLegs = 1,
        RebalanceIntervalBars = 4,
        StopAtrMultiple = 12.0m,
    };

    private static BacktestResult RunSyntheticBacktest(out FundingCarryRegimeStrategy strategy)
    {
        CryptoPerpetual btc = MakePerp(BtcPerp, "BTCUSDT");
        CryptoPerpetual eth = MakePerp(EthPerp, "ETHUSDT");

        BacktestEngine engine = new(new BacktestEngineConfig { RunId = "synth-funding-carry" });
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

        decimal btcPx = 40_000m;
        decimal ethPx = 3_000m;
        for (int i = 1; i <= 120; i++)
        {
            UnixNanos ts = new(startNs + (i * fourHoursNs));
            decimal btcNext = i <= 60 ? btcPx * 1.002m : btcPx * 0.999m;
            decimal ethNext = i <= 60 ? ethPx * 0.999m : ethPx * 1.002m;

            data.Add(new Bar(BtcSeries, btc.MakePrice(btcPx), btc.MakePrice(Math.Max(btcPx, btcNext) * 1.003m),
                btc.MakePrice(Math.Min(btcPx, btcNext) * 0.997m), btc.MakePrice(btcNext), btc.MakeQuantity(50m), ts, ts));
            data.Add(new Bar(EthSeries, eth.MakePrice(ethPx), eth.MakePrice(Math.Max(ethPx, ethNext) * 1.003m),
                eth.MakePrice(Math.Min(ethPx, ethNext) * 0.997m), eth.MakePrice(ethNext), eth.MakeQuantity(500m), ts, ts));

            if (i % 2 == 0)
            {
                decimal btcRate = i <= 60 ? -0.00020m : 0.00030m;
                decimal ethRate = i <= 60 ? 0.00030m : -0.00020m;
                data.Add(new FundingRateUpdate(BtcPerp, btcRate, null, ts, ts));
                data.Add(new FundingRateUpdate(EthPerp, ethRate, null, ts, ts));
            }

            btcPx = btcNext;
            ethPx = ethNext;
        }

        engine.AddData(data);
        strategy = new FundingCarryRegimeStrategy(BuildTestConfig());
        engine.AddStrategy(strategy);
        engine.Run();
        return engine.GetResult();
    }
}
