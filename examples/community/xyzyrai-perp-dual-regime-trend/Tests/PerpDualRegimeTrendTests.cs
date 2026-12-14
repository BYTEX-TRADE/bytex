using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Xunit;
using XyzyraiPerpDualRegime;

namespace XyzyraiPerpDualRegime.Tests;

public sealed class PerpDualRegimeTrendTests
{
    private static readonly MarketKey EthPerpKey = MarketKey.Parse("bx-market:v2/BINANCE/ETHUSDT-PERP");
    private static readonly CandleSeries EthPerpSeries = CandleSeries.Parse("bx-candle:v2/BINANCE/ETHUSDT-PERP/hour/4/last/provider");

    private static CryptoPerpetual CreateEthPerp() => new(new InstrumentSpec
    {
        Id = EthPerpKey,
        RawSymbol = new Symbol("ETHUSDT"),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Swap,
        BaseCurrency = Currencies.ETH,
        QuoteCurrency = Currencies.USDT,
        SettlementCurrency = Currencies.USDT,
        PricePrecision = 2,
        SizePrecision = 3,
        PriceIncrement = new Price(0.01m, 2),
        SizeIncrement = new Quantity(0.001m, 3),
        LotSize = new Quantity(0.001m, 3),
        MinQuantity = new Quantity(0.001m, 3),
        MinNotional = new Money(5m, Currencies.USDT),
        MakerFee = 0.0002m,
        TakerFee = 0.0005m,
        MarginInit = 0.05m,
        MarginMaint = 0.025m,
    });

    private static List<Bar> BuildRegimeBars()
    {
        List<Bar> bars = [];
        long t = 1_735_689_600_000_000_000L; // 2025-01-01T00:00:00Z
        const long stepNs = 4L * 3600L * 1_000_000_000L;
        decimal price = 3000m;

        void Push(decimal delta, decimal wick)
        {
            decimal open = decimal.Round(price, 2);
            decimal close = decimal.Round(price + delta, 2);
            decimal high = decimal.Round(Math.Max(open, close) + wick, 2);
            decimal low = decimal.Round(Math.Min(open, close) - wick, 2);
            UnixNanos ts = new(t);
            bars.Add(new Bar(
                EthPerpSeries,
                new Price(open, 2),
                new Price(high, 2),
                new Price(low, 2),
                new Price(close, 2),
                new Quantity(1000m, 3),
                ts,
                ts));
            price = close;
            t += stepNs;
        }

        // Warmup base (70 bars)
        for (int i = 0; i < 70; i++)
        {
            Push(i % 2 == 0 ? 4m : -3m, 8m);
        }

        // Sustained bullish regime -> triggers long entry & trailing stop
        for (int i = 0; i < 45; i++)
        {
            Push(18m + (i % 3), 10m);
        }

        // Sharp pullback to stop out long & flip trend
        for (int i = 0; i < 15; i++)
        {
            Push(-30m, 14m);
        }

        // Sustained bearish regime -> triggers short entry & trailing stop
        for (int i = 0; i < 55; i++)
        {
            Push(-20m - (i % 4), 10m);
        }

        // Rebound to exit short cleanly
        for (int i = 0; i < 20; i++)
        {
            Push(28m, 12m);
        }

        return bars;
    }

    private static BacktestResult RunBacktest(IReadOnlyList<Bar> bars, PerpDualRegimeTrendConfig? config = null)
    {
        using BacktestEngine engine = new(new BacktestEngineConfig
        {
            RunId = "perp-dual-regime-test",
            StopOnRuntimeModuleFault = true,
        });
        engine.AddInstrument(CreateEthPerp());
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = EthPerpKey.Venue,
            OmsType = OmsType.Netting,
            AccountType = AccountType.Margin,
            BaseCurrency = Currencies.USDT,
            StartingBalances = [new Money(100_000m, Currencies.USDT)],
            DefaultLeverage = 2m,
            BarExecution = BarExecutionMode.OhlcPath,
        });
        engine.AddData(bars.Cast<IData>());
        engine.AddStrategy(new PerpDualRegimeTrend(config ?? new PerpDualRegimeTrendConfig()));
        engine.Run();
        return engine.GetResult();
    }

    [Fact]
    public void Plugin_metadata_and_config_defaults_are_valid()
    {
        PerpDualRegimePlugin plugin = new();
        PerpDualRegimeTrendConfig cfg = new();

        Assert.Equal("xyzyrai.perp_dual_regime_trend", plugin.Id);
        Assert.False(string.IsNullOrWhiteSpace(plugin.Version));
        Assert.Equal(EthPerpKey, cfg.MarketKey);
        Assert.Equal(EthPerpSeries, cfg.CandleSeries);
        Assert.True(cfg.RiskPerTradeFraction > 0m && cfg.RiskPerTradeFraction < 0.1m);
        Assert.True(cfg.MaxLeverageMultiplier <= 2m);
    }

    [Fact]
    public void Strategy_trades_both_long_and_short_and_closes_cleanly_with_no_faults()
    {
        List<Bar> bars = BuildRegimeBars();
        BacktestResult result = RunBacktest(bars);

        Assert.Empty(result.FaultedStrategies);
        Assert.Equal(bars.Count, result.Iterations);
        Assert.True(result.Trades.LongPositions >= 1, $"Expected >= 1 long position, got {result.Trades.LongPositions}");
        Assert.True(result.Trades.ShortPositions >= 1, $"Expected >= 1 short position, got {result.Trades.ShortPositions}");
        Assert.Equal(0, result.Trades.OpenPositions);
        Assert.True(result.TotalOrders > result.TotalPositions * 2 - 1);
    }

    [Fact]
    public void Strategy_execution_is_strictly_deterministic_across_repeated_runs()
    {
        List<Bar> bars = BuildRegimeBars();
        BacktestResult first = RunBacktest(bars);
        BacktestResult second = RunBacktest(bars);

        Assert.Equal(first.TotalOrders, second.TotalOrders);
        Assert.Equal(first.TotalPositions, second.TotalPositions);
        Assert.Equal(first.Trades.LongPositions, second.Trades.LongPositions);
        Assert.Equal(first.Trades.ShortPositions, second.Trades.ShortPositions);
        Assert.Equal(first.Currencies[0].EndingBalance, second.Currencies[0].EndingBalance);
        Assert.Equal(first.Currencies[0].TotalCommissions, second.Currencies[0].TotalCommissions);
        Assert.Equal(
            first.Fills.Select(f => (f.EventTime, f.Side, f.LastQty, f.LastPx, f.Commission)),
            second.Fills.Select(f => (f.EventTime, f.Side, f.LastQty, f.LastPx, f.Commission)));
    }
}
