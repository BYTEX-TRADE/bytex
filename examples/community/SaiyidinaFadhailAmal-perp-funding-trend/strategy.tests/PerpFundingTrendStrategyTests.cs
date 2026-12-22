using System.Globalization;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.TradingRuntime;
using Bytex.Core.Trading;
using PerpFundingTrend.Strategy;
using Xunit;

namespace PerpFundingTrend.Strategy.Tests;

public sealed class PerpFundingTrendStrategyTests
{
    private static readonly Venue Sim = new("BINANCE");
    private static readonly UnixNanos T0 = new(1_704_067_200_000_000_000L);
    private const long FourHoursNanos = 4L * 3600L * 1_000_000_000L;
    private const long EightHoursNanos = 8L * 3600L * 1_000_000_000L;

    private static Instrument Perp(string symbol, string baseCode, decimal makerFee = 0.0002m, decimal takerFee = 0.0005m) =>
        new CryptoPerpetual(new InstrumentSpec
        {
            Id = MarketKey.Parse($"bx-market:v2/BINANCE/{symbol}-PERP"),
            RawSymbol = new Symbol(symbol),
            AssetClass = AssetClass.Crypto,
            InstrumentClass = InstrumentClass.Swap,
            BaseCurrency = Currency.FromCode(baseCode, 8),
            QuoteCurrency = Currencies.USDT,
            SettlementCurrency = Currencies.USDT,
            PricePrecision = 2,
            SizePrecision = 4,
            PriceIncrement = new Price(0.01m, 2),
            SizeIncrement = new Quantity(0.0001m, 4),
            MinQuantity = new Quantity(0.001m, 4),
            MakerFee = makerFee,
            TakerFee = takerFee,
            MarginInit = 0.10m,
            MarginMaint = 0.05m,
        });

    private static CandleSeries FourHour(Instrument inst) =>
        CandleSeries.Parse($"bx-candle:v2/{inst.Venue}/{inst.Id.Symbol}/hour/4/last/provider");

    private static Bar MakeBar(CandleSeries series, Instrument inst, int index, decimal close, bool isRevision = false)
    {
        UnixNanos ts = T0.AddNanos((index + 1L) * FourHoursNanos);
        Price p = inst.MakePrice(close);
        Price hi = inst.MakePrice(close * 1.002m);
        Price lo = inst.MakePrice(close * 0.998m);
        return new Bar(series, p, hi, lo, p, inst.MakeQuantity(5_000m), ts, ts, isRevision);
    }

    private static FundingRateUpdate MakeFunding(MarketKey key, int barIndex, decimal rate)
    {
        UnixNanos ts = T0.AddNanos((barIndex + 1L) * FourHoursNanos);
        return new FundingRateUpdate(key, rate, ts.AddNanos(EightHoursNanos), ts, ts);
    }

