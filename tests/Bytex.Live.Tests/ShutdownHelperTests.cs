using Bytex.Core.TradingRuntime;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Timing;
using Bytex.Live.Tests.Support;

namespace Bytex.Live.Tests;

// Why: flattening at shutdown sends real orders. It must touch only the given strategy, only instruments
// with something open, and close positions with reduce-only orders of exactly the open size.
public sealed class ShutdownHelperTests
{
    [Fact]
    public void A_halted_strategy_can_be_flattened_without_permitting_new_entries()
    {
        using Rig rig = new();
        rig.Exec.MarketFillPrice = 30_000m;
        rig.Mine.Submit(rig.Mine.Orders.Market(rig.Btc.Id, OrderSide.Buy, rig.Btc.MakeQuantity(0.75m)));
        rig.TradingRuntime.OrderPolicy.SetTradingState(TradingState.Halted);
        ShutdownHelper.Flatten(rig.Mine, rig.TradingRuntime, cancelOrders: false, closePositions: true);
        Assert.Empty(rig.TradingRuntime.Cache.PositionsOpen());
        Assert.Equal(TradingState.Halted, rig.TradingRuntime.OrderPolicy.TradingState);
        Assert.Equal(OrderStatus.Denied, Rig.RestingBuy(rig.Mine, rig.Btc, 20_000m).Status);
    }

    [Fact]
    public void Cancel_reaches_a_strategy_with_only_a_local_stop()
    {
        using Rig rig = new();
        StopMarketOrder local = rig.Mine.Orders.StopMarket(rig.Btc.Id, OrderSide.Buy, rig.Btc.MakeQuantity(0.1m),
            rig.Btc.MakePrice(35_000m), emulationTrigger: TriggerType.LastPrice);
        rig.Mine.Submit(local);
        Assert.Equal(OrderStatus.Emulated, local.Status);
        ShutdownHelper.Flatten(rig.Mine, rig.TradingRuntime, cancelOrders: true, closePositions: false);
        Assert.Equal(rig.Btc.Id, Assert.Single(rig.Exec.CancelAlls).MarketKey);
        Assert.Equal(OrderStatus.Canceled, local.Status);
    }

    private sealed class Rig : IDisposable
    {
        public Rig(bool compact = false)
        {
            TradingRuntime = new TradingRuntime(new TradingRuntimeConfig { Environment = TradingEnvironment.Live }, new TestClock(UnixNanos.FromSeconds(1_700_000_000)));
            Btc = TestInstruments.BtcUsdt("FAKE");
            Eth = new CurrencyPair(new InstrumentSpec
            {
                Id = new MarketKey(new Symbol("ETHUSDT"), new Venue("FAKE")),
                AssetClass = AssetClass.Crypto,
                InstrumentClass = InstrumentClass.Spot,
                QuoteCurrency = Currencies.USDT,
                BaseCurrency = Currencies.ETH,
                PricePrecision = 2,
                SizePrecision = 4,
                PriceIncrement = new Price(0.01m, 2),
                SizeIncrement = new Quantity(0.0001m, 4),
            });
            TradingRuntime.Cache.AddInstrument(Btc);
            TradingRuntime.Cache.AddInstrument(Eth);
            Exec = new FakeExecutionClient(new ClientId("FAKE-EXEC"), new Venue("FAKE"), TradingRuntime.Services, new Journal());
            TradingRuntime.OrderCoordinator.RegisterClient(Exec);
            Mine = new ProbeStrategy("Mine-001", compact: compact);
            Other = new ProbeStrategy("Other-002");
            TradingRuntime.ModuleHost.AddStrategy(Mine);
            TradingRuntime.ModuleHost.AddStrategy(Other);
            TradingRuntime.Start();
            Exec.ConnectAsync(CancellationToken.None).GetAwaiter().GetResult();
        }

        public TradingRuntime TradingRuntime { get; }

        public CurrencyPair Btc { get; }

        public CurrencyPair Eth { get; }

        public FakeExecutionClient Exec { get; }

        public ProbeStrategy Mine { get; }

        public ProbeStrategy Other { get; }

        public static LimitOrder RestingBuy(ProbeStrategy strategy, Instrument instrument, decimal price)
        {
            LimitOrder order = strategy.Orders.Limit(instrument.Id, OrderSide.Buy, instrument.MakeQuantity(0.1m), instrument.MakePrice(price));
            strategy.Submit(order);
            return order;
        }

        public void Dispose() => TradingRuntime.Dispose();
    }

