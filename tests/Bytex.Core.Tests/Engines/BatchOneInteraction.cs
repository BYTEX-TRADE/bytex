using Bytex.Core.Adapters;
using Bytex.Core.Engines;
using Bytex.Core.Messaging;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Model.Reports;
using Bytex.Core.Serialization;
using Bytex.Core.Tests.Support;
using Bytex.Core.Trading;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bytex.Core.Tests.Engines;

public sealed class BatchOneInteraction
{
    [Fact]
    public void QuoteConversionAndContractValueSurviveEventReplay()
    {
        var order = TestOrders.Market("budget-replay", TestIds.BtcUsdt, OrderSide.Buy, "100", quoteQuantity: true);
        var update = TestEvents.Updated(order, "2.000") with { QuantityInBase = true };
        var fill = TestEvents.Filled(order, "replay", "1.000", "50.00") with { QuotePerUnit = 12.5m };
        Assert.Equal(update, BytexJson.Deserialize<OrderUpdated>(BytexJson.Serialize(update)));
        Assert.Equal(fill, BytexJson.Deserialize<OrderFilled>(BytexJson.Serialize(fill)));
    }

    [Fact]
    public void FractionalQuoteRemainderAndAlreadyConvertedFillStayInTheirOwnUnits()
    {
        ExecHarness h = new();
        var budget = h.SubmitAndAccept(TestOrders.Market("budget", TestIds.BtcUsdt, OrderSide.Buy, "100", quoteQuantity: true));
        h.Client.EmitFilled(budget, "a", "1", "99.75");
        Assert.Equal(0.25m, budget.LeavesQuantity.Value);
        h.Client.EmitFilled(budget, "b", "0.01", "25.00");
        Assert.Equal(OrderStatus.Filled, budget.Status);

        var converted = h.SubmitAndAccept(TestOrders.Market("converted", TestIds.BtcUsdt, OrderSide.Buy, "100", quoteQuantity: true));
        h.Engine.Process(TestEvents.Updated(converted, "2.000") with { QuantityInBase = true });
        h.Client.EmitFilled(converted, "c", "1", "50");
        Assert.Equal(1m, converted.LeavesQuantity.Value);
        Assert.Equal(OrderStatus.PartiallyFilled, converted.Status);
        h.Client.EmitFilled(converted, "d", "1", "50");
        Assert.Equal(OrderStatus.Filled, converted.Status);
    }

    [Theory]
    [InlineData(true, TradingState.Reducing)]
    [InlineData(false, TradingState.Reducing)]
    [InlineData(true, TradingState.Halted)]
    [InlineData(false, TradingState.Halted)]
    public void ReversalOnSharedRouterHonorsCurrentRestrictions(bool explicitly, TradingState state)
    {
        ExecHarness h = new(registerClient: explicitly);
        RecordingExecutionClient owner = new(h.Services, new Venue("MULTI"));
        h.Engine.RegisterDefaultClient(owner);
        var policy = new OrderPolicy(h.Bus, h.Cache, h.Portfolio);
        policy.Initialize(h.Clock, NullLoggerFactory.Instance);
        var market = TestIds.BtcUsdt;
        ClientId? route = explicitly ? owner.ClientId : null;
        var initial = TestOrders.Market("long", market, OrderSide.Buy, "2.000");
        h.Submit(initial, clientId: route);
        owner.EmitSubmitted(initial);
        owner.EmitFilled(initial, "one", "2.000", "100.00");
        OrderFactory factory = new(TestIds.ModuleHost, TestIds.Strategy, h.Clock);
        var bracket = factory.BracketOrder(market, OrderSide.Sell, Quantity.Parse("3.000"), Price.Parse("110.00"), Price.Parse("90.00"));
        h.Engine.Execute(new SubmitOrderList(TestIds.ModuleHost, TestIds.Strategy, bracket, null, null, route, Guid.NewGuid(), h.Clock.Timestamp));
        owner.EmitSubmitted(bracket.First);
        policy.SetTradingState(state);
        owner.EmitFilled(bracket.First, "flip", "3.000", "100.00");
        owner.EmitFilled(bracket.First, "flip", "3.000", "100.00");
        Assert.Empty(h.Client.Commands);
        var inventory = Assert.Single(h.Cache.PositionsOpen());
        Assert.Equal(-1m, inventory.SignedQuantity);
        var exits = owner.Received<SubmitOrder>().Where(c => c.Order.ParentOrderId != null).ToList();
        Assert.Equal(state == TradingState.Halted ? 0 : 2, exits.Count);
        Assert.All(exits, exit =>
        {
            Assert.Equal(inventory.Id, exit.PositionId);
            Assert.Equal(1m, exit.Order.Quantity.Value);
            Assert.True(exit.Order.IsReduceOnly);
        });
    }

