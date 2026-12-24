using System.Text.Json;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Keyforse.HurstParkinsonRegime;
using Xunit;

namespace Keyforse.HurstParkinsonRegime.Tests;

public sealed class HurstParkinsonRegimeTests
{
    private static readonly Venue Sim = new("SIM");
    private static readonly MarketKey BtcMarket = new(new Symbol("BTCUSDT"), Sim);
    private static readonly CandleSeries BtcSeries = new(BtcMarket, new SamplingRule(1, SamplingMethod.Minute, PriceType.Last));

    private static CurrencyPair CreateBtcSpot() => new(new InstrumentSpec
    {
        Id = BtcMarket,
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Spot,
        QuoteCurrency = Currencies.USDT,
        BaseCurrency = Currencies.BTC,
        PricePrecision = 2,
        SizePrecision = 3,
        PriceIncrement = new Price(0.01m, 2),
        SizeIncrement = new Quantity(0.001m, 3),
        MakerFee = 0.001m,
        TakerFee = 0.002m,
    });

    private static Bar MakeBar(int minuteIndex, decimal open, decimal high, decimal low, decimal close, decimal volume = 10m, long dayOffset = 0)
    {
        DateTimeOffset ts = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)
            .AddDays(dayOffset)
            .AddMinutes(minuteIndex);
        UnixNanos t = UnixNanos.FromDateTimeOffset(ts);
        return new Bar(
            BtcSeries,
            new Price(open, 2),
            new Price(high, 2),
            new Price(low, 2),
            new Price(close, 2),
            new Quantity(volume, 3),
            t,
            t);
    }

    [Fact]
    public void Config_Validate_AcceptsDefaults_AndRejectsInvalidParameters()
    {
        HurstParkinsonRegimeConfig valid = new() { MarketKey = BtcMarket, CandleSeries = BtcSeries };
        Assert.Empty(valid.Validate());

        HurstParkinsonRegimeConfig invalid = valid with
        {
            VarianceLagQ = 1,
            VarianceWindow = 5,
            ParkinsonPeriod = 1,
            RevertVrThreshold = 1.1,
            TrendVrThreshold = 0.9,
            TrendMomentumMult = double.NaN,
            RevertStretchMult = -1.0,
            MinCloseLocation = 2.0,
            RiskFraction = 0m,
            MinOrderQty = 1.0m,
            MaxOrderQty = 0.2m,
            MaxHoldBars = 0,
            MaxDailyLossFraction = 0.9m,
        };

        Assert.True(invalid.Validate().Count >= 10);
        Assert.Throws<ArgumentException>(() => new HurstParkinsonRegimeStrategy(invalid));
    }

    [Fact]
    public void Estimator_ComputesExactParkinsonVariance_AndHandlesDegenerateBars()
    {
        double expected = Math.Pow(Math.Log(104.0 / 96.0), 2) / (4.0 * Math.Log(2.0));
        double actual = HurstParkinsonEstimator.ComputeBarParkinsonVariance(104.0, 96.0);
        Assert.Equal(expected, actual, precision: 12);

        Assert.Equal(0.0, HurstParkinsonEstimator.ComputeBarParkinsonVariance(100.0, 100.0));
        Assert.Equal(0.0, HurstParkinsonEstimator.ComputeBarParkinsonVariance(95.0, 100.0));
        Assert.Equal(0.0, HurstParkinsonEstimator.ComputeBarParkinsonVariance(0.0, 100.0));
        Assert.Equal(0.0, HurstParkinsonEstimator.ComputeBarParkinsonVariance(double.NaN, 100.0));
        Assert.Equal(0.0, HurstParkinsonEstimator.ComputeBarParkinsonVariance(double.PositiveInfinity, 100.0));
    }

    [Fact]
    public void Estimator_DistinguishesPersistentTrending_FromAntiPersistentMeanReverting()
    {
        HurstParkinsonEstimator trendEst = new(varianceWindow: 32, varianceLagQ: 4, parkinsonPeriod: 16, trendVrThreshold: 1.15, revertVrThreshold: 0.85);
        double px = 100.0;
        for (int i = 0; i < 60; i++)
        {
            double dir = ((i / 8) % 2 == 0) ? 1.0 : -1.0;
            double next = px * (1.0 + (dir * 0.005));
            trendEst.Update(px, Math.Max(px, next) * 1.001, Math.Min(px, next) * 0.999, next);
            px = next;
        }

        Assert.True(trendEst.IsWarmedUp);
        Assert.True(trendEst.VarianceRatio > 1.3, $"Expected VR > 1.3 on persistent series, got {trendEst.VarianceRatio:F3}.");
        Assert.True(trendEst.ImpliedHurst > 0.55);
        Assert.Equal(MarketRegime.Trending, trendEst.Regime);

        HurstParkinsonEstimator revEst = new(varianceWindow: 32, varianceLagQ: 4, parkinsonPeriod: 16, trendVrThreshold: 1.15, revertVrThreshold: 0.85);
        px = 100.0;
        for (int i = 0; i < 60; i++)
        {
            double next = (i % 2 == 0) ? 101.0 : 99.0;
            revEst.Update(px, Math.Max(px, next) + 0.2, Math.Min(px, next) - 0.2, next);
            px = next;
        }

        Assert.True(revEst.IsWarmedUp);
        Assert.True(revEst.VarianceRatio < 0.5, $"Expected VR < 0.5 on alternating series, got {revEst.VarianceRatio:F3}.");
        Assert.True(revEst.ImpliedHurst < 0.40);
        Assert.Equal(MarketRegime.MeanReverting, revEst.Regime);
    }

    [Fact]
    public void PluginAndProvider_ValidateAndCreate_FromJsonPayload()
    {
        PluginRegistry registry = new();
        registry.AddPlugin(new HurstParkinsonRegimePlugin());
        Assert.True(registry.StrategyProviders.TryGetValue(HurstParkinsonRegimeStrategyProvider.ProviderId, out IStrategyProvider? provider));
        Assert.NotNull(provider);
        Assert.Single(provider!.Describe());

        JsonElement validPayload = JsonDocument.Parse(
            """
            {
              "marketKey": "bx-market:v2/SIM/BTCUSDT",
              "candleSeries": "bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider",
              "varianceWindow": 48,
              "varianceLagQ": 6,
              "parkinsonPeriod": 24
            }
            """).RootElement;

        StrategyDefinition validDef = new(provider.Id, "hurst-parkinson-regime", validPayload);
        Assert.True(provider.Validate(validDef).IsValid);
        Assert.IsType<HurstParkinsonRegimeStrategy>(provider.Create(validDef));

        JsonElement badPayload = JsonDocument.Parse("""{"marketKey": "SIM/BTCUSDT", "candleSeries": "bad"}""").RootElement;
        ValidationResult badResult = provider.Validate(new StrategyDefinition(provider.Id, "hurst-parkinson-regime", badPayload));
        Assert.False(badResult.IsValid);
        Assert.NotEmpty(badResult.Errors);
    }

    [Fact]
    public void Backtest_TrendingRegime_EntersAndExitsDeterministically_AndWarmupIsSilent()
    {
        List<Bar> bars = [];
        decimal px = 50_000m;

        for (int i = 0; i < 90; i++)
        {
            decimal step = ((i / 10) % 2 == 0) ? 180m : -160m;
            decimal close = px + step;
            bars.Add(MakeBar(i, px, Math.Max(px, close) + 30m, Math.Min(px, close) - 30m, close));
            px = close;
        }

        HurstParkinsonRegimeConfig cfg = new()
        {
            StrategyId = new StrategyId("HpTrendTest-001"),
            MarketKey = BtcMarket,
            CandleSeries = BtcSeries,
            VarianceWindow = 24,
            VarianceLagQ = 4,
            ParkinsonPeriod = 16,
            TrendVrThreshold = 1.15,
            RevertVrThreshold = 0.85,
            TrendMomentumMult = 1.2,
            MinCloseLocation = 0.5,
            StopParkinsonMult = 4.0m,
            TakeProfitR = 2.0m,
            BreakevenR = 1.0m,
            MaxHoldBars = 30,
            CooldownBars = 5,
        };

        BacktestResult warmupOnly = RunBacktest(bars.Take(24).ToList(), cfg);
        Assert.Empty(warmupOnly.Fills);

        BacktestResult run1 = RunBacktest(bars, cfg);
        BacktestResult run2 = RunBacktest(bars, cfg);

        Assert.True(run1.Fills.Count >= 2, $"Expected at least 2 fills in trending regime, got {run1.Fills.Count}.");
        Assert.Equal(run1.Fills.Count, run2.Fills.Count);
        Assert.Equal(run1.TotalOrders, run2.TotalOrders);
        Assert.Equal(run1.Accounts, run2.Accounts);
    }

    [Fact]
    public void Backtest_MeanRevertingRegime_EntersOnStretchAndExitsAtMean()
    {
        List<Bar> bars = [];
        decimal px = 50_000m;

        for (int i = 0; i < 40; i++)
        {
            decimal close = (i % 2 == 0) ? 50_150m : 49_850m;
            bars.Add(MakeBar(i, px, Math.Max(px, close) + 40m, Math.Min(px, close) - 40m, close));
            px = close;
        }

        bars.Add(MakeBar(40, px, px + 10m, 49_100m, 49_200m));
        bars.Add(MakeBar(41, 49_200m, 49_450m, 49_150m, 49_400m));
        bars.Add(MakeBar(42, 49_400m, 50_150m, 49_380m, 50_100m));
        bars.Add(MakeBar(43, 50_100m, 50_200m, 50_000m, 50_050m));

        HurstParkinsonRegimeConfig cfg = new()
        {
            StrategyId = new StrategyId("HpRevertTest-001"),
            MarketKey = BtcMarket,
            CandleSeries = BtcSeries,
            VarianceWindow = 24,
            VarianceLagQ = 4,
            ParkinsonPeriod = 16,
            TrendVrThreshold = 1.15,
            RevertVrThreshold = 0.85,
            RevertStretchMult = 0.8,
            MinCloseLocation = 0.4,
            StopParkinsonMult = 12.0m,
            TakeProfitR = 5.0m,
            MaxHoldBars = 20,
            CooldownBars = 10,
        };

        BacktestResult result = RunBacktest(bars, cfg);
        Assert.Equal(2, result.Fills.Count);
        Assert.Equal(OrderSide.Buy, result.Fills[0].Side);
        Assert.Equal(OrderSide.Sell, result.Fills[1].Side);
    }

    [Fact]
    public void Backtest_FlatMarketEdgeCase_ProducesZeroExceptionsAndZeroFills()
    {
        List<Bar> flatBars = Enumerable.Range(0, 120)
            .Select(i => MakeBar(i, 50_000m, 50_000m, 50_000m, 50_000m, volume: 1m))
            .ToList();

        HurstParkinsonRegimeConfig cfg = new()
        {
            StrategyId = new StrategyId("HpFlat-001"),
            MarketKey = BtcMarket,
            CandleSeries = BtcSeries,
            VarianceWindow = 32,
            VarianceLagQ = 4,
            ParkinsonPeriod = 16,
        };

        BacktestResult result = RunBacktest(flatBars, cfg);
        Assert.Empty(result.Fills);
    }

    [Fact]
    public void Backtest_DailyLossCircuitBreaker_BlocksEntriesAfterIntradayDrawdown()
    {
        List<Bar> bars = [];
        decimal px = 50_000m;

        for (int i = 0; i < 30; i++)
        {
            decimal close = px + (i % 2 == 0 ? 40m : -40m);
            bars.Add(MakeBar(i, px, Math.Max(px, close) + 50m, Math.Min(px, close) - 50m, close, dayOffset: 0));
            px = close;
        }

        for (int i = 30; i < 40; i++)
        {
            decimal close = px - 1_500m;
            bars.Add(MakeBar(i, px, px + 10m, close - 10m, close, dayOffset: 0));
            px = close;
        }

        for (int i = 40; i < 55; i++)
        {
            decimal close = px + 400m;
            bars.Add(MakeBar(i, px, close + 10m, px - 10m, close, dayOffset: 0));
            px = close;
        }

        HurstParkinsonRegimeConfig cfg = new()
        {
            StrategyId = new StrategyId("HpDailyGuard-001"),
            MarketKey = BtcMarket,
            CandleSeries = BtcSeries,
            VarianceWindow = 24,
            VarianceLagQ = 4,
            ParkinsonPeriod = 16,
            TrendMomentumMult = 0.5,
            RevertStretchMult = 0.5,
            MaxDailyLossFraction = 0.01m,
        };

        BacktestResult result = RunBacktest(bars, cfg);
        Assert.Empty(result.Fills);
    }

    private static BacktestResult RunBacktest(IReadOnlyList<Bar> bars, HurstParkinsonRegimeConfig config)
    {
        Instrument instrument = CreateBtcSpot();
        using BacktestEngine engine = new(new BacktestEngineConfig());
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(1_000_000m, Currencies.USDT), new Money(10m, Currencies.BTC)],
        });
        engine.AddData(bars.Cast<IData>());
        engine.AddStrategy(new HurstParkinsonRegimeStrategy(config));
        engine.Run();
        return engine.GetResult();
    }
}
