using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Microsoft.Extensions.Logging.Abstractions;
using Newgodev.Strategies.TrendQualityVolParity;
using Xunit;

namespace TrendQualityVolParity.Tests;

public sealed class TrendQualityVolParityTests
{
    private static readonly Venue Sim = new("SIM");
    private static readonly MarketKey BtcKey = new(new Symbol("BTCUSDT"), Sim);
    private static readonly MarketKey EthKey = new(new Symbol("ETHUSDT"), Sim);
    private static readonly MarketKey SolKey = new(new Symbol("SOLUSDT"), Sim);

    private static CurrencyPair MakeSpot(string symbol, string baseCode, byte pricePrecision, byte sizePrecision, decimal priceTick, decimal sizeStep) =>
        new(new InstrumentSpec
        {
            Id = new MarketKey(new Symbol(symbol), Sim),
            AssetClass = AssetClass.Crypto,
            InstrumentClass = InstrumentClass.Spot,
            QuoteCurrency = Currencies.USDT,
            BaseCurrency = Currency.FromCode(baseCode),
            PricePrecision = pricePrecision,
            SizePrecision = sizePrecision,
            PriceIncrement = new Price(priceTick, pricePrecision),
            SizeIncrement = new Quantity(sizeStep, sizePrecision),
            MinQuantity = new Quantity(sizeStep, sizePrecision),
            MakerFee = 0.001m,
            TakerFee = 0.001m,
        });

