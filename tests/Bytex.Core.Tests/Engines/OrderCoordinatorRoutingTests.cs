using Bytex.Core.Engines;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Tests.Support;

namespace Bytex.Core.Tests.Engines;

// Why: the execution engine decides which client receives a command (explicit client id, then venue routing,
// then the default client) and must turn "cannot be routed" into an OrderDenied rather than silence.
public class OrderCoordinatorRoutingTests
{
    [Fact]
    public void Submit_is_routed_to_the_client_of_the_order_venue_and_the_order_is_cached()
    {
        ExecHarness h = new();
        LimitOrder order = TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00");

        SubmitOrder command = h.Submit(order);

        Assert.Same(command, Assert.Single(h.Client.Commands));
        Assert.Same(order, h.Cache.Order(order.ClientOrderId));
        Assert.Equal(1, h.Engine.CommandCount);
    }

    [Fact]
    public void Submit_of_an_order_the_strategy_already_cached_does_not_fail()
    {
        ExecHarness h = new();
        LimitOrder order = TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00");
        h.Cache.AddOrder(order);

        h.Submit(order);

        Assert.Single(h.Client.Commands);
    }

    [Fact]
    public void Explicit_client_id_wins_over_venue_routing()
    {
        ExecHarness h = new();
        RecordingExecutionClient alternative = new(h.Services, TestIds.Binance, clientId: "BINANCE-ALT");
        h.Engine.RegisterClient(alternative);

        h.Submit(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"), clientId: new ClientId("BINANCE-ALT"));

        Assert.Empty(h.Client.Commands);
        Assert.Single(alternative.Commands);
    }

    [Fact]
    public void First_client_registered_for_a_venue_keeps_the_venue_routing()
    {
        ExecHarness h = new();
        RecordingExecutionClient second = new(h.Services, TestIds.Binance, clientId: "BINANCE-ALT");
        h.Engine.RegisterClient(second);

        h.Submit(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));

        Assert.Single(h.Client.Commands);
        Assert.Empty(second.Commands);
    }

    [Fact]
    public void Default_client_receives_orders_for_venues_without_a_client()
    {
        ExecHarness h = new(registerClient: false);
        h.Cache.AddInstrument(TestInstruments.BtcUsdtOnBybit());
        h.Engine.RegisterDefaultClient(h.Client);

        h.Submit(TestOrders.Limit("O-1", TestIds.BtcUsdtBybit, OrderSide.Buy, "1.000", "50000.00"));

        Assert.Single(h.Client.Commands);
        Assert.Contains(h.Client.ClientId, h.Engine.RegisteredClients);
    }

    [Fact]
    public void Explicit_venue_routing_sends_another_venue_to_an_existing_client()
    {
        ExecHarness h = new();
        h.Cache.AddInstrument(TestInstruments.BtcUsdtOnBybit());
        h.Engine.RegisterVenueRouting(TestIds.Bybit, h.Client);

        h.Submit(TestOrders.Limit("O-1", TestIds.BtcUsdtBybit, OrderSide.Buy, "1.000", "50000.00"));

        Assert.Single(h.Client.Commands);
    }

    [Fact]
    public void Submit_without_any_matching_client_denies_the_order()
    {
        ExecHarness h = new(registerClient: false);
        LimitOrder order = TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00");

        h.Submit(order);

        Assert.Equal(OrderStatus.Denied, order.Status);
        OrderDenied denied = Assert.Single(h.OrderEvents.Of<OrderDenied>());
        Assert.Contains("BINANCE", denied.Reason, StringComparison.Ordinal);
        Assert.True(h.Cache.IsOrderClosed(order.ClientOrderId));
    }

