using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Model.Reports;
using Bytex.Core.Tests.Support;

namespace Bytex.Core.Tests.Engines;

// Why: R10.3/R3.14 - after a restart the cache must be brought in line with what the venue reports: missed
// events are generated (flagged as reconciliation), unknown venue orders are adopted, and nothing is applied twice.
public class OrderCoordinatorReconciliationTests
{
    private static UnixNanos At(int seconds) => TestOrders.T0 + TimeSpan.FromSeconds(seconds);

    private static OrderStatusReport Report(
        string venueOrderId,
        OrderStatus status,
        string quantity,
        string filled,
        string? clientOrderId = null,
        OrderSide side = OrderSide.Buy,
        OrderType type = OrderType.Limit,
        string? price = "50000.00",
        string? trigger = null,
        decimal? avgPx = null,
        MarketKey? marketKey = null,
        string? cancelReason = null,
        UnixNanos? tsTriggered = null,
        OrderReportMetadata? metadata = null) => new(
            TestIds.BinanceAccount,
            marketKey ?? TestIds.BtcUsdt,
            clientOrderId is null ? null : new ClientOrderId(clientOrderId),
            new VenueOrderId(venueOrderId),
            side,
            type,
            TimeInForce.Gtc,
            status,
            Quantity.Parse(quantity),
            Quantity.Parse(filled),
            At(1),
            At(9),
            At(10),
            Guid.NewGuid(),
            Price: price is null ? null : Price.Parse(price),
            TriggerPrice: trigger is null ? null : Price.Parse(trigger),
            AvgPx: avgPx,
            CancelReason: cancelReason,
            TsTriggered: tsTriggered,
            Metadata: metadata ?? new OrderReportMetadata(OrderReportAuthority.Authoritative, OrderReportFreshness.Fresh, FillReportCoverage.Complete, At(10)));

    private static FillReport Fill(string venueOrderId, string tradeId, string quantity, string price, int atSeconds, OrderSide side = OrderSide.Buy, string commission = "0") => new(
        TestIds.BinanceAccount, TestIds.BtcUsdt, new VenueOrderId(venueOrderId), new TradeId(tradeId), side, Quantity.Parse(quantity), Price.Parse(price),
        Money.Parse($"{commission} USDT"), LiquiditySide.Maker, At(atSeconds), At(atSeconds), Guid.NewGuid());

    // ----- asking after one order -----

    [Fact]
    public void A_query_brings_in_a_fill_the_node_never_saw_with_the_venues_own_trade_id()
    {
        // What asking is for. The venue filled the order and the fill never arrived, so this node holds it open at
        // nothing filled. Until this, querying it fetched the venue's answer and wrote it to the log, leaving the
        // order exactly as wrong as it was.
        ExecHarness h = new();
        LimitOrder order = h.SubmitAndAccept(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));
        h.OrderEvents.Messages.Clear();
        h.Client.OrderReport = Report("V-O-1", OrderStatus.Filled, "1.000", "1.000", clientOrderId: "O-1", avgPx: 50_000m);
        h.Client.Fills = [Fill("V-O-1", "T-VENUE-9", "1.000", "50000.00", 5)];

        h.Bus.Send(
            Endpoints.OrderCoordinatorExecute,
            new QueryOrder(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId, order.VenueOrderId, null, Guid.NewGuid(), h.Clock.Timestamp));

        Assert.Equal(OrderStatus.Filled, h.Cache.Order(order.ClientOrderId)!.Status);
        OrderFilled filled = Assert.Single(h.OrderEvents.Of<OrderFilled>());

