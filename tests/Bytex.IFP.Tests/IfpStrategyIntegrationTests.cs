using Bytex.Backtest;
using Bytex.Community.IFP;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.TradingRuntime;

namespace Bytex.IFP.Tests;

public sealed class IfpStrategyIntegrationTests
{
    private static readonly Venue Sim = new("IFPSIM");
    private static readonly MarketKey Market = new(new Symbol("BTCUSDT-PERP"), Sim);
    private static readonly CandleSeries H1 = new(Market, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));

    [Fact]
    public void Warmup_and_revision_bars_do_not_advance_completed_indicator_stream()
    {
        using BacktestEngine engine = NewEngine(out IfpStrategy strategy, out _);
        List<IData> data = [];
        for (int i = 0; i < 30; i++)
        {
            Bar completed = Bar(i, 100m, 102m, 98m, 100m);
            data.Add(completed with { IsRevision = true });
            data.Add(completed);
        }
        data.Add(Bar(29, 100m, 102m, 98m, 100m)); // duplicate final update for the same candle
        engine.AddData(data);
        engine.Run();

        Assert.Equal(30, strategy.CompletedBarsProcessed);
        Assert.Equal(0, strategy.EntryOrdersSubmitted);
        Assert.Contains(IfpSignalRejection.IchimokuWarmingUp, strategy.LastSignal!.LongRejections);
    }

    [Fact]
    public void Confirmed_long_submits_one_sized_bracket_and_take_profit_closes_it()
    {
        using BacktestEngine engine = NewEngine(out IfpStrategy strategy, out CryptoPerpetual instrument);
        List<IData> data = BullishSetup();
        engine.AddData(data);
        engine.Run(streaming: true);
        Assert.True(strategy.LastSignal?.Signal == IfpSignal.Long,
            $"Expected a long on the synthetic pullback, saw {strategy.LastSignal?.Signal}; long reasons: {string.Join(",", strategy.LastSignal?.LongRejections ?? [])}");
        Assert.True(strategy.EntryOrdersSubmitted == 1, strategy.LastEntrySkipReason ?? "No entry skip reason was recorded.");

        data = [Bar(65, 150m, 161m, 150m, 160m)]; // duplicate completed candle cannot create another order
        data.Add(Bar(66, 160m, 165m, 155m, 160m));
        data.Add(Bar(67, 160m, 450m, 160m, 400m)); // crosses the 2R take-profit
        data.Add(Bar(68, 400m, 405m, 390m, 400m));
        engine.AddData(data);
        engine.Run();

        Assert.True(strategy.EntryOrdersSubmitted == 1,
            $"Expected one entry, saw count {strategy.EntryOrdersSubmitted} and signal {strategy.LastSignal?.Signal}; long reasons: {string.Join(",", strategy.LastSignal?.LongRejections ?? [])}; short reasons: {string.Join(",", strategy.LastSignal?.ShortRejections ?? [])}");
        OrderList bracket = Assert.Single(engine.Cache.OrderLists(strategyId: strategy.StrategyId));
        Assert.Equal(OrderStatus.Filled, bracket.Orders[0].Status);
        Assert.Equal(OrderStatus.Canceled, bracket.Orders[1].Status);
        Assert.Equal(OrderStatus.Filled, bracket.Orders[2].Status);
        Assert.True(engine.Cache.PositionsOpen(marketKey: Market, strategyId: strategy.StrategyId).Count == 0);

        Quantity expected = RiskSizer.Calculate(instrument, new(100_000m, Currencies.USDT), Money.Zero(Currencies.USDT),
            instrument.MakePrice(160m), bracket.Orders[1].TriggerPrice!.Value, isLong: true, estimatedFeeRate: instrument.TakerFee)!.Value;
        Assert.Equal(expected, bracket.Orders[0].Quantity);
    }

    private static BacktestEngine NewEngine(out IfpStrategy strategy, out CryptoPerpetual instrument)
    {
        instrument = new CryptoPerpetual(new InstrumentSpec
        {
            Id = Market,
            AssetClass = AssetClass.Crypto,
            InstrumentClass = InstrumentClass.Swap,
            QuoteCurrency = Currencies.USDT,
            BaseCurrency = Currencies.BTC,
            SettlementCurrency = Currencies.USDT,
            PricePrecision = 1,
            SizePrecision = 3,
            PriceIncrement = new Price(0.1m, 1),
            SizeIncrement = new Quantity(0.001m, 3),
            Multiplier = new Quantity(1m, 0),
            MarginInit = 0.05m,
            MarginMaint = 0.025m,
            TakerFee = 0.0005m,
        });
        BacktestEngine engine = new(new BacktestEngineConfig
        {
            RunId = Guid.NewGuid().ToString("N"),
            TradingRuntime = new TradingRuntimeConfig { Environment = TradingEnvironment.Backtest, LoadState = false, SaveState = false },
        });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Sim,
            AccountType = AccountType.Margin,
            StartingBalances = [new Money(100_000m, Currencies.USDT)],
            SupportContingentOrders = true,
        });
        strategy = new IfpStrategy(new IfpStrategyConfig
        {
            MarketKey = Market,
            CandleSeries = H1,
            StrategyId = new StrategyId("Ifp-Integration"),
        });
        engine.AddStrategy(strategy);
        return engine;
    }

    private static List<IData> BullishSetup()
    {
        List<IData> bars = [];
        for (int i = 0; i < 52; i++) bars.Add(Bar(i, 100m, 102m, 98m, 100m));
        bars.Add(Bar(52, 100m, 105m, 90m, 100m));
        bars.Add(Bar(53, 100m, 133m, 110m, 130m));
        bars.Add(Bar(54, 130m, 163m, 125m, 160m));
        bars.Add(Bar(55, 160m, 193m, 155m, 190m));
        bars.Add(Bar(56, 190m, 223m, 185m, 220m));
        bars.Add(Bar(57, 220m, 253m, 215m, 250m));
        bars.Add(Bar(58, 250m, 273m, 245m, 270m));
        bars.Add(Bar(59, 270m, 299m, 265m, 290m));
        bars.Add(Bar(60, 290m, 300m, 285m, 290m));
        bars.Add(Bar(61, 290m, 290m, 135m, 140m));
        bars.Add(Bar(62, 140m, 150m, 135m, 145m));
        bars.Add(Bar(63, 145m, 155m, 140m, 150m));
        bars.Add(Bar(64, 150m, 159m, 145m, 150m));
        bars.Add(Bar(65, 150m, 161m, 150m, 160m));
        return bars;
    }

    private static Bar Bar(int index, decimal open, decimal high, decimal low, decimal close)
    {
        UnixNanos time = UnixNanos.FromSeconds(1_700_000_000L + index * 3_600L);
        return new Bar(H1, new Price(open, 1), new Price(high, 1), new Price(low, 1), new Price(close, 1),
            new Quantity(100m, 3), time, time);
    }
}