    [Fact]
    public void Submit_for_an_instrument_missing_from_the_cache_is_denied_by_default()
    {
        ExecHarness h = new();
        LimitOrder order = TestOrders.Limit("O-1", TestIds.EthBtc, OrderSide.Buy, "1.000", "0.05000");

        h.Submit(order);

        Assert.Empty(h.Client.Commands);
        Assert.Equal(OrderStatus.Denied, order.Status);
        Assert.Contains("bx-market:v2/BINANCE/ETHBTC", Assert.Single(h.OrderEvents.Of<OrderDenied>()).Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Unknown_instruments_are_routed_when_the_configuration_allows_them()
    {
        ExecHarness h = new(new OrderCoordinatorConfig { AllowUnknownInstruments = true });

        h.Submit(TestOrders.Limit("O-1", TestIds.EthBtc, OrderSide.Buy, "1.000", "0.05000"));

        Assert.Single(h.Client.Commands);
        Assert.Empty(h.OrderEvents.Messages);
    }

    [Fact]
    public void Registering_the_same_client_id_twice_is_an_error()
    {
        ExecHarness h = new();
        RecordingExecutionClient duplicate = new(h.Services, TestIds.Binance);

        Assert.Throws<InvalidOperationException>(() => h.Engine.RegisterClient(duplicate));
    }

    [Fact]
    public void Deregistered_client_no_longer_receives_commands()
    {
        ExecHarness h = new();
        h.Engine.DeregisterClient(h.Client);
        LimitOrder order = TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00");

        h.Submit(order);

        Assert.Empty(h.Client.Commands);
        Assert.Equal(OrderStatus.Denied, order.Status);
        Assert.Empty(h.Engine.RegisteredClients);
    }

    [Fact]
    public void Modify_and_query_are_passed_to_the_client_as_they_are()
    {
        ExecHarness h = new();
        LimitOrder order = h.SubmitAndAccept(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));
        h.Client.Commands.Clear();
        ModifyOrder modify = new(TestIds.ModuleHost, TestIds.Strategy, TestIds.BtcUsdt, order.ClientOrderId, order.VenueOrderId, null, Price.Parse("49000.00"), null, null, Guid.NewGuid(), h.Clock.Timestamp);
        QueryOrder query = new(TestIds.ModuleHost, TestIds.Strategy, TestIds.BtcUsdt, order.ClientOrderId, order.VenueOrderId, null, Guid.NewGuid(), h.Clock.Timestamp);

        h.Bus.Send(Endpoints.OrderCoordinatorExecute, modify);
        h.Bus.Send(Endpoints.OrderCoordinatorExecute, query);

        Assert.Equal(new TradingCommand[] { modify, query }, h.Client.Commands);
    }

    [Fact]
    public void Batch_cancel_reaches_the_client_as_one_cancel_per_order()
    {
        // RecordingExecutionClient keeps the base-class default for batch cancel, which fans out to CancelOrderAsync.
        ExecHarness h = new();
        LimitOrder a = h.SubmitAndAccept(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));
        LimitOrder b = h.SubmitAndAccept(TestOrders.Limit("O-2", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "49000.00"));
        h.Client.Commands.Clear();
        CancelOrder cancelA = new(TestIds.ModuleHost, TestIds.Strategy, TestIds.BtcUsdt, a.ClientOrderId, a.VenueOrderId, null, Guid.NewGuid(), h.Clock.Timestamp);
        CancelOrder cancelB = new(TestIds.ModuleHost, TestIds.Strategy, TestIds.BtcUsdt, b.ClientOrderId, b.VenueOrderId, null, Guid.NewGuid(), h.Clock.Timestamp);

        h.Bus.Send(Endpoints.OrderCoordinatorExecute, new BatchCancelOrders(TestIds.ModuleHost, TestIds.Strategy, TestIds.BtcUsdt, [cancelA, cancelB], null, Guid.NewGuid(), h.Clock.Timestamp));

        Assert.Equal(new TradingCommand[] { cancelA, cancelB }, h.Client.Commands);
    }

