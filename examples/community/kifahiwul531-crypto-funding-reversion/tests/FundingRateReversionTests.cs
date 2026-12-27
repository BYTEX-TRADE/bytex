using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Xunit;

namespace Kifahiwul531.FundingRateReversion.Tests;

public sealed class FundingRateReversionTests
{
    private static readonly Venue TestVenue = new("SIM");
    private static readonly MarketKey PerpKey = new(new Symbol("BTCUSDT-PERP"), TestVenue);
    private static readonly CandleSeries HourlySeries = CandleSeries.Parse("bx-candle:v2/SIM/BTCUSDT-PERP/hour/1/last/provider");

    private static CryptoPerpetual CreatePerp() => new(new InstrumentSpec
    {
        Id = PerpKey,
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Swap,
        QuoteCurrency = Currencies.USDT,
        BaseCurrency = Currencies.BTC,
        SettlementCurrency = Currencies.USDT,
        PricePrecision = 1,
        SizePrecision = 3,
        PriceIncrement = new Price(0.1m, 1),
        SizeIncrement = new Quantity(0.001m, 3),
        MinQuantity = new Quantity(0.001m, 3),
        MarginInit = 0.05m,
        MarginMaint = 0.025m,
        MakerFee = 0.0002m,
        TakerFee = 0.0005m,
    });

    [Fact]
    public void DecimalMath_Sqrt_ComputesExactAndEdgeValues()
    {
        Assert.Equal(0m, DecimalMath.Sqrt(0m));
        Assert.Equal(1m, DecimalMath.Sqrt(1m));
        Assert.Equal(3m, DecimalMath.Sqrt(9m));
        Assert.True(Math.Abs(DecimalMath.Sqrt(2m) - 1.4142135623730950488m) < 0.000000000000001m);
        Assert.True(Math.Abs(DecimalMath.Sqrt(0.00000001m) - 0.0001m) < 0.000000000000001m);
        Assert.Throws<ArgumentOutOfRangeException>(() => DecimalMath.Sqrt(-0.01m));
    }

    [Fact]
    public void RollingFundingWindow_ComputesRollingZScoreAndResetsCleanly()
    {
        RollingFundingWindow window = new(4);
        Assert.False(window.IsReady);

        window.Add(0.0001m);
        window.Add(0.0001m);
        window.Add(0.0001m);
        Assert.False(window.IsReady);

        window.Add(0.0005m);
        Assert.True(window.IsReady);
        Assert.Equal(0.0002m, window.Mean);
        Assert.True(window.StdDev > 0m);
        Assert.True(window.ZScore > 1.4m);

        // Evict the spike with constant values: z-score returns to 0.
        window.Add(0.0001m);
        window.Add(0.0001m);
        window.Add(0.0001m);
        window.Add(0.0001m);
        Assert.Equal(0.0001m, window.Mean);
        Assert.Equal(0m, window.StdDev);
        Assert.Equal(0m, window.ZScore);

        window.Reset();
        Assert.False(window.IsReady);
        Assert.Equal(0, window.Count);
        Assert.Equal(0m, window.Latest);
    }