    private static (BacktestResult Result, PerpFundingTrendStrategy Strategy) RunBacktest(
        IReadOnlyList<Instrument> instruments,
        IReadOnlyList<IData> data,
        PerpFundingTrendConfig config,
        decimal startingUsdt = 100_000m,
        bool closeAtEnd = false,
        IDictionary<string, byte[]>? initialState = null)
    {
        using BacktestEngine engine = new(new BacktestEngineConfig
        {
            RunId = initialState is null ? "perp-funding-test" : "perp-funding-restart",
            TradingRuntime = new TradingRuntimeConfig
            {
                Environment = TradingEnvironment.Backtest,
                LoadState = initialState is not null,
                SaveState = false,
            },
        });
        foreach (Instrument inst in instruments)
        {
            engine.AddInstrument(inst);
        }

        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Sim,
            OmsType = OmsType.Netting,
            AccountType = AccountType.Margin,
            DefaultLeverage = 2m,
            Liquidate = true,
            StartingBalances = [new Money(startingUsdt, Currencies.USDT)],
            BarExecution = BarExecutionMode.OhlcPath,
            FillModel = new FillModel(1m, 1m, 0m, 42),
        });

        engine.AddData(data);

        PerpFundingTrendStrategy strategy = new(config with { ClosePositionsOnStop = closeAtEnd });
        engine.AddStrategy(strategy);
        if (initialState is not null)
        {
            engine.TradingRuntime.Cache.SaveRuntimeModuleState(strategy.RuntimeModuleId, initialState);
        }

        engine.Run();
        return (engine.GetResult(), strategy);
    }

    [Fact]
    public void Synchronization_barrier_ignores_revisions_and_waits_for_every_contract()
    {
        Instrument btc = Perp("BTCUSDT", "BTC");
        Instrument eth = Perp("ETHUSDT", "ETH");
        CandleSeries btcSeries = FourHour(btc);
        CandleSeries ethSeries = FourHour(eth);

        List<IData> data = [];
        for (int i = 0; i < 10; i++)
        {
            data.Add(MakeBar(btcSeries, btc, i, 100m + i, isRevision: true));
            data.Add(MakeBar(btcSeries, btc, i, 100m + i));
            if (i < 6)
            {
                data.Add(MakeBar(ethSeries, eth, i, 50m + i));
            }
        }

        PerpFundingTrendConfig config = new()
        {
            StrategyId = new StrategyId("Sync-Test"),
            CandleSeries = [btcSeries, ethSeries],
            FastTrendPeriod = 3,
            SlowTrendPeriod = 6,
            VolatilityPeriod = 4,
            RebalanceBars = 1,
        };

        (_, PerpFundingTrendStrategy strategy) = RunBacktest([btc, eth], data, config);
        Assert.Equal(6, strategy.SyncedBarCount);
    }

    [Fact]
    public void Confirmed_downtrend_opens_short_perpetual_and_collects_positive_funding()
    {
        Instrument btc = Perp("BTCUSDT", "BTC");
        CandleSeries series = FourHour(btc);

        List<IData> data = [];
        for (int i = 0; i < 30; i++)
        {
            decimal close = 200m - (i * 2m);
            data.Add(MakeBar(series, btc, i, close));
            if (i % 2 == 1)
            {
                // Positive funding rate (+0.03% / 8h): longs pay shorts, so our short collects real funding cash.
                data.Add(MakeFunding(btc.Id, i, 0.0003m));
            }
        }

        PerpFundingTrendConfig config = new()
        {
            StrategyId = new StrategyId("Short-Funding"),
            CandleSeries = [series],
            FastTrendPeriod = 3,
            SlowTrendPeriod = 8,
            VolatilityPeriod = 6,
            FundingWindow = 4,
            RebalanceBars = 1,
            TargetDailyVol = 0.05m,
            MaxGrossLeverage = 1.0m,
            MaxSingleAssetWeight = 0.50m,
        };

        (BacktestResult result, PerpFundingTrendStrategy strategy) = RunBacktest([btc], data, config, closeAtEnd: true);

        Assert.True(strategy.ShortLegsTargeted > 0);
        Assert.Equal(0, strategy.LongLegsTargeted);
        Assert.True(strategy.FundingUpdatesObserved >= 10);
        Assert.NotEmpty(result.Funding);
        Assert.True(result.Funding.Sum(f => f.Amount) > 0m, "Short perp should collect positive funding payments");
        Assert.Empty(result.Liquidations);
    }

    [Fact]
    public void Extreme_adverse_funding_crowding_vetoes_long_entry()
    {
        Instrument btc = Perp("BTCUSDT", "BTC");
        CandleSeries series = FourHour(btc);

        List<IData> data = [];
        for (int i = 0; i < 25; i++)
        {
            data.Add(MakeBar(series, btc, i, 100m + (i * 2m)));
            // Euphoric +15 bps / 8h funding (~164% APR paid by longs) exceeds 5 bps crowding ceiling.
            data.Add(MakeFunding(btc.Id, i, 0.0015m));
        }

        PerpFundingTrendConfig config = new()
        {
            StrategyId = new StrategyId("Crowding-Veto"),
            CandleSeries = [series],
            FastTrendPeriod = 3,
            SlowTrendPeriod = 8,
            VolatilityPeriod = 6,
            FundingWindow = 3,
            MaxAdverseFunding8h = 0.0005m,
            RebalanceBars = 1,
        };

        (BacktestResult result, PerpFundingTrendStrategy strategy) = RunBacktest([btc], data, config);

        Assert.True(strategy.FundingVetoes > 0);
        Assert.Empty(result.Orders);
        Assert.Empty(result.Fills);
    }

    [Fact]
    public void Moderate_adverse_funding_scales_down_position_compared_to_favorable_carry()
    {
        Instrument btc = Perp("BTCUSDT", "BTC");
        CandleSeries series = FourHour(btc);

        List<IData> favorableData = [];
        List<IData> dragData = [];
        for (int i = 0; i < 16; i++)
        {
            decimal close = 100m + (i * 2m);
            favorableData.Add(MakeBar(series, btc, i, close));
            dragData.Add(MakeBar(series, btc, i, close));
            favorableData.Add(MakeFunding(btc.Id, i, -0.0001m)); // Longs receive funding -> 1.0x
            dragData.Add(MakeFunding(btc.Id, i, 0.00035m));       // Longs pay 3.5 bps/8h -> 0.65x
        }

        PerpFundingTrendConfig baseCfg = new()
        {
            StrategyId = new StrategyId("Carry-Scale"),
            CandleSeries = [series],
            FastTrendPeriod = 3,
            SlowTrendPeriod = 8,
            VolatilityPeriod = 6,
            FundingWindow = 3,
            MaxAdverseFunding8h = 0.0005m,
            FundingDragThreshold8h = 0.0002m,
            FundingDragScale = 0.65m,
            RebalanceBars = 1,
            TargetDailyVol = 0.05m,
            MaxGrossLeverage = 1.0m,
            MaxSingleAssetWeight = 0.90m,
        };

        // Add a second calm contract with neutral funding so relative carryScale directly determines weight split.
        Instrument eth = Perp("ETHUSDT", "ETH");
        CandleSeries ethSeries = FourHour(eth);
        for (int i = 0; i < 16; i++)
        {
            decimal close = 100m + (i * 2m);
            favorableData.Add(MakeBar(ethSeries, eth, i, close));
            dragData.Add(MakeBar(ethSeries, eth, i, close));
            favorableData.Add(MakeFunding(eth.Id, i, 0.0000m));
            dragData.Add(MakeFunding(eth.Id, i, 0.0000m));
        }

        PerpFundingTrendConfig twoAssetCfg = baseCfg with { CandleSeries = [series, ethSeries] };

        (BacktestResult favRes, PerpFundingTrendStrategy favStrat) = RunBacktest([btc, eth], favorableData, twoAssetCfg);
        (BacktestResult dragRes, PerpFundingTrendStrategy dragStrat) = RunBacktest([btc, eth], dragData, twoAssetCfg);

        decimal btcFavQty = favRes.Fills.Where(f => f.MarketKey == btc.Id && f.Side == OrderSide.Buy).Sum(f => f.LastQty.Value);
        decimal btcDragQty = dragRes.Fills.Where(f => f.MarketKey == btc.Id && f.Side == OrderSide.Buy).Sum(f => f.LastQty.Value);

        Assert.Equal(0, favStrat.FundingDragScalings);
        Assert.True(dragStrat.FundingDragScalings > 0);
        Assert.True(btcDragQty < btcFavQty * 0.85m, $"Expected carry-drag BTC qty ({btcDragQty}) < 0.85 * favorable ({btcFavQty})");
    }

    [Fact]
    public void Inverse_volatility_parity_allocates_more_capital_to_calmer_contract()
    {
        Instrument calm = Perp("BTCUSDT", "BTC");
        Instrument wild = Perp("SOLUSDT", "SOL");
        CandleSeries calmSeries = FourHour(calm);
        CandleSeries wildSeries = FourHour(wild);

        List<IData> data = [];
        for (int i = 0; i < 16; i++)
        {
            decimal calmClose = 100m + (i * 1.0m);
            decimal jitter = i % 2 == 1 ? 6m : -6m;
            decimal wildClose = 100m + (i * 3.0m) + jitter;
            data.Add(MakeBar(calmSeries, calm, i, calmClose));
            data.Add(MakeBar(wildSeries, wild, i, wildClose));
        }

        PerpFundingTrendConfig config = new()
        {
            StrategyId = new StrategyId("Vol-Parity"),
            CandleSeries = [calmSeries, wildSeries],
            FastTrendPeriod = 3,
            SlowTrendPeriod = 8,
            VolatilityPeriod = 6,
            RebalanceBars = 1,
            TargetDailyVol = 0.04m,
            MaxGrossLeverage = 1.0m,
            MaxSingleAssetWeight = 0.85m,
            EnableFundingFilter = false,
        };

        (BacktestResult result, _) = RunBacktest([calm, wild], data, config);

        decimal calmNotional = result.Fills.Where(f => f.MarketKey == calm.Id).Sum(f => f.LastQty.Value * f.LastPx.Value);
        decimal wildNotional = result.Fills.Where(f => f.MarketKey == wild.Id).Sum(f => f.LastQty.Value * f.LastPx.Value);

        Assert.True(calmNotional > 0m && wildNotional > 0m);
        Assert.True(calmNotional > wildNotional * 1.8m, $"Expected calm notional ({calmNotional}) > 1.8x wild ({wildNotional})");
    }

    [Fact]
    public void Direction_flip_bypasses_deadband_and_reverses_from_long_to_short()
    {
        Instrument btc = Perp("BTCUSDT", "BTC");
        CandleSeries series = FourHour(btc);

        List<IData> data = [];
        // Bars 0..14: steady uptrend -> opens Long.
        for (int i = 0; i < 15; i++)
        {
            data.Add(MakeBar(series, btc, i, 100m + (i * 2m)));
        }

        // Bars 15..35: sharp downtrend -> must flip to Short even with high deadband.
        for (int i = 15; i < 36; i++)
        {
            data.Add(MakeBar(series, btc, i, 128m - ((i - 14) * 3m)));
        }

        PerpFundingTrendConfig config = new()
        {
            StrategyId = new StrategyId("Flip-Test"),
            CandleSeries = [series],
            FastTrendPeriod = 3,
            SlowTrendPeriod = 8,
            VolatilityPeriod = 6,
            RebalanceBars = 1,
            DeadbandWeight = 0.25m,
            EnableFundingFilter = false,
        };

        (BacktestResult result, PerpFundingTrendStrategy strategy) = RunBacktest([btc], data, config, closeAtEnd: true);

        Assert.True(strategy.LongLegsTargeted > 0);
        Assert.True(strategy.ShortLegsTargeted > 0);
        Assert.Contains(result.Positions, p => p.EntrySide == PositionSide.Long);
        Assert.Contains(result.Positions, p => p.EntrySide == PositionSide.Short);
    }

    [Fact]
    public void Drawdown_throttle_persists_cleanly_across_save_and_load_restart()
    {
        Instrument btc = Perp("BTCUSDT", "BTC");
        CandleSeries series = FourHour(btc);

        List<IData> phase1 = [];
        // Rally builds a long position, then sharp drop engages the 5% drawdown throttle.
        for (int i = 0; i < 14; i++)
        {
            phase1.Add(MakeBar(series, btc, i, 100m + (i * 3m)));
        }

        phase1.Add(MakeBar(series, btc, 14, 105m));
        phase1.Add(MakeBar(series, btc, 15, 100m));

        PerpFundingTrendConfig config = new()
        {
            StrategyId = new StrategyId("Restart-Test"),
            CandleSeries = [series],
            FastTrendPeriod = 3,
            SlowTrendPeriod = 8,
            VolatilityPeriod = 6,
            RebalanceBars = 2,
            TargetDailyVol = 0.08m,
            MaxGrossLeverage = 1.0m,
            MaxSingleAssetWeight = 0.90m,
            DrawdownThrottlePct = 5.0m,
            DrawdownReleasePct = 1.0m,
            ThrottleScale = 0.50m,
            EnableFundingFilter = false,
        };

        (_, PerpFundingTrendStrategy before) = RunBacktest([btc], phase1, config);
        Assert.True(before.IsThrottled, "Expected drawdown throttle to engage after sharp selloff");
        Assert.True(before.PeakEquity > 100_000m);

        IDictionary<string, byte[]> saved = before.Save();
        List<IData> phase2 = [MakeBar(series, btc, 16, 99m)];

        (_, PerpFundingTrendStrategy restored) = RunBacktest([btc], phase2, config, startingUsdt: 90_000m, initialState: saved);
        Assert.True(restored.IsThrottled);
        Assert.Equal(before.PeakEquity, restored.PeakEquity);
        Assert.Equal(before.SyncedBarCount + 1, restored.SyncedBarCount);
        Assert.Equal(before.ThrottleEngagements, restored.ThrottleEngagements);
    }

    [Fact]
    public void Deterministic_replay_holds_under_comma_decimal_culture_and_invalid_config_throws()
    {
        Instrument btc = Perp("BTCUSDT", "BTC");
        CandleSeries series = FourHour(btc);

        Assert.Throws<ArgumentException>(() => new PerpFundingTrendStrategy(new PerpFundingTrendConfig
        {
            StrategyId = new StrategyId("Bad-Empty"),
            CandleSeries = [],
        }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PerpFundingTrendStrategy(new PerpFundingTrendConfig
        {
            StrategyId = new StrategyId("Bad-Periods"),
            CandleSeries = [series],
            FastTrendPeriod = 50,
            SlowTrendPeriod = 20,
        }));

        List<IData> data = [];
        for (int i = 0; i < 24; i++)
        {
            decimal close = 100m + (i < 12 ? i * 2m : 24m - ((i - 12) * 2.5m));
            data.Add(MakeBar(series, btc, i, close));
            if (i % 2 == 1)
            {
                data.Add(MakeFunding(btc.Id, i, 0.0002m));
            }
        }

        PerpFundingTrendConfig config = new()
        {
            StrategyId = new StrategyId("Culture-Det"),
            CandleSeries = [series],
            FastTrendPeriod = 3,
            SlowTrendPeriod = 8,
            VolatilityPeriod = 6,
            RebalanceBars = 2,
        };

        CultureInfo previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            (BacktestResult r1, _) = RunBacktest([btc], data, config, closeAtEnd: true);

            CultureInfo commaCulture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
            commaCulture.NumberFormat.NumberDecimalSeparator = ",";
            commaCulture.NumberFormat.NumberGroupSeparator = ".";
            CultureInfo.CurrentCulture = commaCulture;
            (BacktestResult r2, _) = RunBacktest([btc], data, config, closeAtEnd: true);

            Assert.Equal(r1.Orders.Count, r2.Orders.Count);
            Assert.Equal(r1.Fills.Count, r2.Fills.Count);
            Assert.Equal(r1.Funding.Count, r2.Funding.Count);
            Assert.Equal(r1.Currencies[0].EndingBalance, r2.Currencies[0].EndingBalance);
            Assert.Equal(r1.Currencies[0].MaxDrawdown, r2.Currencies[0].MaxDrawdown);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }
}
