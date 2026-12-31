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
using Bytex.Core.Tests.Support;
using Bytex.Core.Trading;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bytex.Core.Tests.Engines;

public sealed class BatchOneExecution
{
    private static readonly MarketKey Market = TestIds.BtcUsdt;
    private static readonly UnixNanos Now = TestOrders.T0;

    private static OrderList Bracket(ExecHarness h, OrderSide side = OrderSide.Buy, string size = "1.000") =>
        new OrderFactory(TestIds.ModuleHost, TestIds.Strategy, h.Clock)
            .BracketOrder(Market, side, Quantity.Parse(size), Price.Parse(side == OrderSide.Buy ? "90.00" : "110.00"),
                Price.Parse(side == OrderSide.Buy ? "110.00" : "90.00"));

    private static void Send(ExecHarness h, OrderList list, ClientId? client = null, OrderScheduleId? schedule = null) =>
        h.Engine.Execute(new SubmitOrderList(TestIds.ModuleHost, TestIds.Strategy, list, null, schedule, client, Guid.NewGuid(), Now));

    private static void Cancel(ExecHarness h, Order order) =>
        h.Engine.Execute(new CancelOrder(order.ModuleHostId, order.StrategyId, Market, order.ClientOrderId, order.VenueOrderId, null, Guid.NewGuid(), Now));

    private static OrderPolicy Policy(ExecHarness h)
    {
        OrderPolicy policy = new(h.Bus, h.Cache, h.Portfolio);
        policy.Initialize(h.Clock, NullLoggerFactory.Instance);
        return policy;
    }

