using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Xunit;
using XyzyraiMtfAvaxBtcRs;

namespace XyzyraiMtfAvaxBtcRs.Tests;

public sealed class MtfAvaxBtcRsTests
{
    private static readonly MarketKey AvaxKey = MarketKey.Parse("bx-market:v2/BINANCE/AVAXUSDT");
    private static readonly MarketKey BtcKey = MarketKey.Parse("bx-market:v2/BINANCE/BTCUSDT");
    private static readonly CandleSeries Avax1h = CandleSeries.Parse("bx-candle:v2/BINANCE/AVAXUSDT/hour/1/last/provider");
    private static readonly CandleSeries Btc1h = CandleSeries.Parse("bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider");
    private static readonly CandleSeries Btc4h = CandleSeries.Parse("bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider");

    private static CurrencyPair CreateSpotPair(MarketKey key, Currency baseCurrency, string rawSymbol, byte pxPrec, byte szPrec, decimal pxInc, decimal szInc) => new(new InstrumentSpec
    {
        Id = key,
        RawSymbol = new Symbol(rawSymbol),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Spot,
        BaseCurrency = baseCurrency,
        QuoteCurrency = Currencies.USDT,
        SettlementCurrency = Currencies.USDT,
        PricePrecision = pxPrec,
        SizePrecision = szPrec,
        PriceIncrement = new Price(pxInc, pxPrec),
        SizeIncrement = new Quantity(szInc, szPrec),
        LotSize = new Quantity(szInc, szPrec),
        MinQuantity = new Quantity(szInc, szPrec),
        MinNotional = new Money(5m, Currencies.USDT),
        MakerFee = 0.001m,
        TakerFee = 0.001m,
    });

    private static List<IData> BuildSyntheticFeed()
    {
        List<Bar> bars = [];
        long startNs = 1_735_689_600_000_000_000L; // 2025-01-01T00:00:00Z
        const long hourNs = 3600L * 1_000_000_000L;

        decimal btcPrice = 90_000m;
        decimal avaxPrice = 30m;
        decimal btc4hOpen = btcPrice;
        decimal btc4hHigh = btcPrice;
        decimal btc4hLow = btcPrice;

        for (int h = 0; h < 360; h++)
        {
            long tsVal = startNs + (h * hourNs);
            UnixNanos ts = new(tsVal);

            // Macro BTC steadily rising first 280h, then sharp breakdown so flip-exit triggers cleanly
            decimal btcDelta = h < 280 ? 35m + (h % 3) * 5m : -320m;
            decimal btcOpen = decimal.Round(btcPrice, 2);
            decimal btcClose = decimal.Round(btcPrice + btcDelta, 2);
            decimal btcHigh = decimal.Round(Math.Max(btcOpen, btcClose) + 80m, 2);
            decimal btcLow = decimal.Round(Math.Min(btcOpen, btcClose) - 60m, 2);
            bars.Add(new Bar(Btc1h, new Price(btcOpen, 2), new Price(btcHigh, 2), new Price(btcLow, 2), new Price(btcClose, 2), new Quantity(500m, 5), ts, ts));
            btcPrice = btcClose;

            if (h % 4 == 0)
            {
                btc4hOpen = btcOpen;
                btc4hHigh = btcHigh;
                btc4hLow = btcLow;
            }
            else
            {
                btc4hHigh = Math.Max(btc4hHigh, btcHigh);
                btc4hLow = Math.Min(btc4hLow, btcLow);
            }

            if (h % 4 == 3)
            {
                bars.Add(new Bar(Btc4h, new Price(btc4hOpen, 2), new Price(btc4hHigh, 2), new Price(btc4hLow, 2), new Price(btcClose, 2), new Quantity(2000m, 5), ts, ts));
            }

            // AVAX outperforms BTC with genuine negative-flow pullbacks (keeps MFI inside [55, 82]) from hour 220..280, then reverses hard
            decimal avaxDelta = h switch
            {
                < 220 => (h % 3 == 0 ? -0.25m : 0.14m),
                < 280 => (h % 4 == 0 ? -0.45m : 0.36m),
                _ => -0.35m,
            };
            decimal avaxOpen = decimal.Round(avaxPrice, 2);
            decimal avaxClose = decimal.Round(Math.Max(5m, avaxPrice + avaxDelta), 2);
            decimal avaxHigh = decimal.Round(Math.Max(avaxOpen, avaxClose) + 0.12m, 2);
            decimal avaxLow = decimal.Round(Math.Min(avaxOpen, avaxClose) - 0.10m, 2);
            bars.Add(new Bar(Avax1h, new Price(avaxOpen, 2), new Price(avaxHigh, 2), new Price(avaxLow, 2), new Price(avaxClose, 2), new Quantity(10_000m, 2), ts, ts));
            avaxPrice = avaxClose;
        }

        return bars.OrderBy(b => b.EventTime.Value).Cast<IData>().ToList();
    }

