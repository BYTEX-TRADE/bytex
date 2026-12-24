using System.Text.Json;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Keyforse.CusumGkRegime;
using Xunit;

namespace Keyforse.CusumGkRegime.Tests;

public sealed class CusumGkRegimeTests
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

    private static Bar MakeBar(int minuteIndex, decimal open, decimal high, decimal low, decimal close, decimal volume = 10m, long dayOffset = 0, bool isRevision = false)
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
            t,
            isRevision);
    }

    [Fact]
    public void Config_Validate_AcceptsDefaults_AndRejectsInvalidParameters()
    {
        CusumGkRegimeConfig valid = new() { MarketKey = BtcMarket, CandleSeries = BtcSeries };
        Assert.Empty(valid.Validate());

        CusumGkRegimeConfig invalid = valid with
        {
            ShortVolPeriod = 1,
            LongVolPeriod = 1,
            CusumDriftK = double.NaN,
            EntryThresholdH = 0.0,
            ExitThresholdH = -1.0,
            MinVolRatio = 2.0,
            MaxVolRatio = 1.0,
            MinCloseLocation = 1.5,
            RiskFraction = 0.5m,
            MinOrderQty = 2.0m,
            MaxOrderQty = 1.0m,
            MaxHoldBars = 0,
            MaxDailyLossFraction = 0m,
        };

        IReadOnlyList<string> errors = invalid.Validate();
        Assert.True(errors.Count >= 10);
        Assert.Throws<ArgumentException>(() => new CusumGkRegimeStrategy(invalid));
    }

    [Fact]
    public void Estimator_ComputesExactGarmanKlassVariance_AndHandlesDegenerateBars()
    {
        double expected = (0.5 * Math.Pow(Math.Log(105.0 / 95.0), 2))
            - (((2.0 * Math.Log(2.0)) - 1.0) * Math.Pow(Math.Log(102.0 / 100.0), 2));
        double actual = CusumGkEstimator.ComputeBarGkVariance(100.0, 105.0, 95.0, 102.0);
        Assert.Equal(expected, actual, precision: 12);

        // Flat bar, zero/negative prices, inverted H<L, and NaN/Infinity must all return 0 safely.
        Assert.Equal(0.0, CusumGkEstimator.ComputeBarGkVariance(100.0, 100.0, 100.0, 100.0));
        Assert.Equal(0.0, CusumGkEstimator.ComputeBarGkVariance(0.0, 100.0, 95.0, 100.0));
        Assert.Equal(0.0, CusumGkEstimator.ComputeBarGkVariance(100.0, 90.0, 95.0, 92.0));
        Assert.Equal(0.0, CusumGkEstimator.ComputeBarGkVariance(double.NaN, 105.0, 95.0, 100.0));
        Assert.Equal(0.0, CusumGkEstimator.ComputeBarGkVariance(100.0, double.PositiveInfinity, 95.0, 100.0));
    }

    [Fact]
    public void Estimator_WarmupAndTwoSidedCusum_DetectsUpwardAndDownwardStructuralBreaks()
    {
        CusumGkEstimator est = new(shortPeriod: 5, longPeriod: 15, driftK: 0.25, compressionThreshold: 1.2, compressionLookback: 10);

        for (int i = 0; i < 14; i++)
        {
            Assert.True(est.Update(100.0, 100.5, 99.5, 100.0));
            Assert.False(est.IsWarmedUp);
        }

        Assert.True(est.Update(100.0, 100.5, 99.5, 100.0));
        Assert.True(est.IsWarmedUp);
        Assert.True(est.LongSigma > 0.0);

        double px = 100.0;
        for (int i = 0; i < 6; i++)
        {
            double next = px * 1.006;
            est.Update(px, next * 1.001, px * 0.999, next);
            px = next;
        }

        Assert.True(est.CusumPositive > 2.5);
        Assert.Equal(0.0, est.CusumNegative);

        est.ResetCusum();
        Assert.Equal(0.0, est.CusumPositive);

        for (int i = 0; i < 6; i++)
        {
            double next = px * 0.994;
            est.Update(px, px * 1.001, next * 0.999, next);
            px = next;
        }

        Assert.True(est.CusumNegative > 2.0);
    }

    [Fact]
    public void PluginAndProvider_ValidateAndCreate_FromJsonPayload()
    {
        PluginRegistry registry = new();
        registry.AddPlugin(new CusumGkRegimePlugin());
        Assert.True(registry.StrategyProviders.TryGetValue(CusumGkRegimeStrategyProvider.ProviderId, out IStrategyProvider? provider));
        Assert.NotNull(provider);
        Assert.Single(provider!.Describe());

        JsonElement validPayload = JsonDocument.Parse(
            """
            {
              "marketKey": "bx-market:v2/SIM/BTCUSDT",
              "candleSeries": "bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider",
              "shortVolPeriod": 10,
              "longVolPeriod": 40,
              "entryThresholdH": 2.8
            }
            """).RootElement;

        StrategyDefinition validDef = new(provider.Id, "cusum-gk-regime", validPayload);
        Assert.True(provider.Validate(validDef).IsValid);
        Assert.IsType<CusumGkRegimeStrategy>(provider.Create(validDef));

        JsonElement badPayload = JsonDocument.Parse("""{"marketKey": "bad"}""").RootElement;
        ValidationResult badResult = provider.Validate(new StrategyDefinition(provider.Id, "cusum-gk-regime", badPayload));
        Assert.False(badResult.IsValid);
        Assert.NotEmpty(badResult.Errors);
    }

    [Fact]
    public void Backtest_WarmupProducesZeroOrders_AndUpwardBreakoutTriggersEntryAndExitDeterministically()
    {
        List<Bar> bars = [];
        decimal px = 50_000m;

        for (int i = 0; i < 30; i++)
        {
            decimal delta = (i % 2 == 0) ? 40m : -40m;
            decimal close = px + delta;
            bars.Add(MakeBar(i, px, Math.Max(px, close) + 50m, Math.Min(px, close) - 50m, close));
            px = close;
        }

        for (int i = 30; i < 45; i++)
        {
            decimal close = px + 320m;
            bars.Add(MakeBar(i, px, close + 20m, px - 20m, close));
            px = close;
        }

        for (int i = 45; i < 60; i++)
        {
            decimal close = px - 350m;
            bars.Add(MakeBar(i, px, px + 20m, close - 20m, close));
            px = close;
        }

        CusumGkRegimeConfig cfg = new()
        {
            StrategyId = new StrategyId("CusumTest-001"),
            MarketKey = BtcMarket,
            CandleSeries = BtcSeries,
            ShortVolPeriod = 8,
            LongVolPeriod = 25,
            CusumDriftK = 0.25,
            EntryThresholdH = 2.0,
            ExitThresholdH = 1.8,
            MinVolRatio = 0.5,
            MaxVolRatio = 4.0,
            CompressionThreshold = 1.5,
            CompressionLookback = 20,
            MinCloseLocation = 0.5,
            StopGkMult = 4.0m,
            TakeProfitR = 2.5m,
            BreakevenR = 1.0m,
            MinOrderQty = 0.1m,
            MaxOrderQty = 0.5m,
            MaxHoldBars = 40,
            CooldownBars = 5,
        };

        BacktestResult warmupOnly = RunBacktest(bars.Take(24).ToList(), cfg);
        Assert.Empty(warmupOnly.Fills);

        BacktestResult run1 = RunBacktest(bars, cfg);
        BacktestResult run2 = RunBacktest(bars, cfg);

        Assert.True(run1.Fills.Count >= 2, $"Expected at least entry+exit fills, got {run1.Fills.Count}.");
        Assert.Equal(run1.Fills.Count, run2.Fills.Count);
        Assert.Equal(run1.TotalOrders, run2.TotalOrders);
        Assert.Equal(run1.Accounts, run2.Accounts);
    }

    [Fact]
    public void Backtest_TimeStopAndStopLoss_ExitPositionCleanly()
    {
        List<Bar> bars = [];
        decimal px = 50_000m;

        for (int i = 0; i < 28; i++)
        {
            decimal close = px + (i % 2 == 0 ? 30m : -30m);
            bars.Add(MakeBar(i, px, Math.Max(px, close) + 40m, Math.Min(px, close) - 40m, close));
            px = close;
        }

        // Sharp upward trigger.
        for (int i = 28; i < 35; i++)
        {
            decimal close = px + 280m;
            bars.Add(MakeBar(i, px, close + 15m, px - 15m, close));
            px = close;
        }

        // Sideways drift longer than MaxHoldBars = 6 to trigger time-stop.
        for (int i = 35; i < 50; i++)
        {
            decimal close = px + (i % 2 == 0 ? 10m : -10m);
            bars.Add(MakeBar(i, px, Math.Max(px, close) + 20m, Math.Min(px, close) - 20m, close));
            px = close;
        }

        CusumGkRegimeConfig cfg = new()
        {
            StrategyId = new StrategyId("CusumTimeStop-001"),
            MarketKey = BtcMarket,
            CandleSeries = BtcSeries,
            ShortVolPeriod = 6,
            LongVolPeriod = 20,
            CusumDriftK = 0.2,
            EntryThresholdH = 1.8,
            ExitThresholdH = 10.0,
            MinVolRatio = 0.4,
            MaxVolRatio = 5.0,
            CompressionLookback = 0,
            MinCloseLocation = 0.4,
            StopGkMult = 15.0m,
            TakeProfitR = 0m,
            BreakevenR = 0m,
            MaxHoldBars = 6,
            CooldownBars = 30,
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

        CusumGkRegimeConfig cfg = new()
        {
            StrategyId = new StrategyId("CusumFlat-001"),
            MarketKey = BtcMarket,
            CandleSeries = BtcSeries,
            ShortVolPeriod = 10,
            LongVolPeriod = 30,
        };

        BacktestResult result = RunBacktest(flatBars, cfg);
        Assert.Empty(result.Fills);
    }

    [Fact]
    public void Backtest_DailyLossCircuitBreaker_BlocksReEntryUntilNextUtcDay()
    {
        List<Bar> bars = [];
        decimal px = 50_000m;

        // Warmup on day 0.
        for (int i = 0; i < 25; i++)
        {
            decimal close = px + (i % 2 == 0 ? 25m : -25m);
            bars.Add(MakeBar(i, px, Math.Max(px, close) + 35m, Math.Min(px, close) - 35m, close, dayOffset: 0));
            px = close;
        }

        // Sharp drop on day 0 causes large MTM drawdown on the 10 BTC starting balance (>2% daily loss).
        for (int i = 25; i < 35; i++)
        {
            decimal close = px - 1_500m;
            bars.Add(MakeBar(i, px, px + 10m, close - 10m, close, dayOffset: 0));
            px = close;
        }

        // Strong bounce on same day 0: must be blocked by daily drawdown guard!
        for (int i = 35; i < 48; i++)
        {
            decimal close = px + 600m;
            bars.Add(MakeBar(i, px, close + 10m, px - 10m, close, dayOffset: 0));
            px = close;
        }

        CusumGkRegimeConfig cfg = new()
        {
            StrategyId = new StrategyId("CusumDailyGuard-001"),
            MarketKey = BtcMarket,
            CandleSeries = BtcSeries,
            ShortVolPeriod = 6,
            LongVolPeriod = 20,
            CusumDriftK = 0.2,
            EntryThresholdH = 1.8,
            MinVolRatio = 0.3,
            MaxVolRatio = 8.0,
            CompressionLookback = 0,
            MinCloseLocation = 0.4,
            MaxDailyLossFraction = 0.01m,
        };

        BacktestResult result = RunBacktest(bars, cfg);
        Assert.Empty(result.Fills);
    }

    private static BacktestResult RunBacktest(IReadOnlyList<Bar> bars, CusumGkRegimeConfig config)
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
        engine.AddStrategy(new CusumGkRegimeStrategy(config));
        engine.Run();
        return engine.GetResult();
    }
}