    [Fact]
    public void Cancel_of_an_open_order_is_routed_and_flagged_as_pending_cancel_locally()
    {
        ExecHarness h = new();
        LimitOrder order = h.SubmitAndAccept(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));
        CancelOrder cancel = new(TestIds.ModuleHost, TestIds.Strategy, TestIds.BtcUsdt, order.ClientOrderId, order.VenueOrderId, null, Guid.NewGuid(), h.Clock.Timestamp);

        h.Bus.Send(Endpoints.OrderCoordinatorExecute, cancel);

        Assert.Same(cancel, h.Client.Commands[^1]);
        Assert.True(h.Cache.IsOrderPendingCancelLocal(order.ClientOrderId));
        Assert.Equal(OrderStatus.Accepted, order.Status);
    }

    [Fact]
    public void Cancel_of_an_order_that_never_left_the_engine_is_completed_locally()
    {
        ExecHarness h = new();
        LimitOrder order = TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00");
        h.Cache.AddOrder(order);

        h.Bus.Send(Endpoints.OrderCoordinatorExecute, new CancelOrder(TestIds.ModuleHost, TestIds.Strategy, TestIds.BtcUsdt, order.ClientOrderId, null, null, Guid.NewGuid(), h.Clock.Timestamp));

        Assert.Empty(h.Client.Commands);
        Assert.Equal(OrderStatus.Canceled, order.Status);
        Assert.Single(h.OrderEvents.Of<OrderCanceled>());
    }

    [Fact]
    public void Cancel_of_a_closed_order_is_not_sent_to_the_venue()
    {
        ExecHarness h = new();
        LimitOrder order = h.SubmitAndAccept(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));
        h.Engine.Process(TestEvents.Canceled(order));
        h.Client.Commands.Clear();

        h.Bus.Send(Endpoints.OrderCoordinatorExecute, new CancelOrder(TestIds.ModuleHost, TestIds.Strategy, TestIds.BtcUsdt, order.ClientOrderId, order.VenueOrderId, null, Guid.NewGuid(), h.Clock.Timestamp));

        Assert.Empty(h.Client.Commands);
    }

    [Fact]
    public void Cancel_of_an_unknown_order_is_not_sent_to_the_venue()
    {
        ExecHarness h = new();

        h.Bus.Send(Endpoints.OrderCoordinatorExecute, new CancelOrder(TestIds.ModuleHost, TestIds.Strategy, TestIds.BtcUsdt, new ClientOrderId("O-404"), null, null, Guid.NewGuid(), h.Clock.Timestamp));

        Assert.Empty(h.Client.Commands);
        Assert.Empty(h.OrderEvents.Messages);
    }

    [Fact]
    public void Cancel_all_closes_local_orders_itself_and_asks_the_client_for_the_rest()
    {
        ExecHarness h = new();
        LimitOrder open = h.SubmitAndAccept(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));
        LimitOrder local = TestOrders.Limit("O-2", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "49000.00");
        LimitOrder otherStrategy = TestOrders.Limit("O-3", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "48000.00", TestIds.OtherStrategy);
        h.Cache.AddOrder(local);
        h.Cache.AddOrder(otherStrategy);
        h.Client.Commands.Clear();

        h.Bus.Send(Endpoints.OrderCoordinatorExecute, new CancelAllOrders(TestIds.ModuleHost, TestIds.Strategy, TestIds.BtcUsdt, null, null, Guid.NewGuid(), h.Clock.Timestamp));

        Assert.Equal(OrderStatus.Canceled, local.Status);
        Assert.Equal(OrderStatus.Initialized, otherStrategy.Status);
        // The base client turns CancelAll into one CancelOrder per open order of that strategy and instrument.
        CancelOrder sent = Assert.IsType<CancelOrder>(Assert.Single(h.Client.Commands));
        Assert.Equal(open.ClientOrderId, sent.ClientOrderId);
    }

    [Fact]
    public void Order_list_is_cached_with_all_its_orders_and_submitted_in_order()
    {
        ExecHarness h = new();
        MarketOrder entry = TestOrders.Market("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000");
        StopMarketOrder stop = TestOrders.StopMarket("O-2", TestIds.BtcUsdt, OrderSide.Sell, "1.000", "45000.00");
        OrderList list = new(new OrderListId("OL-1"), [entry, stop]);

        h.Bus.Send(Endpoints.OrderCoordinatorExecute, new SubmitOrderList(TestIds.ModuleHost, TestIds.Strategy, list, null, null, null, Guid.NewGuid(), h.Clock.Timestamp));

        Assert.Same(list, h.Cache.OrderList(list.Id));
        Assert.True(h.Cache.OrderExists(entry.ClientOrderId));
        Assert.True(h.Cache.OrderExists(stop.ClientOrderId));
        Assert.Equal(["O-1", "O-2"], h.Client.Received<SubmitOrder>().Select(c => c.Order.ClientOrderId.Value));
    }

    [Fact]
    public void Order_with_an_execution_algorithm_goes_to_the_algorithm_not_the_venue()
    {
        ExecHarness h = new();
        List<object> received = new();
        OrderScheduleId twap = new("TWAP");
        h.Engine.RegisterOrderSchedule(twap, received.Add);
        MarketOrder order = MarketOrder.Create(TestOrders.Params("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", orderScheduleId: twap));

        SubmitOrder command = h.Submit(order, orderScheduleId: twap);

        Assert.Same(command, Assert.Single(received));
        Assert.Empty(h.Client.Commands);
    }

    [Fact]
    public void Child_order_spawned_by_an_algorithm_goes_to_the_venue()
    {
        ExecHarness h = new();
        List<object> received = new();
        OrderScheduleId twap = new("TWAP");
        h.Engine.RegisterOrderSchedule(twap, received.Add);
        MarketOrder child = MarketOrder.Create(TestOrders.Params("O-1-E1", TestIds.BtcUsdt, OrderSide.Buy, "0.250", orderScheduleId: twap, execSpawnId: new ClientOrderId("O-1")));

        h.Submit(child, orderScheduleId: twap);

        Assert.Empty(received);
        Assert.Single(h.Client.Commands);
    }

    [Fact]
    public void Order_for_an_unregistered_execution_algorithm_is_denied()
    {
        ExecHarness h = new();
        OrderScheduleId twap = new("TWAP");
        MarketOrder order = MarketOrder.Create(TestOrders.Params("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", orderScheduleId: twap));

        h.Submit(order, orderScheduleId: twap);

        Assert.Empty(h.Client.Commands);
        Assert.Equal(OrderStatus.Denied, order.Status);
        Assert.Contains("TWAP", Assert.Single(h.OrderEvents.Of<OrderDenied>()).Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Client_that_throws_does_not_take_the_engine_down()
    {
        ExecHarness h = new();
        h.Client.ThrowOnSubmit = true;
        LimitOrder failing = TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00");

        h.Engine.Execute(new SubmitOrder(TestIds.ModuleHost, TestIds.Strategy, failing, null, null, null, Guid.NewGuid(), h.Clock.Timestamp));
        h.Client.ThrowOnSubmit = false;
        h.Submit(TestOrders.Limit("O-2", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));

        Assert.Equal("O-2", Assert.Single(h.Client.Received<SubmitOrder>()).Order.ClientOrderId.Value);
    }

    [Fact]
    public void Message_that_is_not_a_trading_command_is_ignored()
    {
        ExecHarness h = new();

        h.Bus.Send(Endpoints.OrderCoordinatorExecute, "not a command");

        Assert.Empty(h.Client.Commands);
        Assert.Equal(1, h.Engine.CommandCount);
    }

    [Fact]
    public void Engine_lifecycle_drives_its_clients()
    {
        ExecHarness h = new();

        h.Engine.Start();
        ComponentState afterStart = h.Client.State;
        h.Engine.Stop();
        ComponentState afterStop = h.Client.State;
        h.Engine.Dispose();

        Assert.Equal(ComponentState.Running, afterStart);
        Assert.Equal(ComponentState.Stopped, afterStop);
        Assert.Equal(ComponentState.Disposed, h.Client.State);
        Assert.Empty(h.Engine.RegisteredClients);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Unroutable_lists_deny_every_leg_before_dispatch(bool unknown)
    {
        ExecHarness h = new(registerClient: unknown);
        MarketKey key = unknown ? TestIds.BtcUsdtBybit : TestIds.BtcUsdt;
        if (unknown)
        {
            h.Engine.RegisterVenueRouting(TestIds.Bybit, h.Client);
        }

        OrderList list = new(new OrderListId("OL"), [TestOrders.Market("A", key, OrderSide.Buy, "1.000"), TestOrders.Market("B", key, OrderSide.Buy, "2.000")]);
        h.Engine.Execute(new SubmitOrderList(TestIds.ModuleHost, TestIds.Strategy, list, null, null, null, Guid.NewGuid(), h.Clock.Timestamp));

        Assert.Empty(h.Client.Commands);
        Assert.All(list.Orders, o => Assert.Equal(OrderStatus.Denied, o.Status));
    }

    [Fact]
    public void Mixed_cancel_batch_filters_locals_unknowns_and_pending_orders_and_groups_venues()
    {
        ExecHarness h = new();
        RecordingExecutionClient bybit = new(h.Services, TestIds.Bybit);
        h.Engine.RegisterClient(bybit);
        h.Cache.AddInstrument(TestInstruments.BtcUsdtOnBybit());
        Order first = h.SubmitAndAccept(TestOrders.Market("A", TestIds.BtcUsdt, OrderSide.Buy, "1.000"));
        Order second = h.SubmitAndAccept(TestOrders.Market("B", TestIds.BtcUsdtBybit, OrderSide.Buy, "1.000"));
        Order closed = h.FillMarket("C", OrderSide.Buy, "1.000", "50000.00");
        Order unknown = TestOrders.Market("D", TestIds.BtcUsdt, OrderSide.Buy, "1.000");
        Order local = StopMarketOrder.Create(TestOrders.Params("E", TestIds.BtcUsdt, OrderSide.Sell, "1.000") with
            { EmulationTrigger = TriggerType.LastPrice }, Price.Parse("45000.00"));
        h.Submit(local);

        CancelOrder Cancel(Order o) => new(o.ModuleHostId, o.StrategyId, o.MarketKey, o.ClientOrderId, o.VenueOrderId, null, Guid.NewGuid(), h.Clock.Timestamp);
        BatchCancelOrders batch = new(TestIds.ModuleHost, TestIds.Strategy, first.MarketKey,
            [Cancel(first), Cancel(second), Cancel(closed), Cancel(local), Cancel(unknown), Cancel(first)], null, Guid.NewGuid(), h.Clock.Timestamp);
        h.Engine.Execute(batch);
        h.Engine.Execute(batch);

        Assert.Equal(OrderStatus.Canceled, local.Status);
        Assert.Equal(0, h.Engine.OrdersHeldLocally);
        Assert.Equal(first.ClientOrderId, Assert.Single(h.Client.Received<CancelOrder>()).ClientOrderId);
        Assert.Equal(second.ClientOrderId, Assert.Single(bybit.Received<CancelOrder>()).ClientOrderId);
        Assert.True(h.Cache.IsOrderPendingCancelLocal(second.ClientOrderId));
    }

    [Fact]
    public void Venue_lookup_does_not_claim_a_different_venue_or_parse_blank_ids()
    {
        ExecHarness h = new();
        RecordingExecutionClient bybit = new(h.Services, TestIds.Bybit);
        Order order = h.SubmitAndAccept(TestOrders.Market("A", TestIds.BtcUsdt, OrderSide.Buy, "1.000"));
        Assert.Null(bybit.Placed("A", null));
        Assert.Null(bybit.Placed(null, "V-A"));
        Assert.Same(order, h.Client.Placed("  ", "V-A"));
        Assert.Null(h.Client.Placed("  ", "  "));
    }

    private static void TooEarly(ExecHarness h, Order order)
    {
        h.Submit(order);
        h.Engine.Process(TestEvents.Submitted(order));
        h.Engine.Execute(new CancelOrder(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId, null, null, Guid.NewGuid(), h.Clock.Timestamp));
        h.Engine.Process(new OrderCancelRejected(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId, null, order.AccountId, "not arrived", Guid.NewGuid(), h.Clock.Timestamp, h.Clock.Timestamp));
    }

    [Fact]
    public void Retry_on_arrival_publishes_and_indexes_acceptance_before_a_synchronous_cancel()
    {
        ExecHarness h = new();
        Order order = TestOrders.Market("A", TestIds.BtcUsdt, OrderSide.Buy, "1.000");
        TooEarly(h, order);
        Order? indexed = null;
        h.Client.OnCancel = _ =>
        {
            indexed = h.Cache.OrderForVenueId(new VenueOrderId("V"));
            h.Engine.Process(TestEvents.Canceled(order));
        };
        h.Engine.Process(TestEvents.Accepted(order, "V"));

        Assert.Same(order, indexed);
        Assert.IsType<OrderAccepted>(order.Events[^2]);
        Assert.Equal(OrderStatus.Canceled, order.Status);
        Assert.Equal(2, h.Client.Received<CancelOrder>().Count());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Early_cancel_debt_ends_with_the_order_or_coordinator_reset(bool closed)
    {
        ExecHarness h = new();
        Order order = TestOrders.Market("A", TestIds.BtcUsdt, OrderSide.Buy, "1.000");
        TooEarly(h, order);
        if (closed)
        {
            h.Engine.Process(TestEvents.Rejected(order, "refused"));
        }
        else
        {
            h.Engine.Reset();
        }

        h.Cache.Reset();
        Order next = TestOrders.Market("A", TestIds.BtcUsdt, OrderSide.Buy, "1.000");
        h.Cache.AddOrder(next);
        h.Engine.Process(TestEvents.Accepted(next, "V"));
        Assert.Single(h.Client.Received<CancelOrder>());
    }

    [Fact]
    public void Deregistering_the_default_releases_its_fallback_route()
    {
        ExecHarness h = new();
        h.Engine.RegisterDefaultClient(h.Client);
        Assert.Same(h.Client, h.Engine.ClientFor(null, TestIds.BtcUsdtBybit.Venue));
        h.Engine.DeregisterClient(h.Client);
        Assert.Null(h.Engine.ClientFor(null, TestIds.BtcUsdtBybit.Venue));
        h.Engine.RegisterDefaultClient(h.Client);
        Assert.Same(h.Client, h.Engine.ClientFor(null, TestIds.BtcUsdtBybit.Venue));
    }

    [Fact]
    public async Task Cancel_all_includes_submitted_orders_and_obeys_both_scope_and_side()
    {
        ExecHarness h = new();
        var submitted = TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00");
        foreach (var order in new[]
        {
            submitted,
            TestOrders.Limit("O-2", TestIds.BtcUsdt, OrderSide.Sell, "1.000", "51000.00"),
            TestOrders.Limit("O-3", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "49000.00", TestIds.OtherStrategy),
        })
        {
            h.Cache.AddOrder(order);
            order.Apply(TestEvents.Submitted(order));
            h.Cache.UpdateOrder(order);
        }

        h.Cache.AddOrder(TestOrders.Market("O-4", TestIds.BtcUsdt, OrderSide.Buy, "1.000"));
        await h.Client.CancelAllOrdersAsync(new CancelAllOrders(TestIds.ModuleHost, submitted.StrategyId, TestIds.BtcUsdt,
            OrderSide.Buy, h.Client.ClientId, Guid.NewGuid(), TestOrders.T0), CancellationToken.None);
        var cancel = Assert.IsType<CancelOrder>(Assert.Single(h.Client.Commands));
        Assert.Equal(submitted.ClientOrderId, cancel.ClientOrderId);
        Assert.Null(cancel.VenueOrderId);
    }

    [Fact]
    public void Held_oto_child_orders_cancel_locally_via_cancel_and_cancel_all_before_parent_fills()
    {
        ExecHarness h = new();
        OrderListId listId = new("OL-CANCEL-OTO");
        MarketOrder entry = MarketOrder.Create(TestOrders.Params("O-ENT-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000",
            contingency: ContingencyType.Oto, linked: [new ClientOrderId("O-SL-1")]) with { OrderListId = listId });
        StopMarketOrder stop = StopMarketOrder.Create(TestOrders.Params("O-SL-1", TestIds.BtcUsdt, OrderSide.Sell, "1.000",
            reduceOnly: true, parent: entry.ClientOrderId) with { OrderListId = listId }, Price.Parse("45000.00"));
        OrderList list = new(listId, [entry, stop]);

        h.Bus.Send(Endpoints.OrderCoordinatorExecute,
            new SubmitOrderList(TestIds.ModuleHost, TestIds.Strategy, list, null, null, null, Guid.NewGuid(), h.Clock.Timestamp));
        Assert.Equal([entry.ClientOrderId], h.Client.Received<SubmitOrder>().Select(c => c.Order.ClientOrderId));

        h.Bus.Send(Endpoints.OrderCoordinatorExecute,
            new CancelOrder(TestIds.ModuleHost, TestIds.Strategy, TestIds.BtcUsdt, stop.ClientOrderId, null, null, Guid.NewGuid(), h.Clock.Timestamp));

        Assert.Equal(OrderStatus.Canceled, stop.Status);
        Assert.Empty(h.Client.Received<CancelOrder>());

        h.Client.EmitSubmitted(entry);
        h.Client.EmitAccepted(entry, "V-ENT-1");
        h.Client.EmitFilled(entry, "T-ENT-1", "1.000", "50000.00");
        Assert.Equal([entry.ClientOrderId], h.Client.Received<SubmitOrder>().Select(c => c.Order.ClientOrderId));

        OrderListId listId2 = new("OL-CANCELALL-OTO");
        MarketOrder entry2 = MarketOrder.Create(TestOrders.Params("O-ENT-2", TestIds.BtcUsdt, OrderSide.Buy, "1.000",
            contingency: ContingencyType.Oto, linked: [new ClientOrderId("O-SL-2")]) with { OrderListId = listId2 });
        StopMarketOrder stop2 = StopMarketOrder.Create(TestOrders.Params("O-SL-2", TestIds.BtcUsdt, OrderSide.Sell, "1.000",
            reduceOnly: true, parent: entry2.ClientOrderId) with { OrderListId = listId2 }, Price.Parse("45000.00"));
        OrderList list2 = new(listId2, [entry2, stop2]);

        h.Bus.Send(Endpoints.OrderCoordinatorExecute,
            new SubmitOrderList(TestIds.ModuleHost, TestIds.Strategy, list2, null, null, null, Guid.NewGuid(), h.Clock.Timestamp));
        h.Bus.Send(Endpoints.OrderCoordinatorExecute,
            new CancelAllOrders(TestIds.ModuleHost, TestIds.Strategy, TestIds.BtcUsdt, null, null, Guid.NewGuid(), h.Clock.Timestamp));

        Assert.Equal(OrderStatus.Canceled, stop2.Status);
    }
}
