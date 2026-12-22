using Bytex.Backtest;
using Bytex.Community.FundingCarryReversion;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Xunit;

namespace Bytex.Community.FundingCarryReversion.Tests;

public sealed class FundingCarryReversionTests
{
    private static readonly Venue Okx = new("OKX");
    private static readonly MarketKey BtcPerpKey = new(new Symbol("BTC-USDT-SWAP"), Okx);
    private static readonly CandleSeries HourlySeries = new(BtcPerpKey, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last), CandleOrigin.Provider);
    private static readonly Currency Btc = Currency.FromCode("BTC");
    private static readonly Currency Usdt = Currency.FromCode("USDT");

    private static CryptoPerpetual CreatePerpetual() => new(
        new InstrumentSpec
        {
            Id = BtcPerpKey,
            RawSymbol = new Symbol("BTC-USDT-SWAP"),
            AssetClass = AssetClass.Crypto,
            InstrumentClass = InstrumentClass.Swap,
            BaseCurrency = Btc,
            QuoteCurrency = Usdt,
            SettlementCurrency = Usdt,
            PricePrecision = 1,
            SizePrecision = 4,
            PriceIncrement = new Price(0.1m, 1),
            SizeIncrement = new Quantity(0.0001m, 4),
            MinQuantity = new Quantity(0.0001m, 4),
            MaxQuantity = new Quantity(1000m, 4),
            MarginInit = 0.05m,
            MarginMaint = 0.02m,
            MakerFee = 0.0002m,
            TakerFee = 0.0005m,
            EventTime = new UnixNanos(1_700_000_000_000_000_000L),
            CreatedTime = new UnixNanos(1_700_000_000_000_000_000L),
        });

    private static (List<Bar> Bars, List<FundingRateUpdate> Funding) BuildSyntheticBearSqueezeCycle()
    {
        CryptoPerpetual inst = CreatePerpetual();
        DateTimeOffset t0 = new(2026, 10, 1, 0, 0, 0, TimeSpan.Zero);
        List<Bar> bars = [];
        List<FundingRateUpdate> funding = [];

        decimal price = 90_000m;
        for (int h = 0; h < 320; h++)
        {
            // Hours 0..219: macro downtrend from 90k -> 79k so fast EMA < macro EMA
            // Hours 220..234: short-covering bounce with crowded positive funding -> triggers aligned short carry
            // Hours 235..285: resumption lower -> captures both price reversion and 8h funding carry
            // Hours 286..319: calm consolidation
            decimal delta;
            if (h < 220)
            {
                delta = (h % 2 == 0) ? -120m : 20m;
            }
            else if (h < 235)
            {
                delta = 260m;
            }
            else if (h < 285)
            {
                delta = -190m;
            }
            else
            {
                delta = (h % 2 == 0) ? 60m : -60m;
            }

            decimal open = price;
            decimal close = price + delta;
            decimal high = Math.Max(open, close) + 160m;
            decimal low = Math.Min(open, close) - 160m;
            price = close;

            UnixNanos ts = UnixNanos.FromDateTimeOffset(t0.AddHours(h + 1));
            bars.Add(new Bar(
                HourlySeries,
                inst.MakePrice(open),
                inst.MakePrice(high),
                inst.MakePrice(low),
                inst.MakePrice(close),
                inst.MakeQuantity(500m),
                ts,
                ts));

            if ((h + 1) % 8 == 0)
            {
                decimal rate = h switch
                {
                    < 220 => (h % 16 == 7) ? 0.00001m : 0.00002m,
                    < 252 => 0.00045m,
                    _ => 0.00001m,
                };
                funding.Add(new FundingRateUpdate(BtcPerpKey, rate, null, ts, ts));
            }
        }

        return (bars, funding);
    }

    private static BacktestResult RunBacktest(
        IReadOnlyList<Bar> bars,
        IReadOnlyList<FundingRateUpdate> funding,
        FundingCarryReversionConfig? config = null)
    {
        CryptoPerpetual inst = CreatePerpetual();
        BacktestEngine engine = new(new BacktestEngineConfig { RunId = "test-funding-carry" });
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Okx,
            OmsType = OmsType.Netting,
            AccountType = AccountType.Margin,
            StartingBalances = [new Money(10_000m, Usdt)],
            DefaultLeverage = 3m,
            BarExecution = BarExecutionMode.OhlcPath,
            FillModel = new FillModel(1m, 1m, 0m, FillModel.DefaultSeed),
        });
        engine.AddInstrument(inst);
        engine.AddData(bars.Cast<IData>().Concat(funding).OrderBy(d => d.CreatedTime.Value).ToList());

        FundingCarryReversionStrategy strategy = new(config ?? new FundingCarryReversionConfig
        {
            StrategyId = new StrategyId("FundingCarryReversion-TEST"),
            MarketKey = BtcPerpKey,
            CandleSeries = HourlySeries,
            FundingLookback = 18,
            FundingZScoreEntry = 1.0m,
            MinAbsFundingRate = 0.00004m,
            ExtremeFundingRate = 0.00020m,
            FastEmaPeriod = 24,
            MacroEmaPeriod = 120,
            RequireMacroRegimeAlignment = true,
            ShortRsiEntry = 58m,
            LongRsiEntry = 42m,
            MinEmaStretchAtr = 0.30m,
            MinHoldBars = 8,
            MaxHoldBars = 96,
        });
        engine.AddStrategy(strategy);
        engine.Run();
        return engine.GetResult();
    }

    [Fact]
    public void Crowded_positive_funding_in_bearish_regime_triggers_short_and_collects_funding()
    {
        var (bars, funding) = BuildSyntheticBearSqueezeCycle();
        BacktestResult result = RunBacktest(bars, funding);

        Assert.True(result.TotalOrders >= 2, $"Expected entry + protective stop/exit orders, got {result.TotalOrders}");
        Assert.True(result.TotalPositions >= 1, $"Expected at least one round-trip position, got {result.TotalPositions}");
        Assert.True(result.Trades.ShortPositions >= 1);
        Assert.Equal(0, result.Trades.LongPositions);
        Assert.NotEmpty(result.Funding);
        Assert.True(result.Funding.Sum(f => f.Amount) > 0m, "Regime-aligned short should collect positive funding carry.");
    }

    [Fact]
    public void Macro_regime_filter_blocks_counter_trend_shorts_during_bull_uptrend()
    {
        CryptoPerpetual inst = CreatePerpetual();
        DateTimeOffset t0 = new(2026, 10, 1, 0, 0, 0, TimeSpan.Zero);
        List<Bar> bars = [];
        List<FundingRateUpdate> funding = [];
        decimal price = 60_000m;

        for (int h = 0; h < 240; h++)
        {
            decimal open = price;
            decimal close = price + 140m;
            price = close;
            UnixNanos ts = UnixNanos.FromDateTimeOffset(t0.AddHours(h + 1));
            bars.Add(new Bar(HourlySeries, inst.MakePrice(open), inst.MakePrice(close + 80m), inst.MakePrice(open - 40m), inst.MakePrice(close), inst.MakeQuantity(400m), ts, ts));
            if ((h + 1) % 8 == 0)
            {
                decimal rate = h < 180 ? 0.00002m : 0.00045m;
                funding.Add(new FundingRateUpdate(BtcPerpKey, rate, null, ts, ts));
            }
        }

        BacktestResult result = RunBacktest(bars, funding);
        Assert.Equal(0, result.TotalPositions);
    }

    [Fact]
    public void Repeated_backtest_runs_are_bit_for_bit_deterministic()
    {
        var (bars, funding) = BuildSyntheticBearSqueezeCycle();
        BacktestResult first = RunBacktest(bars, funding);
        BacktestResult second = RunBacktest(bars, funding);

        CurrencyStatistics firstUsdt = Assert.Single(first.Currencies, c => c.Currency == Usdt);
        CurrencyStatistics secondUsdt = Assert.Single(second.Currencies, c => c.Currency == Usdt);

        Assert.Equal(first.TotalOrders, second.TotalOrders);
        Assert.Equal(first.TotalPositions, second.TotalPositions);
        Assert.Equal(first.Funding.Count, second.Funding.Count);
        Assert.Equal(firstUsdt.EndingBalance, secondUsdt.EndingBalance);
        Assert.Equal(firstUsdt.MaxDrawdown, secondUsdt.MaxDrawdown);
    }

    [Fact]
    public void Decimal_sqrt_is_accurate_without_floating_point()
    {
        decimal root = FundingCarryReversionStrategy.DecimalSqrt(0.00000004m);
        Assert.InRange(root, 0.0001999999m, 0.0002000001m);
        Assert.Equal(0m, FundingCarryReversionStrategy.DecimalSqrt(0m));
        Assert.Equal(3m, FundingCarryReversionStrategy.DecimalSqrt(9m));
    }

    [Fact]
    public void Save_and_load_roundtrip_preserves_funding_history_and_guard_state()
    {
        FundingCarryReversionConfig cfg = new()
        {
            StrategyId = new StrategyId("FundingCarryReversion-STATE"),
            MarketKey = BtcPerpKey,
            CandleSeries = HourlySeries,
            FundingLookback = 6,
            FastEmaPeriod = 12,
            MacroEmaPeriod = 48,
        };

        var (bars, funding) = BuildSyntheticBearSqueezeCycle();
        CryptoPerpetual inst = CreatePerpetual();
        BacktestEngine engine = new(new BacktestEngineConfig { RunId = "test-save-load" });
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Okx,
            OmsType = OmsType.Netting,
            AccountType = AccountType.Margin,
            StartingBalances = [new Money(10_000m, Usdt)],
            DefaultLeverage = 3m,
        });
        engine.AddInstrument(inst);
        engine.AddData(bars.Take(100).Cast<IData>().Concat(funding.Take(12)).OrderBy(d => d.CreatedTime.Value).ToList());

        FundingCarryReversionStrategy source = new(cfg);
        engine.AddStrategy(source);
        engine.Run();

        IDictionary<string, byte[]> saved = source.Save();
        Assert.NotEmpty(saved);

        BacktestEngine restoreEngine = new(new BacktestEngineConfig { RunId = "test-save-load-restore" });
        restoreEngine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Okx,
            OmsType = OmsType.Netting,
            AccountType = AccountType.Margin,
            StartingBalances = [new Money(10_000m, Usdt)],
            DefaultLeverage = 3m,
        });
        restoreEngine.AddInstrument(inst);

        FundingCarryReversionStrategy restored = new(cfg);
        restoreEngine.AddStrategy(restored);
        restoreEngine.Cache.SaveRuntimeModuleState(restored.RuntimeModuleId, saved);
        restored.Load();

        Assert.Equal(source.LatestFundingRate, restored.LatestFundingRate);
        Assert.Equal(source.EquityHighWaterMark, restored.EquityHighWaterMark);
        Assert.Equal(source.IsDrawdownHalted, restored.IsDrawdownHalted);
    }
}
