using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Xunit;

namespace Bytex.Community.BasisFundingRegime.Tests;

public sealed class BasisFundingStrategyEndToEndTests
{
    private static readonly Venue Binance = new("BINANCE");
    private static readonly MarketKey PerpKey = new(new Symbol("BTCUSDT-PERP"), Binance);
    private static readonly MarketKey SpotKey = new(new Symbol("BTCUSDT"), Binance);
    private static readonly CandleSeries PerpSeries = new(PerpKey, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));
    private static readonly CandleSeries SpotSeries = new(SpotKey, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));

    private static (CryptoPerpetual Perp, CurrencyPair Spot) CreateInstruments()
    {
        UnixNanos genesis = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));
        CryptoPerpetual perp = new(new InstrumentSpec
        {
            Id = PerpKey,
            RawSymbol = new Symbol("BTCUSDT"),
            AssetClass = AssetClass.Crypto,
            InstrumentClass = InstrumentClass.Swap,
            BaseCurrency = Currencies.BTC,
            QuoteCurrency = Currencies.USDT,
            SettlementCurrency = Currencies.USDT,
            PricePrecision = 2,
            SizePrecision = 3,
            PriceIncrement = new Price(0.10m, 2),
            SizeIncrement = new Quantity(0.001m, 3),
            MinQuantity = new Quantity(0.001m, 3),
            MinNotional = new Money(100m, Currencies.USDT),
            MakerFee = 0.0002m,
            TakerFee = 0.0005m,
            MarginInit = 0.05m,
            MarginMaint = 0.025m,
            MarginSource = MarginSource.VenueWideDefault,
            EventTime = genesis,
            CreatedTime = genesis,
        });

        CurrencyPair spot = new(new InstrumentSpec
        {
            Id = SpotKey,
            RawSymbol = new Symbol("BTCUSDT"),
            AssetClass = AssetClass.Crypto,
            InstrumentClass = InstrumentClass.Spot,
            BaseCurrency = Currencies.BTC,
            QuoteCurrency = Currencies.USDT,
            SettlementCurrency = Currencies.USDT,
            PricePrecision = 2,
            SizePrecision = 3,
            PriceIncrement = new Price(0.10m, 2),
            SizeIncrement = new Quantity(0.001m, 3),
            MinQuantity = new Quantity(0.001m, 3),
            MinNotional = new Money(100m, Currencies.USDT),
            MakerFee = 0.001m,
            TakerFee = 0.001m,
            MarginInit = 0m,
            MarginMaint = 0m,
            MarginSource = MarginSource.NotMargined,
            EventTime = genesis,
            CreatedTime = genesis,
        });

        return (perp, spot);
    }

    private static BasisFundingRegimeConfig FastTestConfig(bool enableGates = true) => new()
    {
        StrategyId = new StrategyId("BFR-TEST"),
        Venue = "BINANCE",
        Assets =
        [
            new AssetPairConfig
            {
                PerpMarketKey = PerpKey,
                PerpCandleSeries = PerpSeries,
                SpotMarketKey = SpotKey,
                SpotCandleSeries = SpotSeries,
            },
        ],
        FastEmaPeriod = 6,
        SlowEmaPeriod = 18,
        DailyAtrPeriod = 2,
        LongBreakoutPeriod = 12,
        ShortBreakoutPeriod = 12,
        ExitChannelPeriod = 8,
        BasisLookbackBars = 24,
        BasisSmoothBars = 3,
        FundingLookbackSettlements = 9,
        FundingFastSettlements = 2,
        MinFundingSettlements = 4,
        EnableFundingBasisGates = enableGates,
        MaxLongFundingBps = 3.5m,
        MinShortFundingBps = 0.5m,
        MinNormalizedTrend = 0.10m,
        InitialStopDailyAtrMultiple = 1.8m,
    };

    private static List<IData> BuildScriptedData(int totalHours, Func<int, decimal> priceFunc, Func<int, decimal> basisBpsFunc, Func<int, decimal> fundingRateFunc)
    {
        long startMs = 1_735_689_600_000L; // 2025-01-01T00:00:00Z
        List<IData> items = [];

        for (int h = 0; h < totalHours; h++)
        {
            if (h % 8 == 0)
            {
                UnixNanos fTs = UnixNanos.FromMilliseconds(startMs + h * 3_600_000L);
                items.Add(new FundingRateUpdate(PerpKey, fundingRateFunc(h), null, fTs, fTs));
            }

            UnixNanos ts = UnixNanos.FromMilliseconds(startMs + (h + 1) * 3_600_000L - 1L);
            decimal spotPx = Math.Round(priceFunc(h), 1);
            decimal perpPx = Math.Round(spotPx * (1m + basisBpsFunc(h) / 10_000m), 1);

            items.Add(new Bar(SpotSeries, new Price(spotPx, 2), new Price(spotPx + 50m, 2), new Price(spotPx - 50m, 2), new Price(spotPx, 2), new Quantity(500m, 3), ts, ts));
            items.Add(new Bar(PerpSeries, new Price(perpPx, 2), new Price(perpPx + 50m, 2), new Price(perpPx - 50m, 2), new Price(perpPx, 2), new Quantity(500m, 3), ts, ts));
        }

        return items;
    }

    private static BacktestResult RunScripted(BasisFundingRegimeConfig config, IReadOnlyList<IData> data)
    {
        (CryptoPerpetual perp, CurrencyPair spot) = CreateInstruments();
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "bfr-test" });
        engine.AddInstrument(spot);
        engine.AddInstrument(perp);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Binance,
            AccountType = AccountType.Margin,
            OmsType = OmsType.Netting,
            BaseCurrency = Currencies.USDT,
            StartingBalances = [new Money(100_000m, Currencies.USDT)],
            DefaultLeverage = 3m,
            MarginModel = new TieredMarginModel([new MarginTier(0m, 0.05m, 0.025m), new MarginTier(250_000m, 0.10m, 0.05m)]),
        });
        engine.AddData(data);
        engine.AddStrategy(new BasisFundingRegimeStrategy(config));
        engine.Run();
        return engine.GetResult();
    }

    [Fact]
    public void Funding_gate_blocks_euphoric_funding_long_entries_and_executes_when_carry_is_healthy()
    {
        // Clean rally after 60h flat warmup: 50,000 -> 60,000.
        decimal PriceCurve(int h) => h < 60 ? 50_000m : 50_000m + (h - 60) * 120m;

        // Case 1: Euphoric funding (+8 bps/8h > 3.5 bps gate) => long trend blocked completely.
        List<IData> euphoricData = BuildScriptedData(140, PriceCurve, _ => 4m, _ => 0.0008m);
        BacktestResult blocked = RunScripted(FastTestConfig(enableGates: true), euphoricData);
        Assert.Empty(blocked.FaultedStrategies);
        Assert.Equal(0, blocked.TotalPositions);

        // Case 2: Moderate funding (+1 bps/8h <= 3.5 bps gate) => long trend enters and settles real funding payments.
        List<IData> healthyData = BuildScriptedData(140, PriceCurve, _ => 2m, _ => 0.0001m);
        BacktestResult executed = RunScripted(FastTestConfig(enableGates: true), healthyData);
        Assert.Empty(executed.FaultedStrategies);
        Assert.True(executed.TotalPositions >= 1);
        Assert.True(executed.Funding.Count >= 1);
        Assert.Contains(SimulationCapabilities.Funding, executed.Applied);
    }

    [Fact]
    public void Carry_positive_short_gate_blocks_negative_funding_shorts_and_allows_positive_carry_shorts()
    {
        // Clean selloff after 60h flat warmup: 50,000 -> 40,000.
        decimal Selloff(int h) => h < 60 ? 50_000m : 50_000m - (h - 60) * 120m;

        // Negative funding (-2 bps/8h < +0.5 bps floor) => short blocked (avoid crowded short squeeze + negative carry).
        List<IData> crowdedShortData = BuildScriptedData(140, Selloff, _ => -5m, _ => -0.0002m);
        BacktestResult blocked = RunScripted(FastTestConfig(enableGates: true), crowdedShortData);
        Assert.Equal(0, blocked.TotalPositions);

        // Positive funding (+1.5 bps/8h >= +0.5 bps floor) => short enters and COLLECTS positive funding payments!
        List<IData> positiveCarryShortData = BuildScriptedData(140, Selloff, _ => 1m, _ => 0.00015m);
        BacktestResult executed = RunScripted(FastTestConfig(enableGates: true), positiveCarryShortData);
        Assert.True(executed.TotalPositions >= 1);
        Assert.True(executed.Funding.Count >= 1);
        Assert.True(executed.Funding.Sum(f => f.Amount) > 0m);
    }

    [Fact]
    public void Engine_reset_and_rerun_produce_bit_exact_identical_results()
    {
        decimal Wave(int h) => h < 60
            ? 50_000m
            : h < 110
                ? 50_000m + (h - 60) * 140m
                : 57_000m - (h - 110) * 160m;

        List<IData> data = BuildScriptedData(160, Wave, _ => 1.5m, _ => 0.0001m);
        (CryptoPerpetual perp, CurrencyPair spot) = CreateInstruments();

        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "bfr-det" });
        engine.AddInstrument(spot);
        engine.AddInstrument(perp);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Binance,
            AccountType = AccountType.Margin,
            OmsType = OmsType.Netting,
            BaseCurrency = Currencies.USDT,
            StartingBalances = [new Money(100_000m, Currencies.USDT)],
            DefaultLeverage = 3m,
        });
        engine.AddData(data);
        engine.AddStrategy(new BasisFundingRegimeStrategy(FastTestConfig(enableGates: true)));

        engine.Run();
        BacktestResult first = engine.GetResult();

        engine.Reset();
        engine.Run();
        BacktestResult second = engine.GetResult();

        Assert.True(first.TotalPositions >= 1);
        Assert.Equal(first.TotalOrders, second.TotalOrders);
        Assert.Equal(first.TotalPositions, second.TotalPositions);
        Assert.Equal(first.Currencies[0].EndingBalance, second.Currencies[0].EndingBalance);
        Assert.Equal(first.Currencies[0].TotalCommissions, second.Currencies[0].TotalCommissions);
        Assert.Equal(first.Funding.Count, second.Funding.Count);
        Assert.Equal(first.Fills.Count, second.Fills.Count);
    }

    [Fact]
    public void Capitulation_long_fires_on_negative_funding_spot_discount_and_ema_reclaim()
    {
        BasisFundingRegimeConfig cfg = FastTestConfig(enableGates: true);
        BasisFundingRegimeStrategy strategy = new(cfg);

        // Downtrend context (so TrendLong does NOT fire), but negative funding + spot discount + Close > FastEma.
        AssetMarketSnapshot snap = new(
            IsReady: true,
            HasFreshSpot: true,
            Timestamp: UnixNanos.FromMilliseconds(1_735_689_600_000L),
            PerpClose: 48_200m,
            SpotClose: 48_220m,
            BasisBps: -4.15m,
            SmoothedBasisBps: -3.20m,
            BasisZScore: -1.80m,
            LatestFundingBps: -1.50m,
            FastFundingBps: -1.20m,
            FundingZScore: -2.10m,
            FastEma: 48_000m,
            SlowEma: 50_000m,
            DailyAtr: 1_500m,
            LongBreakoutUpper: 51_000m,
            ShortBreakoutLower: 47_000m,
            ExitUpper: 49_500m,
            ExitLower: 47_500m,
            NormalizedTrend: -1.33m);

        Assert.Equal(EntryRegime.CapitulationLong, strategy.EvaluateEntry(snap));

        // Same snapshot without spot discount (positive basis +1 bps) => must NOT fire capitulation long.
        AssetMarketSnapshot noDiscount = snap with { SmoothedBasisBps = 1.0m };
        Assert.Equal(EntryRegime.None, strategy.EvaluateEntry(noDiscount));
    }

    [Fact]
    public void Basis_zscore_gate_rejects_frothy_breakout_longs_even_when_funding_is_moderate()
    {
        BasisFundingRegimeConfig cfg = FastTestConfig(enableGates: true);
        BasisFundingRegimeStrategy strategy = new(cfg);

        AssetMarketSnapshot frothy = new(
            IsReady: true,
            HasFreshSpot: true,
            Timestamp: UnixNanos.FromMilliseconds(1_735_689_600_000L),
            PerpClose: 55_000m,
            SpotClose: 54_800m,
            BasisBps: 36.50m,
            SmoothedBasisBps: 28.00m,
            BasisZScore: 3.10m, // exceeds MaxLongBasisZScore (2.5)
            LatestFundingBps: 1.50m,
            FastFundingBps: 1.50m, // below MaxLongFundingBps (3.5)
            FundingZScore: 0.40m,
            FastEma: 53_500m,
            SlowEma: 51_000m,
            DailyAtr: 1_500m,
            LongBreakoutUpper: 54_500m,
            ShortBreakoutLower: 50_000m,
            ExitUpper: 54_000m,
            ExitLower: 51_500m,
            NormalizedTrend: 1.67m);

        Assert.Equal(EntryRegime.None, strategy.EvaluateEntry(frothy));

        AssetMarketSnapshot cleanBasis = frothy with { BasisZScore = 1.10m };
        Assert.Equal(EntryRegime.TrendLong, strategy.EvaluateEntry(cleanBasis));
    }

    [Fact]
    public void Config_validation_rejects_invalid_period_and_risk_bounds()
    {
        BasisFundingRegimeConfig badPeriods = FastTestConfig() with { FastEmaPeriod = 50, SlowEmaPeriod = 20 };
        Assert.Throws<ArgumentOutOfRangeException>(() => new BasisFundingRegimeStrategy(badPeriods));

        BasisFundingRegimeConfig badRisk = FastTestConfig() with { RiskPerTradeFraction = 0.25m };
        Assert.Throws<ArgumentOutOfRangeException>(() => new BasisFundingRegimeStrategy(badRisk));

        BasisFundingRegimeConfig noAssets = FastTestConfig() with { Assets = [] };
        Assert.Throws<ArgumentException>(() => new BasisFundingRegimeStrategy(noAssets));
    }
}