    [Fact]
    public void Cancel_sends_one_cancel_all_per_instrument_with_open_orders_of_that_strategy_only()
    {
        using Rig rig = new();
        LimitOrder mineBtc1 = Rig.RestingBuy(rig.Mine, rig.Btc, 20_000m);
        LimitOrder mineBtc2 = Rig.RestingBuy(rig.Mine, rig.Btc, 19_000m);
        LimitOrder mineEth = Rig.RestingBuy(rig.Mine, rig.Eth, 1_000m);
        LimitOrder othersBtc = Rig.RestingBuy(rig.Other, rig.Btc, 18_000m);

        ShutdownHelper.Flatten(rig.Mine, rig.TradingRuntime, cancelOrders: true, closePositions: false);

        Assert.Equal(2, rig.Exec.CancelAlls.Count);
        Assert.Equal(new[] { rig.Btc.Id, rig.Eth.Id }.OrderBy(i => i.ToString()), rig.Exec.CancelAlls.Select(c => c.MarketKey).OrderBy(i => i.ToString()));
        Assert.All(rig.Exec.CancelAlls, c => Assert.Equal(rig.Mine.StrategyId, c.StrategyId));
        Assert.All(new[] { mineBtc1, mineBtc2, mineEth }, o => Assert.Equal(OrderStatus.Canceled, o.Status));
        Assert.Equal(OrderStatus.Accepted, othersBtc.Status);
    }

    // A node trading two accounts of one venue (spot and futures of one exchange, say) routes each account's orders
    // with that account's client id. The cancel-all a stop, a halt or a loss limit sends for a strategy's instrument must
    // reach the client those orders work through: the venue's other client cancels that symbol on its own account and
    // leaves these orders working.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Cancel_all_goes_to_the_client_of_the_account_the_orders_work_on(bool lossLimit)
    {
        using Rig rig = new();
        var runtime = rig.TradingRuntime;
        ClientId futuresClient = new("FAKE-FUT");
        FakeExecutionClient second = new(futuresClient, new Venue("FAKE"), runtime.Services, new Journal(), new AccountId("FAKE-FUTURES"));
        runtime.OrderCoordinator.RegisterClient(second);
        second.Start();
        second.ConnectAsync(CancellationToken.None).GetAwaiter().GetResult();
        second.MarketFillPrice = 2_000m;
        rig.Mine.Submit(rig.Mine.Orders.Market(rig.Eth.Id, OrderSide.Buy, rig.Eth.MakeQuantity(1m)), futuresClient);
        LimitOrder resting = rig.Mine.Orders.Limit(rig.Eth.Id, OrderSide.Buy, rig.Eth.MakeQuantity(1m), rig.Eth.MakePrice(1_500m));
        rig.Mine.Submit(resting, futuresClient);
        Assert.Equal(new AccountId("FAKE-FUTURES"), resting.AccountId);

        if (lossLimit)
        {
            runtime.OrderPolicy.SetLimits(new Core.Engines.RiskLimits
            {
                MaxLossPerPeriod = Core.Engines.RiskLimit.Of(new Money(10m, Currencies.USDT)),
                OnLossLimit = Core.Engines.LossLimitBreach.Flatten,
            });
            runtime.MarketDataService.OnData(TestInstruments.Quote(rig.Eth, 2_000m, 2_001m, runtime.Clock.Timestamp));
            runtime.OrderPolicy.WatchOpenLoss();
            runtime.MarketDataService.OnData(TestInstruments.Quote(rig.Eth, 1_900m, 1_901m, runtime.Clock.Timestamp.AddNanos(1)));
            runtime.OrderPolicy.WatchOpenLoss();
        }
        else
        {
            ShutdownHelper.Flatten(rig.Mine, runtime, cancelOrders: true, closePositions: false);
        }

        Assert.Empty(rig.Exec.CancelAlls);
        Assert.Equal(rig.Eth.Id, Assert.Single(second.CancelAlls).MarketKey);
    }

