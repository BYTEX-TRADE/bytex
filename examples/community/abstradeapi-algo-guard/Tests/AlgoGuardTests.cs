using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Xunit;

namespace Abstradeapi.AlgoGuard.Tests;

public sealed class AlgoGuardTests
{
    private static readonly MarketKey Market = MarketKey.Parse("bx-market:v2/BINANCE/BTCUSDT");
    private static readonly CandleSeries Series = CandleSeries.Parse("bx-candle:v2/BINANCE/BTCUSDT/minute/1/last/provider");

    private static Instrument Btc() => new CurrencyPair(new InstrumentSpec
    {
        Id = Market,
        RawSymbol = new Symbol("BTCUSDT"),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Spot,
        BaseCurrency = Currencies.BTC,
        QuoteCurrency = Currencies.USDT,
        SettlementCurrency = Currencies.USDT,
        PricePrecision = 2,
        SizePrecision = 5,
        PriceIncrement = new Price(0.01m, 2),
        SizeIncrement = new Quantity(0.00001m, 5),
        MakerFee = 0.001m,
        TakerFee = 0.001m,
    });

    private static Bar MakeBar(int index, decimal open, decimal high, decimal low, decimal close)
    {
        UnixNanos at = new(1_735_689_600_000_000_000L + (index * TimeSpan.TicksPerMinute * UnixNanos.NanosPerTick));
        return new Bar(Series, new Price(open, 2), new Price(high, 2), new Price(low, 2), new Price(close, 2), new Quantity(100_000m, 5), at, at);
    }