    [Fact]
    public void ReleasedChildrenAreReassessedWithoutReopeningAdmissionForDuplicateLists()
    {
        using TradingRuntimeHarness h = new();
        var owner = h.StartWithStrategy();
        var list = owner.Factory.BracketOrder(TestIds.BtcUsdt, OrderSide.Buy, Quantity.Parse("1.000"),
            Price.Parse("90.00"), Price.Parse("110.00"));
        owner.DoSubmitList(list);
        h.Client.EmitSubmitted(list.First);
        h.TradingRuntime.OrderPolicy.SetTradingState(TradingState.Reducing);
        h.Client.EmitFilled(list.First, "opening", "1.000", "100.00");
        Assert.Equal(3, h.Client.Received<SubmitOrder>().Count());
        h.TradingRuntime.OrderPolicy.SetTradingState(TradingState.Active);
        h.TradingRuntime.OrderPolicy.Execute(new SubmitOrderList(TestIds.ModuleHost, TestIds.Strategy, list,
            null, null, null, Guid.NewGuid(), h.Clock.Timestamp));
        Assert.Equal(3, h.Client.Received<SubmitOrder>().Count());
    }

    [Fact]
    public void ShutdownBlocksNextSliceAndTriggerButAllowsBoundCloseAfterPartialFill()
    {
        using TradingRuntimeHarness h = new();
        var run = h.TradingRuntime;
        var twap = new TwapSchedule(new TwapScheduleConfig { Horizon = TimeSpan.FromSeconds(6), Interval = TimeSpan.FromSeconds(2) });
        run.ModuleHost.AddOrderSchedule(twap);
        var strategy = h.StartWithStrategy();
        var market = TestIds.BtcUsdt;
        var armed = strategy.Factory.StopMarket(market, OrderSide.Buy, Quantity.Parse("1.000"), Price.Parse("120.00"),
            emulationTrigger: TriggerType.LastPrice);
        strategy.DoSubmit(armed);
        var parent = strategy.Factory.Market(market, OrderSide.Buy, Quantity.Parse("6.000"), orderScheduleId: twap.OrderScheduleId);
        strategy.DoSubmit(parent);
        var slice = Assert.Single(h.Client.Received<SubmitOrder>()).Order;
        h.Client.EmitSubmitted(slice);
        strategy.DoCancel(slice);
        var now = h.Clock.Timestamp;
        run.OrderCoordinator.Process(new OrderCancelRejected(slice.ModuleHostId, slice.StrategyId, market, slice.ClientOrderId, null,
            h.Client.AccountId, "waiting for submission", Guid.NewGuid(), now, now));
        run.OrderCoordinator.BeginShutdown();
        h.Client.EmitFilled(slice, "partial", "1.000", "100.00");
        Assert.Equal(2, h.Client.Received<CancelOrder>().Count());
        h.Client.EmitCanceled(slice);
        run.MarketDataService.OnData(new TradeTick(market, Price.Parse("122.00"), Quantity.Parse("1.000"), AggressorSide.Buyer,
            new TradeId("crossing"), now, now));
        Assert.Equal(OrderStatus.Denied, h.Cache.Order(armed.ClientOrderId)!.Status);
        strategy.DoCancelAll(market);
        foreach (var timer in h.Clock.AdvanceTime(now.Add(TimeSpan.FromSeconds(10))))
        {
            timer.Handle();
        }

        Assert.Empty(twap.Working);
        Assert.Single(h.Client.Received<SubmitOrder>());
        var lot = Assert.Single(h.Cache.PositionsOpen());
        var close = strategy.Factory.Market(market, OrderSide.Sell, lot.Quantity, reduceOnly: true);
        strategy.DoSubmit(close, lot.Id);
        Assert.Equal(close, h.Client.Received<SubmitOrder>().Last().Order);
        h.Client.EmitSubmitted(close);
        h.Client.EmitFilled(close, "liquidation", "1.000", "122.00");
        Assert.Empty(h.Cache.PositionsOpen());
    }
    [Fact]
    public void ShutdownStillPlacesBracketExitsAfterPartialEntryFill()
    {
        using TradingRuntimeHarness h = new();
        var strategy = h.StartWithStrategy();
        var list = strategy.Factory.BracketOrder(TestIds.BtcUsdt, OrderSide.Buy, Quantity.Parse("1.000"),
            Price.Parse("90.00"), Price.Parse("110.00"), Price.Parse("100.00"), entryType: OrderType.Limit);
        strategy.DoSubmitList(list);
        h.Client.EmitSubmitted(list.First);
        h.Client.EmitAccepted(list.First, "V-entry");
        h.TradingRuntime.OrderCoordinator.BeginShutdown();
        h.Client.EmitFilled(list.First, "partial", "0.400", "100.00");

        var exits = list.Orders.Where(o => o.ParentOrderId == list.First.ClientOrderId).ToList();
        Assert.Equal(2, exits.Count);
        Assert.All(exits, exit => Assert.Null(exit.Events.OfType<OrderDenied>().FirstOrDefault()?.Reason));
        Assert.Equal(2, h.Client.Received<SubmitOrder>().Count(c => c.Order.ParentOrderId == list.First.ClientOrderId));
    }
}