    [Theory]
    [InlineData(OrderSide.Buy, OrderSide.Sell)]
    [InlineData(OrderSide.Sell, OrderSide.Buy)]
    public void Close_submits_a_reduce_only_market_order_on_the_closing_side_for_the_full_open_quantity(OrderSide entry, OrderSide expectedExit)
    {
        using Rig rig = new();
        rig.Exec.MarketFillPrice = 30_000m;
        rig.Mine.Submit(rig.Mine.Orders.Market(rig.Btc.Id, entry, rig.Btc.MakeQuantity(0.75m)));
        Position position = Assert.Single(rig.TradingRuntime.Cache.PositionsOpen(strategyId: rig.Mine.StrategyId));
        int submittedBefore = rig.Exec.Submitted.Count;

        ShutdownHelper.Flatten(rig.Mine, rig.TradingRuntime, cancelOrders: false, closePositions: true);

        SubmitOrder command = Assert.Single(rig.Exec.Submitted.Skip(submittedBefore));
        Assert.Equal(OrderType.Market, command.Order.Type);
        Assert.Equal(expectedExit, command.Order.Side);
        Assert.Equal(0.75m, command.Order.Quantity.Value);
        Assert.True(command.Order.IsReduceOnly);
        Assert.Contains("SHUTDOWN", command.Order.Tags);
        Assert.Equal(position.Id, command.PositionId);
        Assert.Equal(rig.Mine.StrategyId, command.StrategyId);
        Assert.Empty(rig.TradingRuntime.Cache.PositionsOpen(strategyId: rig.Mine.StrategyId));
        Assert.Empty(rig.Exec.CancelAlls);
    }

    [Fact]
    public void Close_does_not_touch_positions_of_other_strategies()
    {
        using Rig rig = new();
        rig.Exec.MarketFillPrice = 30_000m;
        rig.Other.Submit(rig.Other.Orders.Market(rig.Btc.Id, OrderSide.Buy, rig.Btc.MakeQuantity(0.2m)));
        int submittedBefore = rig.Exec.Submitted.Count;

        ShutdownHelper.Flatten(rig.Mine, rig.TradingRuntime, cancelOrders: true, closePositions: true);

        Assert.Equal(submittedBefore, rig.Exec.Submitted.Count);
        Assert.Single(rig.TradingRuntime.Cache.PositionsOpen(strategyId: rig.Other.StrategyId));
    }

    [Fact]
    public void Shutdown_order_ids_do_not_collide_with_ids_the_strategy_already_used()
    {
        using Rig rig = new();
        rig.Exec.MarketFillPrice = 30_000m;
        rig.Mine.Submit(rig.Mine.Orders.Market(rig.Btc.Id, OrderSide.Buy, rig.Btc.MakeQuantity(0.5m)));
        rig.Mine.Submit(rig.Mine.Orders.Market(rig.Btc.Id, OrderSide.Buy, rig.Btc.MakeQuantity(0.5m)));

        ShutdownHelper.Flatten(rig.Mine, rig.TradingRuntime, cancelOrders: false, closePositions: true);

        List<ClientOrderId> ids = rig.Exec.Submitted.Select(s => s.Order.ClientOrderId).ToList();
        Assert.Equal(3, ids.Count);
        Assert.Equal(3, ids.Distinct().Count());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Shutdown_obeys_the_strategy_tag_and_compact_identifier_format(bool lossLimit)
    {
        using Rig rig = new(compact: true);
        rig.Exec.MarketFillPrice = 30000m;
        rig.Mine.Submit(rig.Mine.Orders.Market(rig.Btc.Id, OrderSide.Buy, rig.Btc.MakeQuantity(.25m)));
        if (lossLimit)
        {
            var runtime = rig.TradingRuntime;
            runtime.OrderPolicy.SetLimits(new Core.Engines.RiskLimits
            {
                MaxLossPerPeriod = Core.Engines.RiskLimit.Of(new Money(10m, Currencies.USDT)),
                OnLossLimit = Core.Engines.LossLimitBreach.Flatten,
            });
            runtime.MarketDataService.OnData(TestInstruments.Quote(rig.Btc, 30000m, 30001m, runtime.Clock.Timestamp));
            runtime.OrderPolicy.WatchOpenLoss();
            runtime.MarketDataService.OnData(TestInstruments.Quote(rig.Btc, 29000m, 29001m, runtime.Clock.Timestamp.AddNanos(1)));
            runtime.OrderPolicy.WatchOpenLoss();
        }
        else
        {
            ShutdownHelper.Flatten(rig.Mine, rig.TradingRuntime, false, true);
        }
        var close = Assert.Single(rig.Exec.Submitted, c => c.Order.IsReduceOnly).Order;
        Assert.Equal(rig.Mine.StrategyId, close.StrategyId);
        Assert.DoesNotContain("-", close.ClientOrderId.Value, StringComparison.Ordinal);
        Assert.Contains("CPT", close.ClientOrderId.Value, StringComparison.Ordinal);
        Assert.Empty(rig.TradingRuntime.Cache.PositionsOpen());
    }
}