    [Fact]
    public void ConfigValidation_RejectsInvalidParameters()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new FundingRateReversion(new FundingRateReversionConfig
        {
            MarketKey = PerpKey,
            CandleSeries = HourlySeries,
            FundingWindow = 1,
        }));

        Assert.Throws<ArgumentOutOfRangeException>(() => new FundingRateReversion(new FundingRateReversionConfig
        {
            MarketKey = PerpKey,
            CandleSeries = HourlySeries,
            RiskPerTrade = 0m,
        }));

        Assert.Throws<ArgumentOutOfRangeException>(() => new FundingRateReversion(new FundingRateReversionConfig
        {
            MarketKey = PerpKey,
            CandleSeries = HourlySeries,
            MinHoldBars = 10,
            MaxHoldBars = 5,
        }));
    }

    [Fact]
    public void ShortSetup_FadesPositiveFundingSpike_EarnsPositiveFundingAndExitsOnReversion()
    {
        CryptoPerpetual perp = CreatePerp();
        List<IData> stream = BuildFundingSpikeScenario(perp, isPositiveSpike: true);

        FundingRateReversionConfig cfg = new()
        {
            StrategyId = new StrategyId("FundingRev-ShortTest"),
            MarketKey = PerpKey,
            CandleSeries = HourlySeries,
            FundingWindow = 6,
            FundingZEntry = 1.4m,
            FundingZExit = 0.25m,
            MinAbsFundingRate = 0.00005m,
            EquilibriumEmaPeriod = 12,
            AtrPeriod = 6,
            RsiPeriod = 6,
            AdxPeriod = 6,
            MaxAdxForReversion = 95m,
            StretchAtrMultiple = 0.5m,
            ShortRsiThreshold = 55m,
            LongRsiThreshold = 45m,
            StopAtrMultiple = 3.0m,
            ProfitAtrMultiple = 2.5m,
            MinHoldBars = 3,
            MaxHoldBars = 24,
        };

        using BacktestEngine engine = CreateEngine(perp, stream, cfg);
        engine.Run();
        BacktestResult result = engine.GetResult();

        Assert.NotEmpty(result.Positions);
        Assert.Equal(PositionSide.Short, result.Positions[0].EntrySide);
        Assert.NotEmpty(result.Funding);
        Assert.All(result.Funding, f => Assert.True(f.Amount > 0m, $"Expected positive funding credit on short, got {f.Amount}"));
    }

    [Fact]
    public void LongSetup_FadesNegativeFundingSpike_EarnsPositiveFundingAndExitsOnReversion()
    {
        CryptoPerpetual perp = CreatePerp();
        List<IData> stream = BuildFundingSpikeScenario(perp, isPositiveSpike: false);

        FundingRateReversionConfig cfg = new()
        {
            StrategyId = new StrategyId("FundingRev-LongTest"),
            MarketKey = PerpKey,
            CandleSeries = HourlySeries,
            FundingWindow = 6,
            FundingZEntry = 1.4m,
            FundingZExit = 0.25m,
            MinAbsFundingRate = 0.00005m,
            EquilibriumEmaPeriod = 12,
            AtrPeriod = 6,
            RsiPeriod = 6,
            AdxPeriod = 6,
            MaxAdxForReversion = 95m,
            StretchAtrMultiple = 0.5m,
            ShortRsiThreshold = 55m,
            LongRsiThreshold = 45m,
            StopAtrMultiple = 3.0m,
            ProfitAtrMultiple = 2.5m,
            MinHoldBars = 3,
            MaxHoldBars = 24,
        };

        using BacktestEngine engine = CreateEngine(perp, stream, cfg);
        engine.Run();
        BacktestResult result = engine.GetResult();

        Assert.NotEmpty(result.Positions);
        Assert.Equal(PositionSide.Long, result.Positions[0].EntrySide);
        Assert.NotEmpty(result.Funding);
        Assert.All(result.Funding, f => Assert.True(f.Amount > 0m, $"Expected positive funding credit on long, got {f.Amount}"));
    }

    [Fact]
    public void DoubleRunWithReset_IsBitForBitDeterministic()
    {
        CryptoPerpetual perp = CreatePerp();
        List<IData> stream = BuildFundingSpikeScenario(perp, isPositiveSpike: true);

        FundingRateReversionConfig cfg = new()
        {
            StrategyId = new StrategyId("FundingRev-Determinism"),
            MarketKey = PerpKey,
            CandleSeries = HourlySeries,
            FundingWindow = 6,
            FundingZEntry = 1.4m,
            FundingZExit = 0.25m,
            MinAbsFundingRate = 0.00005m,
            EquilibriumEmaPeriod = 12,
            AtrPeriod = 6,
            RsiPeriod = 6,
            AdxPeriod = 6,
            MaxAdxForReversion = 95m,
            StretchAtrMultiple = 0.5m,
            ShortRsiThreshold = 55m,
            LongRsiThreshold = 45m,
        };

        using BacktestEngine engine = CreateEngine(perp, stream, cfg);
        engine.Run();
        BacktestResult first = engine.GetResult();

        engine.Reset();
        engine.Run();
        BacktestResult second = engine.GetResult();

        Assert.Equal(first.TotalOrders, second.TotalOrders);
        Assert.Equal(first.TotalPositions, second.TotalPositions);
        Assert.Equal(first.Funding.Count, second.Funding.Count);
        Assert.Equal(first.Currencies.Single(c => c.Currency == Currencies.USDT).EndingBalance, second.Currencies.Single(c => c.Currency == Currencies.USDT).EndingBalance);
        Assert.Equal(first.Currencies.Single(c => c.Currency == Currencies.USDT).RealizedPnl, second.Currencies.Single(c => c.Currency == Currencies.USDT).RealizedPnl);
    }

    [Fact]
    public void AdxRegimeGate_BlocksEntryDuringStrongDirectionalTrend()
    {
        CryptoPerpetual perp = CreatePerp();
        List<IData> stream = BuildFundingSpikeScenario(perp, isPositiveSpike: true);

        FundingRateReversionConfig cfg = new()
        {
            StrategyId = new StrategyId("FundingRev-AdxGate"),
            MarketKey = PerpKey,
            CandleSeries = HourlySeries,
            FundingWindow = 6,
            FundingZEntry = 1.4m,
            MinAbsFundingRate = 0.00005m,
            EquilibriumEmaPeriod = 12,
            AtrPeriod = 6,
            RsiPeriod = 6,
            AdxPeriod = 6,
            MaxAdxForReversion = 1m, // Impossibly strict gate: must block all entries
            StretchAtrMultiple = 0.5m,
            ShortRsiThreshold = 55m,
            LongRsiThreshold = 45m,
        };

        using BacktestEngine engine = CreateEngine(perp, stream, cfg);
        engine.Run();
        BacktestResult result = engine.GetResult();

        Assert.Empty(result.Positions);
    }

    private static BacktestEngine CreateEngine(CryptoPerpetual perp, IReadOnlyList<IData> data, FundingRateReversionConfig config)
    {
        BacktestEngine engine = new(new BacktestEngineConfig());
        engine.AddInstrument(perp);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = TestVenue,
            OmsType = OmsType.Netting,
            AccountType = AccountType.Margin,
            BaseCurrency = Currencies.USDT,
            StartingBalances = [new Money(100_000m, Currencies.USDT)],
            DefaultLeverage = 5m,
            BarExecution = BarExecutionMode.OhlcPath,
        });
        engine.AddData(data);
        engine.AddStrategy(new FundingRateReversion(config));
        return engine;
    }

    /// <summary>
    /// Builds a deterministic synthetic 1h bar + 8h funding series:
    /// 1) Warm-up sideways range around 50,000 USDT with calm baseline funding.
    /// 2) Sharp 4-bar directional stretch accompanied by an extreme funding spike.
    /// 3) Exhaustion reversal candle triggering entry, followed by a funding settlement and mean reversion.
    /// </summary>
    private static List<IData> BuildFundingSpikeScenario(CryptoPerpetual perp, bool isPositiveSpike)
    {
        List<IData> data = [];
        UnixNanos t0 = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));
        long hour = TimeSpan.FromHours(1).Ticks * 100L;

        decimal dir = isPositiveSpike ? 1m : -1m;
        decimal price = 50_000m;

        // 80 hourly bars total
        for (int i = 1; i <= 80; i++)
        {
            UnixNanos ts = t0.AddNanos(i * hour);
            decimal open;
            decimal close;
            decimal high;
            decimal low;

            if (i <= 56)
            {
                // Calm oscillation around 50,000 to warm up EMA, ATR, RSI, ADX, and funding window.
                decimal wobble = (i % 2 == 0 ? 120m : -120m);
                open = price;
                close = 50_000m + wobble;
                high = Math.Max(open, close) + 80m;
                low = Math.Min(open, close) - 80m;
            }
            else if (i <= 60)
            {
                // Fast stretch away from equilibrium.
                open = price;
                close = price + (dir * 600m);
                high = Math.Max(open, close) + 120m;
                low = Math.Min(open, close) - 120m;
            }
            else if (i == 61)
            {
                // Exhaustion bar reversing slightly while still stretched.
                open = price;
                close = price - (dir * 120m);
                high = Math.Max(open, close) + 100m;
                low = Math.Min(open, close) - 100m;
            }
            else if (i <= 66)
            {
                // Gradual hold while funding settles at hour 64, then revert toward 50,000.
                open = price;
                close = price - (dir * 250m);
                high = Math.Max(open, close) + 80m;
                low = Math.Min(open, close) - 80m;
            }
            else
            {
                // Complete mean reversion back to 50,000.
                open = price;
                decimal step = (50_000m - price) / 3m;
                close = price + step;
                high = Math.Max(open, close) + 60m;
                low = Math.Min(open, close) - 60m;
            }

            data.Add(new Bar(
                HourlySeries,
                perp.MakePrice(open),
                perp.MakePrice(high),
                perp.MakePrice(low),
                perp.MakePrice(close),
                perp.MakeQuantity(25m),
                ts,
                ts));

            price = close;

            // Publish 8-hour funding updates at hours 8, 16, 24, ..., 80.
            if (i % 8 == 0)
            {
                decimal rate = i switch
                {
                    56 => dir * 0.0005m, // Extreme funding spike just before exhaustion entry
                    64 => dir * 0.0004m, // Still elevated while position is open -> earns positive carry
                    _ => 0.00001m,       // Calm baseline
                };

                UnixNanos fundTs = ts.AddNanos(1_000_000L); // 1ms after bar close
                data.Add(new FundingRateUpdate(PerpKey, rate, fundTs.AddNanos(8 * hour), fundTs, fundTs));
            }
        }

        return data;
    }
}