        // The venue's trade id, not one worked out by subtraction: a fill nobody can tell from an invented one is a
        // fill nobody can audit.
        Assert.Equal(new TradeId("T-VENUE-9"), filled.TradeId);
        Assert.Equal(Quantity.Parse("1.000"), filled.LastQty);
        Assert.Equal(Price.Parse("50000.00"), filled.LastPx);
        Assert.True(filled.Reconciliation, "it did not arrive live, and a report has to be able to say so");
    }

    [Fact]
    public void A_query_about_an_order_the_venue_agrees_about_changes_nothing()
    {
        // The venue agrees about the real execution; only reconciliation evidence state changes.
        ExecHarness h = new();
        MarketOrder order = h.FillMarket("O-1", OrderSide.Buy, "1.000", "50000.00");
        h.OrderEvents.Messages.Clear();
        h.Client.OrderReport = Report("V-O-1", OrderStatus.Filled, "1.000", "1.000", clientOrderId: "O-1", type: OrderType.Market, price: null, avgPx: 50_000m);
        h.Client.Fills = [Fill("V-O-1", order.TradeIds[0].Value, "1.000", "50000.00", 1)];

        h.Bus.Send(
            Endpoints.OrderCoordinatorExecute,
            new QueryOrder(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId, order.VenueOrderId, null, Guid.NewGuid(), h.Clock.Timestamp));

        Assert.Equal([nameof(OrderReconciliationStateChanged)], h.OrderEvents.TypeNames);
        Assert.Equal(Quantity.Parse("1.000"), h.Cache.Order(order.ClientOrderId)!.FilledQuantity);
        Assert.Equal(OrderReconciliationState.Reconciled, order.ReconciliationState);
    }

    [Fact]
    public void A_query_the_venue_cannot_answer_changes_nothing_either()
    {
        // No row is not proof that the venue canceled the order; report the uncertainty explicitly.
        ExecHarness h = new();
        LimitOrder order = h.SubmitAndAccept(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));
        h.OrderEvents.Messages.Clear();
        h.Client.OrderReport = null;

        h.Bus.Send(
            Endpoints.OrderCoordinatorExecute,
            new QueryOrder(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId, order.VenueOrderId, null, Guid.NewGuid(), h.Clock.Timestamp));

        Assert.Equal([nameof(OrderReconciliationStateChanged)], h.OrderEvents.TypeNames);
        Assert.Equal(OrderStatus.Accepted, h.Cache.Order(order.ClientOrderId)!.Status);
        Assert.Equal(OrderReconciliationState.Unreconciled, order.ReconciliationState);
    }

    [Fact]
    public void A_query_is_not_counted_as_a_reconciliation_of_the_venue()
    {
        // One order is not a venue. A query that bumped the reconciliation count would make the figure a monitor
        // shows - "when was this node last reconciled" - mean something else.
        ExecHarness h = new();
        LimitOrder order = h.SubmitAndAccept(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));
        long reconciliations = h.Engine.ReconciliationCount;
        h.Client.OrderReport = Report("V-O-1", OrderStatus.Canceled, "1.000", "0.000", clientOrderId: "O-1");

        h.Bus.Send(
            Endpoints.OrderCoordinatorExecute,
            new QueryOrder(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId, order.VenueOrderId, null, Guid.NewGuid(), h.Clock.Timestamp));

        Assert.Equal(OrderStatus.Canceled, h.Cache.Order(order.ClientOrderId)!.Status);
        Assert.Equal(reconciliations, h.Engine.ReconciliationCount);
    }

    private static void Query(ExecHarness h, Order order) => h.Bus.Send(
        Endpoints.OrderCoordinatorExecute,
        new QueryOrder(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId, order.VenueOrderId, null, Guid.NewGuid(), h.Clock.Timestamp));

    private static void RequestCancel(ExecHarness h, Order order) => h.Engine.Process(new OrderCancelRequested(order.ModuleHostId, order.StrategyId,
        order.MarketKey, order.ClientOrderId, order.VenueOrderId, order.AccountId, Guid.NewGuid(), h.Clock.Timestamp, h.Clock.Timestamp));

    [Fact]
    public void Authoritative_active_report_resolves_pending_cancel_without_clearing_cancel_intent()
    {
        ExecHarness h = new();
        LimitOrder order = h.SubmitAndAccept(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));
        RequestCancel(h, order);
        h.Engine.Process(TestEvents.PendingCancel(order));
        h.Client.OrderReport = Report("V-O-1", OrderStatus.Accepted, "1.000", "0.000", clientOrderId: "O-1");

        Query(h, order);

        Assert.Equal(OrderStatus.Accepted, order.Status);
        Assert.True(h.Cache.IsOrderPendingCancelLocal(order.ClientOrderId));
        Assert.Equal(OrderReconciliationState.Reconciled, order.ReconciliationState);
        Assert.DoesNotContain(h.OrderEvents.TypeNames, x => x == nameof(OrderCanceled));
    }

    [Fact]
    public void Authoritative_cancellation_after_partial_fill_keeps_real_fill_and_confirms_cancel()
    {
        ExecHarness h = new();
        LimitOrder order = h.SubmitAndAccept(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));
        h.Engine.Process(TestEvents.Filled(order, "T-1", "0.400", "50000.00"));
        RequestCancel(h, order);
        h.Engine.Process(TestEvents.PendingCancel(order));
        h.Client.OrderReport = Report("V-O-1", OrderStatus.Canceled, "1.000", "0.400", clientOrderId: "O-1");
        h.Client.Fills = [Fill("V-O-1", "T-1", "0.400", "50000.00", 2)];

        Query(h, order);

        Assert.Equal(OrderStatus.Canceled, order.Status);
        Assert.Equal(Quantity.Parse("0.400"), order.FilledQuantity);
        Assert.Equal(0.4m, Assert.Single(h.Cache.PositionsOpen()).SignedQuantity);
    }

    [Fact]
    public void Cancel_rejection_restores_open_status_and_clears_local_cancel_intent()
    {
        ExecHarness h = new();
        LimitOrder order = h.SubmitAndAccept(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));
        RequestCancel(h, order);
        h.Engine.Process(TestEvents.PendingCancel(order));
        h.Engine.Process(new OrderCancelRejected(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId, order.VenueOrderId,
            order.AccountId, "venue refused", Guid.NewGuid(), At(3), At(3)));

        Assert.Equal(OrderStatus.Accepted, order.Status);
        Assert.False(h.Cache.IsOrderPendingCancelLocal(order.ClientOrderId));
    }

    [Fact]
    public void Cancel_rejection_before_order_arrives_preserves_cancel_intent()
    {
        ExecHarness h = new();
        LimitOrder order = TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00");
        h.Submit(order);
        RequestCancel(h, order);
        h.Engine.Process(new OrderCancelRejected(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId,
            null, TestIds.BinanceAccount, "unknown order", Guid.NewGuid(), At(2), At(2)));

        Assert.True(h.Cache.IsOrderPendingCancelLocal(order.ClientOrderId));
    }

    [Fact]
    public void Ordinary_order_rejection_clears_local_pending_cancel_entry()
    {
        ExecHarness h = new();
        LimitOrder order = h.SubmitAndAccept(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));
        RequestCancel(h, order);
        h.Engine.Process(new OrderRejected(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId,
            TestIds.BinanceAccount, "venue rejected", Guid.NewGuid(), At(2), At(2)));

        Assert.False(h.Cache.IsOrderPendingCancelLocal(order.ClientOrderId));
    }

    [Fact]
    public void Query_recovers_a_missed_cancellation_event()
    {
        ExecHarness h = new();
        LimitOrder order = h.SubmitAndAccept(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));
        h.Client.OrderReport = Report("V-O-1", OrderStatus.Canceled, "1.000", "0.000", clientOrderId: "O-1");

        Query(h, order);

        Assert.Equal(OrderStatus.Canceled, order.Status);
    }

    [Fact]
    public void Late_fill_after_cancellation_is_applied_once_and_reopens_accounting_exposure()
    {
        ExecHarness h = new();
        LimitOrder order = h.SubmitAndAccept(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));
        h.Engine.Process(TestEvents.Canceled(order));
        h.Engine.Process(TestEvents.Filled(order, "T-LATE", "0.200", "50000.00"));
        h.Engine.Process(TestEvents.Filled(order, "T-LATE", "0.200", "50000.00"));

        Assert.Equal(OrderStatus.Canceled, order.Status);
        Assert.Equal(Quantity.Parse("0.200"), order.FilledQuantity);
        Assert.Equal(0.2m, Assert.Single(h.Cache.PositionsOpen()).SignedQuantity);
    }

    [Fact]
    public void Duplicate_trade_reports_are_idempotent()
    {
        ExecHarness h = new();
        LimitOrder order = h.SubmitAndAccept(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));
        FillReport fill = Fill("V-O-1", "T-1", "0.400", "50000.00", 2);
        h.Client.OrderReport = Report("V-O-1", OrderStatus.Canceled, "1.000", "0.400", clientOrderId: "O-1");
        h.Client.Fills = [fill, fill with { ReportId = Guid.NewGuid() }];

        Query(h, order);

        Assert.Equal(Quantity.Parse("0.400"), order.FilledQuantity);
        Assert.Single(order.TradeIds);
        Assert.Equal(0.4m, Assert.Single(h.Cache.PositionsOpen()).SignedQuantity);
    }

    [Fact]
    public void Stale_or_conflicting_report_does_not_change_local_state()
    {
        ExecHarness h = new();
        LimitOrder order = h.SubmitAndAccept(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));
        RequestCancel(h, order);
        h.Engine.Process(TestEvents.PendingCancel(order));
        h.Client.OrderReport = Report("V-O-1", OrderStatus.Canceled, "1.000", "0.000", clientOrderId: "O-1",
            metadata: new OrderReportMetadata(OrderReportAuthority.Authoritative, OrderReportFreshness.Stale, FillReportCoverage.Complete));

        Query(h, order);

        Assert.Equal(OrderStatus.PendingCancel, order.Status);
        Assert.True(h.Cache.IsOrderPendingCancelLocal(order.ClientOrderId));
        Assert.Equal(OrderReconciliationState.Unreconciled, order.ReconciliationState);

        h.Client.OrderReport = Report("V-OTHER", OrderStatus.Canceled, "1.000", "0.000", clientOrderId: "O-1");
        Query(h, order);
        Assert.Equal(OrderStatus.PendingCancel, order.Status);
        Assert.True(h.Cache.IsOrderPendingCancelLocal(order.ClientOrderId));
    }

    [Fact]
    public void Query_rejects_reported_client_id_that_conflicts_with_requested_id_without_mutating_either_order()
    {
        ExecHarness h = new();
        LimitOrder requested = h.SubmitAndAccept(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));
        LimitOrder other = h.SubmitAndAccept(TestOrders.Limit("O-2", TestIds.BtcUsdt, OrderSide.Sell, "1.000", "50000.00"));
        h.OrderEvents.Messages.Clear();
        long failures = h.Engine.ReconciliationFailures;

        h.Engine.Process(new QueryOrderAnswer(OrderQueryOutcome.Found,
            Report("V-O-2", OrderStatus.Canceled, "1.000", "0.000", clientOrderId: "O-2"), [],
            new OrderReportMetadata(OrderReportAuthority.Authoritative, OrderReportFreshness.Fresh, FillReportCoverage.Complete),
            RequestedClientOrderId: requested.ClientOrderId));

        Assert.Equal(failures + 1, h.Engine.ReconciliationFailures);
        Assert.Empty(h.OrderEvents.Messages);
        Assert.Equal(OrderStatus.Accepted, requested.Status);
        Assert.Equal(OrderStatus.Accepted, other.Status);
    }

    [Fact]
    public void Query_rejects_venue_id_already_indexed_to_another_order()
    {
        ExecHarness h = new();
        LimitOrder requested = h.SubmitAndAccept(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));
        LimitOrder other = h.SubmitAndAccept(TestOrders.Limit("O-2", TestIds.BtcUsdt, OrderSide.Sell, "1.000", "50000.00"));
        VenueOrderId otherVenueId = other.VenueOrderId!.Value;
        h.OrderEvents.Messages.Clear();

        h.Engine.Process(new QueryOrderAnswer(OrderQueryOutcome.Found,
            Report(otherVenueId.Value, OrderStatus.Canceled, "1.000", "0.000", clientOrderId: "O-1"), [],
            new OrderReportMetadata(OrderReportAuthority.Authoritative, OrderReportFreshness.Fresh, FillReportCoverage.Complete),
            RequestedClientOrderId: requested.ClientOrderId));

        Assert.Empty(h.OrderEvents.Messages);
        Assert.Equal(OrderStatus.Accepted, requested.Status);
        Assert.Equal(OrderStatus.Accepted, other.Status);
        Assert.Same(other, h.Cache.OrderForVenueId(otherVenueId));
    }

    [Fact]
    public void Query_accepts_matching_client_and_venue_identity_and_duplicate_response_is_idempotent()
    {
        ExecHarness h = new();
        LimitOrder order = h.SubmitAndAccept(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));
        OrderStatusReport report = Report(order.VenueOrderId!.Value.Value, OrderStatus.Canceled, "1.000", "0.000", clientOrderId: "O-1");
        OrderReportMetadata metadata = new(OrderReportAuthority.Authoritative, OrderReportFreshness.Fresh, FillReportCoverage.Complete);
        QueryOrderAnswer answer = new(OrderQueryOutcome.Found, report, [], metadata, RequestedClientOrderId: order.ClientOrderId);

        h.Engine.Process(answer);
        h.Engine.Process(answer);

        Assert.Equal(OrderStatus.Canceled, order.Status);
        Assert.Same(order, h.Cache.OrderForVenueId(order.VenueOrderId!.Value));
        Assert.Single(h.OrderEvents.Of<OrderCanceled>());
    }

    [Fact]
    public void Query_with_missing_client_id_uses_matching_venue_mapping_conservatively()
    {
        ExecHarness h = new();
        LimitOrder order = h.SubmitAndAccept(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));
        OrderStatusReport report = Report(order.VenueOrderId!.Value.Value, OrderStatus.Canceled, "1.000", "0.000");
        h.Engine.Process(new QueryOrderAnswer(OrderQueryOutcome.Found, report, [],
            new OrderReportMetadata(OrderReportAuthority.Authoritative, OrderReportFreshness.Fresh, FillReportCoverage.Complete)));

        Assert.Equal(OrderStatus.Canceled, order.Status);
    }

    [Fact]
    public void Unsupported_and_authoritatively_not_found_outcomes_do_not_change_order_state()
    {
        ExecHarness h = new();
        LimitOrder order = h.SubmitAndAccept(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));
        OrderReportMetadata metadata = new(OrderReportAuthority.Authoritative, OrderReportFreshness.Fresh, FillReportCoverage.Complete);

        h.Engine.Process(new QueryOrderAnswer(OrderQueryOutcome.Unsupported, null, [], new OrderReportMetadata(), RequestedClientOrderId: order.ClientOrderId));
        h.Engine.Process(new QueryOrderAnswer(OrderQueryOutcome.AuthoritativelyNotFound, null, [], metadata, RequestedClientOrderId: order.ClientOrderId));

        Assert.Equal(OrderStatus.Accepted, order.Status);
        Assert.Equal(Quantity.Zero(3), order.FilledQuantity);
        Assert.Equal(OrderReconciliationState.Unreconciled, order.ReconciliationState);
    }

    [Fact]
    public void Incomplete_fill_history_withholds_terminal_transition()
    {
        ExecHarness h = new();
        LimitOrder order = h.SubmitAndAccept(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));
        h.Client.OrderReport = Report("V-O-1", OrderStatus.Canceled, "1.000", "0.400", clientOrderId: "O-1",
            metadata: new OrderReportMetadata(OrderReportAuthority.Authoritative, OrderReportFreshness.Fresh, FillReportCoverage.Incomplete, At(10)));
        h.Client.Fills = [Fill("V-O-1", "T-1", "0.400", "50000.00", 2)];

        Query(h, order);

        Assert.Equal(OrderStatus.PartiallyFilled, order.Status);
        Assert.Equal(Quantity.Parse("0.400"), order.FilledQuantity);
        Assert.Equal(0.4m, Assert.Single(h.Cache.PositionsOpen()).SignedQuantity);
        Assert.Equal(OrderReconciliationState.Unreconciled, order.ReconciliationState);
    }

    [Fact]
    public void Unavailable_query_leaves_state_unchanged_and_later_query_recovers()
    {
        ExecHarness h = new();
        LimitOrder order = h.SubmitAndAccept(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));
        h.Client.OrderReport = null;
        Query(h, order);
        Assert.Equal(OrderStatus.Accepted, order.Status);
        Assert.Equal(OrderReconciliationState.Unreconciled, order.ReconciliationState);

        h.Client.OrderReport = Report("V-O-1", OrderStatus.Canceled, "1.000", "0.000", clientOrderId: "O-1");
        Query(h, order);
        Assert.Equal(OrderStatus.Canceled, order.Status);
        Assert.Equal(OrderReconciliationState.Reconciled, order.ReconciliationState);
    }

    [Fact]
    public void Cumulative_discrepancy_is_not_booked_until_real_execution_arrives()
    {
        ExecHarness h = new();
        LimitOrder order = h.SubmitAndAccept(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));
        h.Client.OrderReport = Report("V-O-1", OrderStatus.PartiallyFilled, "1.000", "0.400", clientOrderId: "O-1",
            metadata: new OrderReportMetadata(OrderReportAuthority.Authoritative, OrderReportFreshness.Fresh, FillReportCoverage.Incomplete, At(10)));
        Query(h, order);
        Assert.Equal(Quantity.Zero(3), order.FilledQuantity);

        h.Client.OrderReport = Report("V-O-1", OrderStatus.PartiallyFilled, "1.000", "0.400", clientOrderId: "O-1");
        h.Client.Fills = [Fill("V-O-1", "T-REAL", "0.400", "50000.00", 2)];
        Query(h, order);

        Assert.Equal(Quantity.Parse("0.400"), order.FilledQuantity);
        Assert.Equal([new TradeId("T-REAL")], order.TradeIds);
        Assert.Equal(0.4m, Assert.Single(h.Cache.PositionsOpen()).SignedQuantity);
        Assert.Equal(OrderReconciliationState.Reconciled, order.ReconciliationState);
    }

    [Fact]
    public void Venue_order_unknown_to_the_cache_is_adopted_as_an_external_order()
    {
        ExecHarness h = new();

        h.Engine.ReconcileOrderReport(Report("V-100", OrderStatus.Accepted, "1.000", "0.000"), []);

        Order order = Assert.Single(h.Cache.Orders());
        Assert.Equal(new ClientOrderId("O-V-100"), order.ClientOrderId);
        Assert.Equal(StrategyId.External, order.StrategyId);
        Assert.Equal(OrderStatus.Accepted, order.Status);
        Assert.Equal(OrderType.Limit, order.Type);
        Assert.Equal(Price.Parse("50000.00"), order.Price);
        Assert.Equal(At(1), order.TsAccepted);
        Assert.Same(order, h.Cache.OrderForVenueId(new VenueOrderId("V-100")));
        Assert.Equal(["OrderInitialized", "OrderAccepted"], h.OrderEvents.TypeNames);
        Assert.True(h.OrderEvents.Of<OrderAccepted>()[0].Reconciliation);
    }

    [Fact]
    public void External_order_on_a_claimed_instrument_belongs_to_the_claiming_strategy()
    {
        ExecHarness h = new();
        h.Engine.RegisterExternalOrderClaims(TestIds.Strategy, [TestIds.BtcUsdt]);

        h.Engine.ReconcileOrderReport(Report("V-100", OrderStatus.Accepted, "1.000", "0.000"), []);

        Assert.Equal(TestIds.Strategy, Assert.Single(h.Cache.Orders()).StrategyId);
    }

    [Fact]
    public void Instrument_can_be_claimed_by_only_one_strategy()
    {
        ExecHarness h = new();
        h.Engine.RegisterExternalOrderClaims(TestIds.Strategy, [TestIds.BtcUsdt]);

        h.Engine.RegisterExternalOrderClaims(TestIds.Strategy, [TestIds.BtcUsdt]);
        Assert.Throws<InvalidOperationException>(() => h.Engine.RegisterExternalOrderClaims(TestIds.OtherStrategy, [TestIds.BtcUsdt]));
    }

    [Fact]
    public void Report_with_the_client_order_id_of_an_external_order_keeps_that_id()
    {
        ExecHarness h = new();

        h.Engine.ReconcileOrderReport(Report("V-100", OrderStatus.Accepted, "1.000", "0.000", clientOrderId: "MANUAL-1"), []);

        Assert.True(h.Cache.OrderExists(new ClientOrderId("MANUAL-1")));
    }

    [Fact]
    public void External_order_for_an_instrument_missing_from_the_cache_is_skipped()
    {
        ExecHarness h = new();

        h.Engine.ReconcileOrderReport(Report("V-100", OrderStatus.Accepted, "1.000", "0.000", marketKey: TestIds.EthBtc), []);

        Assert.Empty(h.Cache.Orders());
        Assert.Empty(h.OrderEvents.Messages);
    }

    [Fact]
    public void Cached_order_still_in_flight_is_accepted_from_the_report()
    {
        ExecHarness h = new();
        LimitOrder order = TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00");
        h.Submit(order);
        h.Engine.Process(TestEvents.Submitted(order));

        h.Engine.ReconcileOrderReport(Report("V-100", OrderStatus.Accepted, "1.000", "0.000", clientOrderId: "O-1"), []);

        Assert.Equal(OrderStatus.Accepted, order.Status);
        Assert.Equal(new VenueOrderId("V-100"), order.VenueOrderId);
        Assert.Single(h.Cache.Orders());
    }

    [Fact]
    public void Cached_order_is_found_by_venue_order_id_when_the_report_has_no_client_order_id()
    {
        ExecHarness h = new();
        LimitOrder order = h.SubmitAndAccept(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));

        h.Engine.ReconcileOrderReport(Report("V-O-1", OrderStatus.Canceled, "1.000", "0.000"), []);

        Assert.Equal(OrderStatus.Canceled, order.Status);
        Assert.Single(h.Cache.Orders());
    }

    [Fact]
    public void Reported_rejection_rejects_the_in_flight_order_with_the_venue_reason()
    {
        ExecHarness h = new();
        LimitOrder order = TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00");
        h.Submit(order);
        h.Engine.Process(TestEvents.Submitted(order));

        h.Engine.ReconcileOrderReport(Report("V-100", OrderStatus.Rejected, "1.000", "0.000", clientOrderId: "O-1", cancelReason: "INSUFFICIENT_MARGIN"), []);

        Assert.Equal(OrderStatus.Rejected, order.Status);
        OrderRejected rejected = Assert.Single(h.OrderEvents.Of<OrderRejected>());
        Assert.Equal("INSUFFICIENT_MARGIN", rejected.Reason);
        Assert.True(rejected.Reconciliation);
    }

    [Fact]
    public void Fill_reports_are_applied_in_time_order_and_open_a_position()
    {
        ExecHarness h = new();
        LimitOrder order = h.SubmitAndAccept(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50010.00"));
        FillReport later = Fill("V-O-1", "T-LATE", "0.400", "50000.00", atSeconds: 5);
        FillReport earlier = Fill("V-O-1", "T-EARLY", "0.600", "50010.00", atSeconds: 3);

        h.Engine.ReconcileOrderReport(Report("V-O-1", OrderStatus.Filled, "1.000", "1.000", clientOrderId: "O-1", price: "50010.00"), [later, earlier]);

        Assert.Equal(OrderStatus.Filled, order.Status);
        Assert.Equal([new TradeId("T-EARLY"), new TradeId("T-LATE")], order.TradeIds);
        // (0.6 * 50,010 + 0.4 * 50,000) / 1 = 50,006
        Assert.Equal(50_006m, order.AvgPx);
        Position position = Assert.Single(h.Cache.PositionsOpen());
        Assert.Equal(Quantity.Parse("1.000"), position.Quantity);
        Assert.Equal(50_006m, position.AvgPxOpen);
        Assert.All(h.OrderEvents.Of<OrderFilled>(), f => Assert.True(f.Reconciliation));
    }

    [Fact]
    public void Filled_quantity_without_fill_reports_remains_unreconciled()
    {
        ExecHarness h = new();
        LimitOrder order = h.SubmitAndAccept(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));

        h.Engine.ReconcileOrderReport(Report("V-O-1", OrderStatus.PartiallyFilled, "1.000", "0.400", clientOrderId: "O-1", avgPx: 49_990m), []);

        Assert.Equal(OrderStatus.Accepted, order.Status);
        Assert.Equal(Quantity.Zero(3), order.FilledQuantity);
        Assert.Empty(h.OrderEvents.Of<OrderFilled>());
        Assert.Empty(h.Cache.PositionsOpen());
    }

    [Fact]
    public void Fill_quantity_discrepancy_does_not_create_a_synthetic_execution()
    {
        ExecHarness h = new();
        LimitOrder order = h.SubmitAndAccept(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));

        h.Engine.ReconcileOrderReport(
            Report("V-O-1", OrderStatus.PartiallyFilled, "1.000", "0.700", clientOrderId: "O-1", avgPx: 50_000m),
            [Fill("V-O-1", "T-1", "0.500", "50000.00", atSeconds: 2)]);

        // Only the venue execution is booked. The missing 0.200 remains explicitly unreconciled.
        IReadOnlyList<OrderFilled> fills = h.OrderEvents.Of<OrderFilled>();
        Assert.Equal([Quantity.Parse("0.500")], fills.Select(f => f.LastQty));
        Assert.Equal(Quantity.Parse("0.500"), order.FilledQuantity);
    }

    private static PositionStatusReport PositionReport(PositionSide side, string quantity, decimal? avgPx = 50_000m, MarketKey? marketKey = null) =>
        new(TestIds.BinanceAccount, marketKey ?? TestIds.BtcUsdt, side, Quantity.Parse(quantity), At(9), At(10), Guid.NewGuid(), AvgPxOpen: avgPx);

    private static ExecutionMassStatus PositionsOnly(ExecHarness h, params PositionStatusReport[] positions) =>
        new(h.Client.ClientId, TestIds.BinanceAccount, TestIds.Binance, [], [], positions, At(10), Guid.NewGuid());

    // Why: a venue reporting a position the engine did not have was written to the log and then ignored. A node restarted
    // later than its reconciliation window, so that the fill which opened the position was no longer in the reports, came
    // up believing it was flat: it would size the next entry against nothing and manage risk it could not see.
    [Fact]
    public void A_reported_position_the_engine_does_not_have_is_adopted_from_the_venues_average_price()
    {
        ExecHarness h = new();

        h.Engine.ReconcileMassStatus(PositionsOnly(h, PositionReport(PositionSide.Long, "0.250", 61_000m)));

        Position position = Assert.Single(h.Cache.PositionsOpen());
        Assert.Equal((PositionSide.Long, 0.250m, 61_000m), (position.Side, position.Quantity.Value, position.AvgPxOpen));
        Order adopted = Assert.Single(h.Cache.Orders());
        Assert.StartsWith("RECON-POS-", adopted.ClientOrderId.Value, StringComparison.Ordinal);
        Assert.Equal(StrategyId.External, adopted.StrategyId);
        OrderFilled fill = Assert.Single(h.OrderEvents.Of<OrderFilled>());
        Assert.True(fill.Reconciliation);
        Assert.Equal(Money.Zero(Currencies.USDT), fill.Commission);
    }

    [Fact]
    public void An_adopted_position_belongs_to_the_strategy_that_claims_the_instrument()
    {
        ExecHarness h = new();
        h.Engine.RegisterExternalOrderClaims(new StrategyId("Doc-001"), [TestIds.BtcUsdt]);

        h.Engine.ReconcileMassStatus(PositionsOnly(h, PositionReport(PositionSide.Short, "2.000")));

        Position position = Assert.Single(h.Cache.PositionsOpen());
        Assert.Equal((PositionSide.Short, 2.000m, new StrategyId("Doc-001")), (position.Side, position.Quantity.Value, position.StrategyId));
    }

    [Fact]
    public void Only_the_difference_to_what_the_engine_already_holds_is_booked()
    {
        ExecHarness h = new();
        h.Engine.RegisterExternalOrderClaims(TestIds.Strategy, [TestIds.BtcUsdt]);
        h.FillMarket("O-1", OrderSide.Buy, "1.000", "50000.00");

        h.Engine.ReconcileMassStatus(PositionsOnly(h, PositionReport(PositionSide.Long, "1.500")));

        // The claiming strategy owns both, so netting leaves one position of the size the venue reports.
        Assert.Equal(1.500m, Assert.Single(h.Cache.PositionsOpen()).SignedQuantity);
        Assert.Equal(Quantity.Parse("0.500"), h.Cache.Orders().Single(o => o.ClientOrderId.Value.StartsWith("RECON-POS-", StringComparison.Ordinal)).FilledQuantity);
    }

    [Fact]
    public void A_position_the_engine_and_the_venue_agree_on_is_left_alone()
    {
        ExecHarness h = new();
        h.FillMarket("O-1", OrderSide.Buy, "1.000", "50000.00");
        int events = h.OrderEvents.Messages.Count;

        h.Engine.ReconcileMassStatus(PositionsOnly(h, PositionReport(PositionSide.Long, "1.000")));

        Assert.Equal(events, h.OrderEvents.Messages.Count);
        Assert.Single(h.Cache.Orders());
    }

    // A position cannot be booked without a price, and inventing one would put a wrong average price into every later
    // profit figure, so it is refused and said so in the log.
    [Fact]
    public void A_reported_position_with_no_price_anywhere_is_not_adopted()
    {
        ExecHarness h = new();

        h.Engine.ReconcileMassStatus(PositionsOnly(h, PositionReport(PositionSide.Long, "1.000", avgPx: null)));

        Assert.Empty(h.Cache.PositionsOpen());
        Assert.Empty(h.Cache.Orders());
    }

    [Fact]
    public void A_reported_position_on_an_unknown_instrument_is_not_adopted()
    {
        ExecHarness h = new();
        MarketKey unknown = MarketKey.Parse("bx-market:v2/BINANCE/SOLUSDT");

        h.Engine.ReconcileMassStatus(PositionsOnly(h, PositionReport(PositionSide.Long, "1.000", marketKey: unknown)));

        Assert.Empty(h.Cache.PositionsOpen());
    }

    [Fact]
    public void Reconciling_the_same_mass_status_twice_changes_nothing_the_second_time()
    {
        ExecHarness h = new();
        LimitOrder order = h.SubmitAndAccept(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));
        ExecutionMassStatus status = new(
            h.Client.ClientId, TestIds.BinanceAccount, TestIds.Binance,
            [Report("V-O-1", OrderStatus.Filled, "1.000", "1.000", clientOrderId: "O-1")],
            [Fill("V-O-1", "T-1", "1.000", "50000.00", atSeconds: 2, commission: "4")],
            [new PositionStatusReport(TestIds.BinanceAccount, TestIds.BtcUsdt, PositionSide.Long, Quantity.Parse("1.000"), At(9), At(10), Guid.NewGuid())],
            At(10), Guid.NewGuid());

        h.Engine.ReconcileMassStatus(status);
        int eventsAfterFirst = h.OrderEvents.Messages.Count + h.PositionEvents.Messages.Count;
        h.Engine.ReconcileMassStatus(status);

        Assert.Equal(eventsAfterFirst, h.OrderEvents.Messages.Count + h.PositionEvents.Messages.Count);
        Assert.Equal(Quantity.Parse("1.000"), order.FilledQuantity);
        Assert.Equal(Money.Parse("4 USDT"), order.Commissions[Currencies.USDT]);
        Assert.Equal(1.000m, Assert.Single(h.Cache.PositionsOpen()).SignedQuantity);
    }

    [Fact]
    public void Mass_status_pairs_each_order_report_with_its_own_fills()
    {
        ExecHarness h = new();
        LimitOrder a = h.SubmitAndAccept(TestOrders.Limit("O-A", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));
        LimitOrder b = h.SubmitAndAccept(TestOrders.Limit("O-B", TestIds.BtcUsdt, OrderSide.Buy, "2.000", "49000.00"));
        ExecutionMassStatus status = new(
            h.Client.ClientId, TestIds.BinanceAccount, TestIds.Binance,
            [
                Report("V-O-A", OrderStatus.Filled, "1.000", "1.000", clientOrderId: "O-A"),
                Report("V-O-B", OrderStatus.PartiallyFilled, "2.000", "0.500", clientOrderId: "O-B", price: "49000.00"),
            ],
            [Fill("V-O-B", "T-B", "0.500", "49000.00", atSeconds: 4), Fill("V-O-A", "T-A", "1.000", "50000.00", atSeconds: 2)],
            [],
            At(10), Guid.NewGuid());

        h.Engine.ReconcileMassStatus(status);

        Assert.Equal([new TradeId("T-A")], a.TradeIds);
        Assert.Equal([new TradeId("T-B")], b.TradeIds);
        Assert.Equal(OrderStatus.Filled, a.Status);
        Assert.Equal(OrderStatus.PartiallyFilled, b.Status);
    }

    [Theory]
    [InlineData(OrderStatus.Canceled)]
    [InlineData(OrderStatus.Expired)]
    public void Reported_terminal_status_closes_the_open_order(OrderStatus reported)
    {
        ExecHarness h = new();
        LimitOrder order = h.SubmitAndAccept(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));

        h.Engine.ReconcileOrderReport(Report("V-O-1", reported, "1.000", "0.000", clientOrderId: "O-1"), []);

        Assert.Equal(reported, order.Status);
        Assert.True(h.Cache.IsOrderClosed(order.ClientOrderId));
        Assert.Equal(At(9), order.TsClosed);
    }

    [Fact]
    public void Quantity_and_price_changed_at_the_venue_are_taken_over()
    {
        ExecHarness h = new();
        LimitOrder order = h.SubmitAndAccept(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));

        h.Engine.ReconcileOrderReport(Report("V-O-1", OrderStatus.Accepted, "2.000", "0.000", clientOrderId: "O-1", price: "49500.00"), []);

        Assert.Equal(Quantity.Parse("2.000"), order.Quantity);
        Assert.Equal(Price.Parse("49500.00"), order.Price);
        Assert.True(Assert.Single(h.OrderEvents.Of<OrderUpdated>()).Reconciliation);
    }

    [Fact]
    public void Report_that_matches_the_cached_order_generates_no_events()
    {
        ExecHarness h = new();
        h.SubmitAndAccept(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));
        h.OrderEvents.Messages.Clear();

        h.Engine.ReconcileOrderReport(Report("V-O-1", OrderStatus.Accepted, "1.000", "0.000", clientOrderId: "O-1"), []);

        Assert.Empty(h.OrderEvents.Messages);
    }

    [Fact]
    public void Reported_trigger_time_triggers_an_accepted_stop_order()
    {
        ExecHarness h = new();
        StopLimitOrder order = h.SubmitAndAccept(TestOrders.StopLimit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "51000.00", "50900.00"));

        h.Engine.ReconcileOrderReport(
            Report("V-O-1", OrderStatus.Triggered, "1.000", "0.000", clientOrderId: "O-1", type: OrderType.StopLimit, price: "51000.00", trigger: "50900.00", tsTriggered: At(7)), []);

        Assert.Equal(OrderStatus.Triggered, order.Status);
        Assert.Equal(At(7), Assert.Single(h.OrderEvents.Of<OrderTriggered>()).EventTime);
    }

    [Fact]
    public void External_stop_order_is_rebuilt_with_its_trigger_price()
    {
        ExecHarness h = new();

        h.Engine.ReconcileOrderReport(Report("V-200", OrderStatus.Accepted, "1.000", "0.000", side: OrderSide.Sell, type: OrderType.StopMarket, price: null, trigger: "45000.00"), []);

        StopMarketOrder order = Assert.IsType<StopMarketOrder>(Assert.Single(h.Cache.Orders()));
        Assert.Equal(Price.Parse("45000.00"), order.TriggerPrice);
        Assert.Equal(OrderSide.Sell, order.Side);
    }

    // Why: R10.8 made the check periodic, and a check that runs for ever needs a number a host can watch rather than a
    // log nobody reads. Every time the engine takes the venue's word - a fill it never received, an order it had never
    // heard of, a position it was not carrying - is counted, and a count that keeps climbing while a node runs is the
    // node and the venue drifting apart.
    [Fact]
    public void Every_difference_the_engine_took_the_venues_word_on_is_counted()
    {
        ExecHarness h = new();
        LimitOrder order = h.SubmitAndAccept(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));

        Assert.Equal(0, h.Engine.ReconciliationCount);
        Assert.Equal(0, h.Engine.ReconciledDifferences);
        Assert.Null(h.Engine.LastReconciliation);

        // A fill the node never received, and an order it had never heard of, in one report.
        h.Engine.ReconcileMassStatus(new ExecutionMassStatus(
            h.Client.ClientId, TestIds.BinanceAccount, TestIds.Binance,
            [
                Report("V-O-1", OrderStatus.Filled, "1.000", "1.000", clientOrderId: "O-1"),
                Report("V-EXT", OrderStatus.Accepted, "0.400", "0.000", side: OrderSide.Sell, price: "60000.00"),
            ],
            [Fill("V-O-1", "T-1", "1.000", "50000.00", atSeconds: 2)],
            [],
            At(10), Guid.NewGuid()));

        Assert.Equal(1, h.Engine.ReconciliationCount);
        Assert.Equal(2, h.Engine.ReconciledDifferences);
        Assert.Equal(h.Clock.Timestamp, h.Engine.LastReconciliation);
        Assert.Equal(Quantity.Parse("1.000"), order.FilledQuantity);

        // The same report again says the same thing, so there is nothing new to take its word on.
        h.Engine.ReconcileMassStatus(new ExecutionMassStatus(
            h.Client.ClientId, TestIds.BinanceAccount, TestIds.Binance,
            [Report("V-O-1", OrderStatus.Filled, "1.000", "1.000", clientOrderId: "O-1")],
            [Fill("V-O-1", "T-1", "1.000", "50000.00", atSeconds: 2)],
            [],
            At(10), Guid.NewGuid()));

        Assert.Equal(2, h.Engine.ReconciliationCount);
        Assert.Equal(2, h.Engine.ReconciledDifferences);
    }
}