    private static List<Bar> BuildSyntheticBars(Instrument instrument, CandleSeries series, IReadOnlyList<decimal> closes, decimal spreadRatio = 0.01m)
    {
        List<Bar> bars = new(closes.Count);
        UnixNanos ts = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));
        long interval = series.Spec.IntervalNanos;
        decimal prev = closes[0];
        foreach (decimal close in closes)
        {
            decimal open = prev;
            decimal high = Math.Max(open, close) * (1m + spreadRatio);
            decimal low = Math.Min(open, close) * (1m - spreadRatio);
            ts = ts.AddNanos(interval);
            bars.Add(new Bar(
                series,
                instrument.MakePrice(open),
                instrument.MakePrice(high),
                instrument.MakePrice(low),
                instrument.MakePrice(close),
                instrument.MakeQuantity(10m),
                ts,
                ts));
            prev = close;
        }

        return bars;
    }

    [Fact]
    public void EfficiencyRatio_MonotonicTrend_ReturnsOne()
    {
        decimal er = PortfolioMath.ComputeEfficiencyRatio([100m, 102m, 105m, 110m, 118m]);
        Assert.Equal(1m, er);
    }

    [Fact]
    public void EfficiencyRatio_SymmetricOscillation_ReturnsZero()
    {
        decimal er = PortfolioMath.ComputeEfficiencyRatio([100m, 105m, 100m, 105m, 100m]);
        Assert.Equal(0m, er);
    }

    [Fact]
    public void EfficiencyRatio_FlatOrShortSeries_ReturnsZero()
    {
        Assert.Equal(0m, PortfolioMath.ComputeEfficiencyRatio([100m]));
        Assert.Equal(0m, PortfolioMath.ComputeEfficiencyRatio([100m, 100m, 100m]));
    }

    [Fact]
    public void TargetWeights_InverseVolatilityParity_AllocatesStrictlyMoreToLowerVolatilityAsset()
    {
        AssetSignalSnapshot lowVol = new(BtcKey, true, false, false, 100m, 105m, 95m, 1m, 0.50m, 0.10m);
        AssetSignalSnapshot highVol = new(EthKey, true, false, false, 100m, 105m, 95m, 3m, 0.50m, 0.10m);

        Dictionary<MarketKey, decimal> weights = PortfolioMath.ComputeTargetWeights(
            [lowVol, highVol],
            maxPositions: 2,
            minEntryEfficiency: 0.25m,
            targetBarVolatility: 0.05m,
            maxSingleAssetWeight: 0.80m,
            maxGrossExposure: 0.80m,
            drawdownScale: 1m);

        Assert.True(weights[BtcKey] > weights[EthKey]);
        Assert.Equal(3m, Math.Round(weights[BtcKey] / weights[EthKey], 6));
    }

    [Fact]
    public void TargetWeights_TopKSelection_RanksByEfficiencyAdjustedMomentum()
    {
        AssetSignalSnapshot a = new(BtcKey, true, false, false, 100m, 110m, 100m, 2m, 0.60m, 0.12m); // score = 3.6
        AssetSignalSnapshot b = new(EthKey, true, false, false, 100m, 110m, 100m, 2m, 0.30m, 0.06m); // score = 0.9
        AssetSignalSnapshot c = new(SolKey, true, false, false, 100m, 110m, 100m, 2m, 0.80m, 0.20m); // score = 8.0

        Dictionary<MarketKey, decimal> weights = PortfolioMath.ComputeTargetWeights(
            [a, b, c],
            maxPositions: 2,
            minEntryEfficiency: 0.25m,
            targetBarVolatility: 0.02m,
            maxSingleAssetWeight: 0.45m,
            maxGrossExposure: 0.85m,
            drawdownScale: 1m);

        Assert.True(weights[SolKey] > 0m);
        Assert.True(weights[BtcKey] > 0m);
        Assert.Equal(0m, weights[EthKey]);
    }

    [Fact]
    public void TargetWeights_EnforcesSingleAssetAndGrossExposureCaps()
    {
        AssetSignalSnapshot a = new(BtcKey, true, false, false, 100m, 110m, 100m, 0.5m, 0.90m, 0.20m);
        AssetSignalSnapshot b = new(EthKey, true, false, false, 100m, 110m, 100m, 0.5m, 0.80m, 0.15m);

        Dictionary<MarketKey, decimal> weights = PortfolioMath.ComputeTargetWeights(
            [a, b],
            maxPositions: 2,
            minEntryEfficiency: 0.25m,
            targetBarVolatility: 0.50m,
            maxSingleAssetWeight: 0.40m,
            maxGrossExposure: 0.70m,
            drawdownScale: 1m);

        Assert.True(weights[BtcKey] <= 0.40m);
        Assert.True(weights[EthKey] <= 0.40m);
        Assert.True(weights.Values.Sum() <= 0.70m + 1e-12m);
    }

    [Fact]
    public void TargetWeights_RejectsFreshEntriesFailingGates_WhileRetainingIncumbentTrendHolders()
    {
        AssetSignalSnapshot belowTrend = new(BtcKey, true, true, false, 100m, 95m, 100m, 2m, 0.80m, 0.10m);
        AssetSignalSnapshot choppyFresh = new(EthKey, true, false, false, 100m, 110m, 100m, 2m, 0.10m, 0.10m);
        AssetSignalSnapshot choppyIncumbent = new(SolKey, true, true, false, 100m, 110m, 100m, 2m, 0.10m, 0.01m);

        Dictionary<MarketKey, decimal> weights = PortfolioMath.ComputeTargetWeights(
            [belowTrend, choppyFresh, choppyIncumbent],
            maxPositions: 2,
            minEntryEfficiency: 0.25m,
            targetBarVolatility: 0.02m,
            maxSingleAssetWeight: 0.45m,
            maxGrossExposure: 0.85m,
            drawdownScale: 1m);

        Assert.Equal(0m, weights[BtcKey]);
        Assert.Equal(0m, weights[EthKey]);
        Assert.True(weights[SolKey] > 0m);
    }

    [Fact]
    public void DrawdownBrake_ThrottlesLinearlyToDefensiveFloorAndRecoversWithHysteresis()
    {
        DrawdownBrakeResult normal = PortfolioMath.EvaluateDrawdownBrake(100_000m, 100_000m, false, 0.08m, 0.15m, 0.05m, 0.25m);
        Assert.Equal(1m, normal.ExposureScale);
        Assert.False(normal.DefensiveMode);

        // Midpoint between 8% and 15% (11.5% drawdown): halfway between 1.00 and 0.25 => 0.625.
        DrawdownBrakeResult mid = PortfolioMath.EvaluateDrawdownBrake(88_500m, 100_000m, false, 0.08m, 0.15m, 0.05m, 0.25m);
        Assert.False(mid.DefensiveMode);
        Assert.Equal(0.625m, mid.ExposureScale);

        DrawdownBrakeResult tripped = PortfolioMath.EvaluateDrawdownBrake(84_000m, 100_000m, false, 0.08m, 0.15m, 0.05m, 0.25m);
        Assert.True(tripped.DefensiveMode);
        Assert.Equal(0.25m, tripped.ExposureScale);

        // Partial bounce to 7% drawdown stays in defensive mode until <= 5% recovery threshold.
        DrawdownBrakeResult stillDefensive = PortfolioMath.EvaluateDrawdownBrake(93_000m, 100_000m, true, 0.08m, 0.15m, 0.05m, 0.25m);
        Assert.True(stillDefensive.DefensiveMode);
        Assert.Equal(0.25m, stillDefensive.ExposureScale);

        DrawdownBrakeResult recovered = PortfolioMath.EvaluateDrawdownBrake(95_500m, 100_000m, true, 0.08m, 0.15m, 0.05m, 0.25m);
        Assert.False(recovered.DefensiveMode);
        Assert.Equal(1m, recovered.ExposureScale);
    }

    [Fact]
    public void RebalanceDeadband_SuppressesSmallDriftButAlwaysAllowsEntryAndExit()
    {
        Assert.False(PortfolioMath.ShouldRebalance(0.30m, 0.34m, 0.08m));
        Assert.True(PortfolioMath.ShouldRebalance(0.30m, 0.39m, 0.08m));
        Assert.True(PortfolioMath.ShouldRebalance(0m, 0.03m, 0.08m));
        Assert.True(PortfolioMath.ShouldRebalance(0.03m, 0m, 0.08m));
    }

    [Fact]
    public void ChandelierStop_RatchetsStrictlyUpwardAndNeverLoosens()
    {
        decimal stop1 = PortfolioMath.ComputeRatchetedLongStop(null, 100m, 2m, 3m);
        Assert.Equal(94m, stop1);

        decimal stop2 = PortfolioMath.ComputeRatchetedLongStop(stop1, 106m, 2m, 3m);
        Assert.Equal(100m, stop2);

        decimal stop3 = PortfolioMath.ComputeRatchetedLongStop(stop2, 102m, 2m, 3m);
        Assert.Equal(100m, stop3);
    }

    [Fact]
    public void StateCheckpoint_OnSaveAndOnLoad_RoundTripsPersistedStrategyState()
    {
        CurrencyPair btc = MakeSpot("BTCUSDT", "BTC", 2, 6, 0.01m, 0.000001m);
        CandleSeries btcSeries = new(btc.Id, new SamplingRule(4, SamplingMethod.Hour, PriceType.Last));
        TrendQualityVolParityConfig cfg = new()
        {
            StrategyId = new StrategyId("CheckpointTest-001"),
            Venue = Sim,
            Assets = [new AssetLegConfig { MarketKey = btc.Id, CandleSeries = btcSeries }],
            FastEmaPeriod = 5,
            SlowEmaPeriod = 15,
            AtrPeriod = 5,
            EfficiencyWindow = 6,
            MomentumWindow = 10,
            MinEfficiency = 0.25m,
            MaxPositions = 1,
        };

        List<decimal> closes = Enumerable.Range(0, 60).Select(i => 10_000m + (i * 120m)).ToList();
        using BacktestEngine engine = new(new BacktestEngineConfig(), NullLoggerFactory.Instance);
        engine.AddInstrument(btc);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(100_000m, Currencies.USDT)],
            BarExecution = BarExecutionMode.OhlcPath,
        });
        engine.AddData(BuildSyntheticBars(btc, btcSeries, closes).Cast<IData>());

        TrendQualityVolParityStrategy original = new(cfg);
        engine.AddStrategy(original);
        engine.Run();

        IDictionary<string, byte[]> saved = original.Save();
        Assert.NotEmpty(saved);
        Assert.True(original.HighWaterMark > 100_000m);

        TrendQualityVolParityStrategy restored = new(cfg);
        using BacktestEngine restoreEngine = new(new BacktestEngineConfig(), NullLoggerFactory.Instance);
        restoreEngine.AddInstrument(btc);
        restoreEngine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(100_000m, Currencies.USDT)],
        });
        restoreEngine.AddStrategy(restored);
        restoreEngine.Cache.SaveRuntimeModuleState(restored.RuntimeModuleId, saved);
        restored.Load();

        Assert.Equal(original.HighWaterMark, restored.HighWaterMark);
        Assert.Equal(original.DrawdownBrakeLatched, restored.DrawdownBrakeLatched);
    }

    [Fact]
    public void BacktestIntegration_MultiAssetTrendThenReversal_ExecutesEntriesTrailingStopsAndExits()
    {
        CurrencyPair btc = MakeSpot("BTCUSDT", "BTC", 2, 6, 0.01m, 0.000001m);
        CurrencyPair eth = MakeSpot("ETHUSDT", "ETH", 2, 5, 0.01m, 0.00001m);
        CandleSeries btcSeries = new(btc.Id, new SamplingRule(4, SamplingMethod.Hour, PriceType.Last));
        CandleSeries ethSeries = new(eth.Id, new SamplingRule(4, SamplingMethod.Hour, PriceType.Last));

        List<decimal> btcCloses = new();
        List<decimal> ethCloses = new();
        for (int i = 0; i < 120; i++)
        {
            decimal btcPx = i < 70 ? 20_000m + (i * 250m) : 37_250m - ((i - 69) * 350m);
            decimal ethPx = i < 60 ? 2_000m + ((i % 2 == 0 ? 15m : -15m)) : 2_000m + ((i - 60) * 30m);
            btcCloses.Add(btcPx);
            ethCloses.Add(ethPx);
        }

        BacktestResult result = RunTwoAssetBacktest(btc, eth, btcSeries, ethSeries, btcCloses, ethCloses);
        Assert.Equal(240, result.Iterations);
        Assert.True(result.TotalOrders >= 4);
        Assert.True(result.Fills.Count >= 2);
        Assert.Empty(result.FaultedStrategies);
    }

    [Fact]
    public void BacktestIntegration_TwoConsecutiveRuns_ProduceBitIdenticalOrdersFillsAndBalances()
    {
        CurrencyPair btc = MakeSpot("BTCUSDT", "BTC", 2, 6, 0.01m, 0.000001m);
        CurrencyPair eth = MakeSpot("ETHUSDT", "ETH", 2, 5, 0.01m, 0.00001m);
        CandleSeries btcSeries = new(btc.Id, new SamplingRule(4, SamplingMethod.Hour, PriceType.Last));
        CandleSeries ethSeries = new(eth.Id, new SamplingRule(4, SamplingMethod.Hour, PriceType.Last));

        List<decimal> btcCloses = Enumerable.Range(0, 90).Select(i => 30_000m + (i < 55 ? i * 180m : (55 * 180m) - ((i - 55) * 210m))).ToList();
        List<decimal> ethCloses = Enumerable.Range(0, 90).Select(i => 1_800m + (i * 12m)).ToList();

        BacktestResult r1 = RunTwoAssetBacktest(btc, eth, btcSeries, ethSeries, btcCloses, ethCloses);
        BacktestResult r2 = RunTwoAssetBacktest(btc, eth, btcSeries, ethSeries, btcCloses, ethCloses);

        Assert.Equal(r1.TotalOrders, r2.TotalOrders);
        Assert.Equal(r1.Fills.Count, r2.Fills.Count);
        Assert.Equal(r1.TotalPositions, r2.TotalPositions);
        Assert.Equal(r1.Currencies[0].EndingBalance, r2.Currencies[0].EndingBalance);
        Assert.Equal(r1.Currencies[0].TotalPnl, r2.Currencies[0].TotalPnl);
    }

    [Fact]
    public void Constructor_InvalidParameterOrdering_ThrowsArgumentOutOfRange()
    {
        CandleSeries btcSeries = new(BtcKey, new SamplingRule(4, SamplingMethod.Hour, PriceType.Last));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TrendQualityVolParityStrategy(new TrendQualityVolParityConfig
        {
            Venue = Sim,
            Assets = [new AssetLegConfig { MarketKey = BtcKey, CandleSeries = btcSeries }],
            FastEmaPeriod = 50,
            SlowEmaPeriod = 20,
        }));

        Assert.Throws<ArgumentOutOfRangeException>(() => new TrendQualityVolParityStrategy(new TrendQualityVolParityConfig
        {
            Venue = Sim,
            Assets = [new AssetLegConfig { MarketKey = BtcKey, CandleSeries = btcSeries }],
            SoftDrawdownLimit = 0.10m,
            HardDrawdownLimit = 0.08m,
        }));
    }

    private static BacktestResult RunTwoAssetBacktest(
        CurrencyPair btc,
        CurrencyPair eth,
        CandleSeries btcSeries,
        CandleSeries ethSeries,
        List<decimal> btcCloses,
        List<decimal> ethCloses)
    {
        using BacktestEngine engine = new(new BacktestEngineConfig(), NullLoggerFactory.Instance);
        engine.AddInstrument(btc);
        engine.AddInstrument(eth);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(100_000m, Currencies.USDT)],
            BarExecution = BarExecutionMode.OhlcPath,
        });

        List<IData> combined = new();
        combined.AddRange(BuildSyntheticBars(btc, btcSeries, btcCloses).Cast<IData>());
        combined.AddRange(BuildSyntheticBars(eth, ethSeries, ethCloses).Cast<IData>());
        engine.AddData(combined.OrderBy(d => d.EventTime));

        engine.AddStrategy(new TrendQualityVolParityStrategy(new TrendQualityVolParityConfig
        {
            StrategyId = new StrategyId("TrendQualityVolParity-Test"),
            Venue = Sim,
            Assets =
            [
                new AssetLegConfig { MarketKey = btc.Id, CandleSeries = btcSeries },
                new AssetLegConfig { MarketKey = eth.Id, CandleSeries = ethSeries },
            ],
            FastEmaPeriod = 6,
            SlowEmaPeriod = 18,
            AtrPeriod = 6,
            EfficiencyWindow = 8,
            MomentumWindow = 12,
            MinEfficiency = 0.25m,
            MaxPositions = 2,
            TargetBarVolatility = 0.02m,
            MaxSingleAssetWeight = 0.45m,
            MaxGrossExposure = 0.85m,
            StopAtrMultiple = 2.5m,
        }));

        engine.Run();
        return engine.GetResult();
    }
}