    private static BacktestResult RunBacktest(IReadOnlyList<IData> data)
    {
        using BacktestEngine engine = new(new BacktestEngineConfig
        {
            RunId = "mtf-avax-btc-rs-test",
            StopOnRuntimeModuleFault = true,
        });
        engine.AddInstrument(CreateSpotPair(AvaxKey, Currencies.AVAX, "AVAXUSDT", 2, 2, 0.01m, 0.01m));
        engine.AddInstrument(CreateSpotPair(BtcKey, Currencies.BTC, "BTCUSDT", 2, 5, 0.01m, 0.00001m));
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = AvaxKey.Venue,
            OmsType = OmsType.Netting,
            AccountType = AccountType.Cash,
            BaseCurrency = Currencies.USDT,
            StartingBalances = [new Money(100_000m, Currencies.USDT)],
            BarExecution = BarExecutionMode.OhlcPath,
        });
        engine.AddData(data);
        engine.AddStrategy(new MtfAvaxBtcRelativeStrength(new MtfAvaxBtcRsConfig()));
        engine.Run();
        return engine.GetResult();
    }

    [Fact]
    public void Plugin_metadata_and_config_defaults_are_valid()
    {
        MtfAvaxBtcRsPlugin plugin = new();
        MtfAvaxBtcRsConfig cfg = new();

        Assert.Equal("xyzyrai.mtf_avax_btc_rs", plugin.Id);
        Assert.False(string.IsNullOrWhiteSpace(plugin.Version));
        Assert.Equal(AvaxKey, cfg.ExecutionMarketKey);
        Assert.Equal(Avax1h, cfg.ExecutionCandleSeries);
        Assert.Equal(Btc1h, cfg.BenchmarkCandleSeries);
        Assert.Equal(Btc4h, cfg.MacroCandleSeries);
        Assert.True(cfg.MinRsSpread > 0m && cfg.ExitRsSpread < 0m);
    }

    [Fact]
    public void Strategy_enters_on_macro_rs_breakout_and_exits_cleanly()
    {
        List<IData> data = BuildSyntheticFeed();
        BacktestResult result = RunBacktest(data);

        Assert.Empty(result.FaultedStrategies);
        Assert.Equal(data.Count, result.Iterations);
        Assert.True(result.Trades.LongPositions >= 1, $"Expected >= 1 long position, got {result.Trades.LongPositions}");
        Assert.Equal(0, result.Trades.ShortPositions);
        Assert.Equal(0, result.Trades.OpenPositions);
    }

    [Fact]
    public void Strategy_is_strictly_deterministic_across_repeated_runs()
    {
        List<IData> data = BuildSyntheticFeed();
        BacktestResult first = RunBacktest(data);
        BacktestResult second = RunBacktest(data);

        Assert.Equal(first.TotalOrders, second.TotalOrders);
        Assert.Equal(first.TotalPositions, second.TotalPositions);
        Assert.Equal(first.Currencies[0].EndingBalance, second.Currencies[0].EndingBalance);
        Assert.Equal(first.Currencies[0].TotalCommissions, second.Currencies[0].TotalCommissions);
        Assert.Equal(
            first.Fills.Select(f => (f.EventTime, f.Side, f.LastQty, f.LastPx, f.Commission)),
            second.Fills.Select(f => (f.EventTime, f.Side, f.LastQty, f.LastPx, f.Commission)));
    }
}