    [Fact]
    public void Issue4472_OnlyTheReversedLotReceivesProtection()
    {
        ExecHarness h = new();
        var original = h.FillMarket("first", OrderSide.Buy, "2", "100");
        var list = Bracket(h, OrderSide.Sell, "3.000");
        Send(h, list);
        h.Client.EmitSubmitted(list.First);
        h.Client.EmitFilled(list.First, "reverse", "3.000", "102.00");
        var exposure = Assert.Single(h.Cache.PositionsOpen());
        Assert.Equal(-1m, exposure.SignedQuantity);
        Assert.NotEqual(original.PositionId, exposure.Id);
        var exits = h.Client.Received<SubmitOrder>().Where(c => c.Order.ParentOrderId != null).ToArray();
        Assert.Equal(2, exits.Length);
        Assert.All(exits, c =>
        {
            Assert.Equal(exposure.Id, c.PositionId);
            Assert.Equal(1m, c.Order.Quantity.Value);
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Issue4513_RouterOwnsExitsAcrossVenues(bool explicitly)
    {
        ExecHarness h = new(registerClient: explicitly);
        RecordingExecutionClient router = new(h.Services, new Venue("ROUTER"));
        h.Engine.RegisterDefaultClient(router);
        var list = Bracket(h);
        Send(h, list, explicitly ? router.ClientId : null);
        router.EmitSubmitted(list.First);
        router.EmitFilled(list.First, "opening", "1.000", "101.00");
        router.EmitFilled(list.First, "opening", "1.000", "101.00");
        Assert.Empty(h.Client.Commands);
        Assert.Equal(3, router.Commands.Count);
        Assert.All(router.Received<SubmitOrder>().Skip(1), exit => Assert.Equal(list.First.PositionId, exit.PositionId));
        Assert.Equal(0, h.Engine.ReconciliationFailures);
    }

    [Theory]
    [InlineData(false, TradingState.Halted)]
    [InlineData(true, TradingState.Halted)]
    [InlineData(false, TradingState.Reducing)]
    [InlineData(true, TradingState.Reducing)]
    public void Issue5465_ChildrenAreAssessedAtDispatch(bool scheduled, TradingState state)
    {
        ExecHarness h = new();
        var policy = Policy(h);
        var list = Bracket(h);
        OrderScheduleId schedule = new("ONE");
        h.Engine.RegisterOrderSchedule(schedule, cmd => h.Engine.Execute(((SubmitOrder)cmd) with { OrderScheduleId = null }));
        Send(h, list, schedule: scheduled ? schedule : null);
        h.Client.EmitSubmitted(list.First);
        policy.SetTradingState(state);
        h.Client.EmitFilled(list.First, "t", "1.000", "100.00");
        Assert.Equal(state == TradingState.Halted ? 1 : 3, h.Client.Commands.Count);
        Assert.All(list.Orders.Skip(1), child => Assert.Equal(state == TradingState.Halted, child.Status == OrderStatus.Denied));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Issue4555_CancelDormantLeg(bool sweep)
    {
        ExecHarness h = new();
        var list = Bracket(h);
        Send(h, list);
        var dormant = list.Orders[1];
        if (sweep)
        {
            h.Engine.Execute(new CancelAllOrders(TestIds.ModuleHost, TestIds.Strategy, Market, null, null, Guid.NewGuid(), Now));
        }
        else
        {
            Cancel(h, dormant);
        }
        Assert.Equal(OrderStatus.Canceled, dormant.Status);
        Assert.DoesNotContain(h.Client.Received<CancelOrder>(), c => c.ClientOrderId == dormant.ClientOrderId);
        h.Client.EmitSubmitted(list.First);
        h.Client.EmitFilled(list.First, "t", "1.000", "100.00");
        Assert.DoesNotContain(h.Client.Received<SubmitOrder>(), c => c.Order == dormant);
    }

    [Fact]
    public void Issue3684_AmendmentRequiresOwnership()
    {
        ExecHarness h = new();
        var o = h.SubmitAndAccept(TestOrders.Limit("maker", Market, OrderSide.Buy, "1", "99"));
        ModifyOrder change = new(o.ModuleHostId, o.StrategyId, Market, o.ClientOrderId, o.VenueOrderId, null,
            Price.Parse("98"), null, null, Guid.NewGuid(), Now);
        h.Engine.Execute(change with { StrategyId = new StrategyId("FOREIGN-003") });
        h.Engine.Execute(change);
        Assert.Equal(change, Assert.Single(h.Client.Received<ModifyOrder>()));
    }

    [Fact]
    public void Issue4420_ExplicitUnknownIdCannotUseEitherDefault()
    {
        ExecHarness h = new();
        var data = new MarketDataService(h.Bus, h.Cache);
        var source = new RecordingDataClient(h.Services, TestIds.Binance);
        data.RegisterDefaultClient(source);
        h.Engine.RegisterDefaultClient(h.Client);
        ClientId missing = new("missing");
        var order = TestOrders.Market("unsafe", Market, OrderSide.Buy, "1");
        h.Submit(order, clientId: missing);
        Assert.Null(data.ClientFor(missing, TestIds.Binance));
        Assert.Equal(OrderStatus.Denied, order.Status);
        Assert.Empty(h.Client.Commands);
        Assert.Same(h.Client, h.Engine.ClientFor(null, TestIds.Binance));
        Assert.Same(source, data.ClientFor(null, TestIds.Binance));
    }

    [Fact]
    public void Issue3973_TwoAccountsKeepIndependentInventory()
    {
        ExecHarness h = new();
        var original = h.FillMarket("orig", OrderSide.Buy, "2", "100");
        var other = TestOrders.Market("other", Market, OrderSide.Sell, "1");
        AccountId second = new("BINANCE-002");
        h.Cache.AddOrder(other);
        h.Engine.Process(TestEvents.Submitted(other) with { AccountId = second });
        h.Engine.Process(TestEvents.Filled(other, "other-fill", "1", "99") with { AccountId = second });
        Assert.Equal(2, h.Cache.PositionsOpen().Count);
        Assert.Equal(2m, h.Cache.Position(original.PositionId!.Value)!.SignedQuantity);
        Assert.Equal(-1m, h.Cache.Position(other.PositionId!.Value)!.SignedQuantity);
    }

    [Fact]
    public void Issue3975_ExplicitClientDeterminesHedgeMode()
    {
        ExecHarness h = new();
        RecordingExecutionClient hedge = new(h.Services, TestIds.Binance, OmsType.Hedging, "second");
        h.Engine.RegisterClient(hedge);
        var order = TestOrders.Market("hedge", Market, OrderSide.Buy, "2");
        h.Submit(order, clientId: hedge.ClientId);
        hedge.EmitSubmitted(order);
        PositionId venueLot = new("position-567");
        h.Engine.Process(TestEvents.Filled(order, "t", "2", "99", positionId: venueLot));
        Assert.Equal(venueLot, order.PositionId);
    }

    [Fact]
    public void Issue4210_RestartWithinSecondSkipsOccupiedIdentity()
    {
        ExecHarness old = new(clientOms: OmsType.Hedging);
        var first = old.FillMarket("old-lot", OrderSide.Buy, "1", "100");
        ExecHarness current = new(clientOms: OmsType.Hedging);
        current.Cache.AddPosition(Assert.Single(old.Cache.PositionsOpen()));
        var second = current.FillMarket("fresh-lot", OrderSide.Buy, "2", "101");
        Assert.NotEqual(first.PositionId, second.PositionId);
        Assert.Equal(1m, Assert.Single(old.Cache.PositionsOpen()).SignedQuantity);
    }

    [Fact]
    public void Issue5938_AmendmentFailureDoesNotAcknowledgeSubmission()
    {
        ExecHarness h = new();
        var o = TestOrders.Limit("delayed", Market, OrderSide.Buy, "1", "99");
        h.Submit(o);
        h.Engine.Process(new OrderModifyRejected(o.ModuleHostId, o.StrategyId, Market, o.ClientOrderId,
            null, null, "unknown", Guid.NewGuid(), Now, Now));
        Cancel(h, o);
        Assert.False(o.IsClosed);
        Assert.Equal(o.ClientOrderId, Assert.Single(h.Client.Received<CancelOrder>()).ClientOrderId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Issue5882_FirstEvidenceOfWorkingRemainderRetriesCancel(bool triggered)
    {
        ExecHarness h = new();
        var o = TestOrders.StopMarket("race", Market, OrderSide.Buy, "2", "110");
        h.Submit(o);
        h.Client.EmitSubmitted(o);
        Cancel(h, o);
        h.Engine.Process(new OrderCancelRejected(o.ModuleHostId, o.StrategyId, Market, o.ClientOrderId,
            null, h.Client.AccountId, "not arrived", Guid.NewGuid(), Now, Now));
        if (triggered)
        {
            h.Engine.Process(new OrderTriggered(o.ModuleHostId, o.StrategyId, Market, o.ClientOrderId,
                new VenueOrderId("trigger"), h.Client.AccountId, Guid.NewGuid(), Now, Now));
        }
        else
        {
            h.Client.EmitFilled(o, "partial", "1", "111");
        }
        Assert.Equal(2, h.Client.Received<CancelOrder>().Count());
        Assert.Equal(o.VenueOrderId, h.Client.Received<CancelOrder>().Last().VenueOrderId);
    }

    [Fact]
    public void Issue5816_OldLegFillDoesNotRewindVenueId()
    {
        ExecHarness h = new();
        var o = h.SubmitAndAccept(TestOrders.Limit("roll", Market, OrderSide.Buy, "3", "100"));
        var oldId = o.VenueOrderId;
        VenueOrderId current = new("replacement");
        h.Engine.Process(TestEvents.Updated(o, "3") with { VenueOrderId = current });
        var late = TestEvents.Filled(o, "late", "1", "100") with { VenueOrderId = oldId };
        h.Engine.Process(late);
        h.Engine.Process(late);
        Cancel(h, o);
        Assert.Equal(1m, o.FilledQuantity.Value);
        Assert.Equal(current, Assert.Single(h.Client.Received<CancelOrder>()).VenueOrderId);
    }

    [Fact]
    public void Issue3559_QuoteRemainderUsesActualConsideration()
    {
        ExecHarness h = new();
        var o = h.SubmitAndAccept(TestOrders.Market("budget", Market, OrderSide.Buy, "100", quoteQuantity: true));
        h.Client.EmitFilled(o, "one", "1", "50");
        Assert.Equal(50m, o.LeavesQuantity.Value);
        h.Client.EmitFilled(o, "two", "1", "50");
        Assert.Equal(2m, o.FilledQuantity.Value);
        Assert.True(o.LeavesQuantity.IsZero);
        Assert.Equal(OrderStatus.Filled, o.Status);
    }

    [Fact]
    public void Issue2679_Unreleased_bracket_child_amendment_has_an_explicit_local_refusal()
    {
        ExecHarness h = new();
        var list = Bracket(h);
        Send(h, list);
        Order target = list.Orders.Single(o => o.Type == OrderType.Limit);
        Price? original = target.Price;
        h.Engine.Execute(new ModifyOrder(target.ModuleHostId, target.StrategyId, Market,
            target.ClientOrderId, null, null, Price.Parse("115.00"), null, null, Guid.NewGuid(), Now));

        Assert.Empty(h.Client.Received<ModifyOrder>());
        var refusal = Assert.Single(h.OrderEvents.Messages.OfType<OrderModifyRejected>());
        Assert.Equal(target.ClientOrderId, refusal.ClientOrderId);
        Assert.Contains("entry", refusal.Reason, StringComparison.OrdinalIgnoreCase);
        h.Client.EmitSubmitted(list.First);
        h.Client.EmitFilled(list.First, "entry", "1.000", "100.00");
        var released = Assert.Single(h.Client.Received<SubmitOrder>(), cmd => cmd.Order.ClientOrderId == target.ClientOrderId);
        Assert.Equal(original, released.Order.Price);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Issue2573_Cancel_rejected_before_acceptance_is_retried_exactly_once_even_after_pending(bool pending)
    {
        ExecHarness h = new();
        var order = TestOrders.Limit("early-cancel", Market, OrderSide.Buy, "2", "95");
        h.Submit(order);
        h.Client.EmitSubmitted(order);
        Cancel(h, order);
        if (pending)
        {
            h.Engine.Process(new OrderPendingCancel(order.ModuleHostId, order.StrategyId, Market, order.ClientOrderId,
                null, h.Client.AccountId, Guid.NewGuid(), Now, Now));
        }
        h.Engine.Process(new OrderCancelRejected(order.ModuleHostId, order.StrategyId, Market, order.ClientOrderId,
            null, h.Client.AccountId, "not arrived", Guid.NewGuid(), Now, Now));
        Assert.Single(h.Client.Received<CancelOrder>());
        h.Engine.Process(TestEvents.Accepted(order, "registered"));
        var retry = Assert.Single(h.Client.Received<CancelOrder>().Skip(1));
        Assert.Equal(order.VenueOrderId, retry.VenueOrderId);
        h.Client.EmitFilled(order, "partial", "1", "95");
        Assert.Equal(2, h.Client.Received<CancelOrder>().Count());
    }
}