    private static BacktestEngine NewEngine()
    {
        BacktestEngine engine = new(new BacktestEngineConfig { RunId = "algoguard-test", StopOnRuntimeModuleFault = true });
        engine.AddInstrument(Btc());
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Market.Venue,
            OmsType = OmsType.Netting,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(100_000m, Currencies.USDT), new Money(10m, Currencies.BTC)],
            BarExecution = BarExecutionMode.OhlcPath,
        });
        return engine;
    }

    /// <summary>Quiet range followed by one close above the channel, then a run-up.</summary>
    private static Bar[] BreakoutBars(int extra)
    {
        List<Bar> bars = [];
        for (int i = 0; i < 60; i++)
        {
            bars.Add(MakeBar(bars.Count, 100m, 101m, 99m, 100m));
        }

        bars.Add(MakeBar(bars.Count, 100m, 103m, 100m, 103m)); // close above the 40-bar high of 101
        for (int i = 0; i < extra; i++)
        {
            decimal p = 103m + (i * 0.5m);
            bars.Add(MakeBar(bars.Count, p, p + 1m, p - 1m, p + 0.5m));
        }

        return [.. bars];
    }

    [Fact]
    public void A_breakout_enters_in_slices_and_attaches_reduce_only_exits()
    {
        using BacktestEngine engine = NewEngine();
        engine.AddData(BreakoutBars(40).Cast<IData>());
        AlgoGuardBreakout strategy = new(new AlgoGuardBreakoutConfig
        {
            StrategyId = new StrategyId("AlgoGuard-001"),
            MarketKey = Market,
            CandleSeries = Series,
            EntryHorizon = TimeSpan.FromMinutes(20),
            EntryInterval = TimeSpan.FromMinutes(10),
            MaxSlippageBps = 500m,
            RiskPercent = 1m,
        });
        engine.AddStrategy(strategy);
        engine.Run();

        BacktestResult result = engine.GetResult();
        Order? parent = engine.TradingRuntime.Cache.Orders().FirstOrDefault(o => o.Tags.Contains("ALGO_GUARD_ENTRY"));
        IReadOnlyList<Order> slices = parent is null ? [] : engine.TradingRuntime.Cache.OrdersForExecSpawn(parent.ClientOrderId);

        Assert.Empty(result.FaultedStrategies);
        Assert.NotNull(parent);
        Assert.NotEmpty(slices);
        Assert.All(slices, s => Assert.Equal(parent!.ClientOrderId, s.ExecSpawnId));
        Assert.All(slices, s => Assert.True(s.Quantity.Value > 0m));
        Assert.Equal(parent!.Quantity.Value, slices.Sum(s => s.Quantity.Value));
        Assert.True(strategy.Entries >= 1);

        Assert.Contains(engine.TradingRuntime.Cache.Orders(), o => o.Tags.Contains("ALGO_GUARD_STOP") && o.IsReduceOnly);
        Assert.Contains(engine.TradingRuntime.Cache.Orders(), o => o.Tags.Contains("ALGO_GUARD_TP") && o.IsReduceOnly);
    }

    [Fact]
    public void The_breaker_pulls_the_rest_of_the_entry_when_the_price_runs_away()
    {
        List<Bar> bars = [];
        for (int i = 0; i < 60; i++)
        {
            bars.Add(MakeBar(bars.Count, 100m, 101m, 99m, 100m));
        }

        // Close above the range, then a steep rise of 3% a bar for an hour: the filled average drifts well past 100 bps.
        bars.Add(MakeBar(bars.Count, 100m, 103m, 100m, 103m));
        decimal price = 103m;
        for (int i = 0; i < 30; i++)
        {
            price *= 1.03m;
            bars.Add(MakeBar(bars.Count, price / 1.03m, price + 0.5m, price / 1.03m - 0.5m, price));
        }

        using BacktestEngine engine = NewEngine();
        engine.AddData(bars.Cast<IData>());
        AlgoGuardBreakout strategy = new(new AlgoGuardBreakoutConfig
        {
            StrategyId = new StrategyId("AlgoGuard-004"),
            MarketKey = Market,
            CandleSeries = Series,
            EntryHorizon = TimeSpan.FromMinutes(30),
            EntryInterval = TimeSpan.FromMinutes(10),
            MaxSlippageBps = 100m,
        });
        engine.AddStrategy(strategy);
        engine.Run();

        Assert.Empty(engine.GetResult().FaultedStrategies);
        Assert.True(strategy.Halts >= 1, "the breaker should have tripped on a 3% per bar run-up");
        IReadOnlyList<Order> parents = [.. engine.TradingRuntime.Cache.Orders().Where(o => o.Tags.Contains("ALGO_GUARD_ENTRY"))];
        Assert.True(parents.Count > 0);
        Assert.All(parents, p => Assert.Equal(OrderStatus.Canceled, p.Status));
        Assert.Contains(engine.TradingRuntime.Cache.Orders(), o => o.Tags.Contains("ALGO_GUARD_STOP") || o.Tags.Contains("ALGO_GUARD_TP"));
    }

    [Fact]
    public void A_quiet_market_with_no_breakout_is_not_traded()
    {
        List<Bar> bars = [.. Enumerable.Range(0, 120).Select(i => MakeBar(i, 100m, 101m, 99m, 100m))];
        using BacktestEngine engine = NewEngine();
        engine.AddData(bars.Cast<IData>());
        AlgoGuardBreakout strategy = new(new AlgoGuardBreakoutConfig
        {
            StrategyId = new StrategyId("AlgoGuard-002"),
            MarketKey = Market,
            CandleSeries = Series,
        });
        engine.AddStrategy(strategy);
        engine.Run();

        Assert.Equal(0, engine.GetResult().Trades.TotalPositions);
    }

    [Fact]
    public void The_same_run_twice_gives_the_same_fills()
    {
        static string Run()
        {
            using BacktestEngine engine = NewEngine();
            engine.AddData(BreakoutBars(40).Cast<IData>());
            engine.AddStrategy(new AlgoGuardBreakout(new AlgoGuardBreakoutConfig
            {
                StrategyId = new StrategyId("AlgoGuard-003"),
                MarketKey = Market,
                CandleSeries = Series,
                EntryHorizon = TimeSpan.FromMinutes(20),
                EntryInterval = TimeSpan.FromMinutes(10),
                MaxSlippageBps = 500m,
            }));
            engine.Run();
            return string.Join(" | ", engine.GetResult().Fills.Select(f => $"{f.ClientOrderId} {f.Side} {f.LastQty} {f.LastPx}"));
        }

        Assert.Equal(Run(), Run());
    }
}
