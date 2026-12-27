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
        UnixNanos? tsTriggered = null) => new(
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
            TsTriggered: tsTriggered);

    private static FillReport Fill(string venueOrderId, string tradeId, string quantity, string price, int atSeconds, OrderSide side = OrderSide.Buy, string commission = "0") => new(
        TestIds.BinanceAccount, TestIds.BtcUsdt, new VenueOrderId(venueOrderId), new TradeId(tradeId), side, Quantity.Parse(quantity), Price.Parse(price),
        Money.Parse($"{commission} USDT"), LiquiditySide.Maker, At(atSeconds), At(atSeconds), Guid.NewGuid());

    [Theory]
    [InlineData(OrderStatus.Rejected)]
    [InlineData(OrderStatus.Denied)]
    [InlineData(OrderStatus.Expired)]
    public void A_late_trade_on_a_refused_entry_cannot_open_a_position(OrderStatus terminal)
    {
        ExecHarness h = new();
        MarketOrder order = TestOrders.Market("refused", TestIds.BtcUsdt, OrderSide.Buy, "1.000");
        h.Cache.AddOrder(order);
        OrderEvent ended = terminal switch
        {
            OrderStatus.Rejected => TestEvents.Rejected(order, "refused"),
            OrderStatus.Expired => TestEvents.Expired(order),
            _ => new OrderDenied(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId,
                "denied", Guid.NewGuid(), At(1), At(1)),
        };
        h.Engine.Process(ended);
        h.OrderEvents.Messages.Clear();
        h.Engine.Process(TestEvents.Filled(order, "late", "1.000", "50000.00"));
        Assert.Equal(terminal, order.Status);
        Assert.Empty(order.TradeIds);
        Assert.Empty(h.Cache.Positions());
        Assert.Empty(h.OrderEvents.Messages);
        Assert.Empty(h.PositionEvents.Messages);
    }

    [Fact]
    public void Refused_fills_cannot_flip_a_position_or_publish_a_trade()
    {
        ExecHarness h = new();
        h.FillMarket("buy", OrderSide.Buy, "1.000", "50000.00");
        LimitOrder order = h.SubmitAndAccept(TestOrders.Limit("sell", TestIds.BtcUsdt, OrderSide.Sell, "2.000", "50000.00"));
        h.Engine.Process(TestEvents.Expired(order));
        h.OrderEvents.Messages.Clear();
        h.PositionEvents.Messages.Clear();

        h.Engine.Process(TestEvents.Filled(order, "late", "2.000", "50000.00"));

        Assert.Empty(order.TradeIds);
        Assert.Null(order.PositionId);
        Assert.Equal(1m, Assert.Single(h.Cache.Positions()).SignedQuantity);
        Assert.Empty(h.OrderEvents.Messages);
        Assert.Empty(h.PositionEvents.Messages);
    }

    [Fact]
    public void Reconciliation_submits_a_released_order_before_applying_the_fill_once()
    {
        ExecHarness h = new();
        LimitOrder order = TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00");
        h.Cache.AddOrder(order);
        h.Engine.Process(new OrderReleased(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId,
            Price.Parse("50000.00"), Guid.NewGuid(), At(1), At(1)));
        OrderStatusReport report = Report("V-O-1", OrderStatus.Filled, "1.000", "1.000", "O-1");
        FillReport trade = Fill("V-O-1", "T-1", "1.000", "50000.00", 4);

        h.Engine.ReconcileOrderReport(report, [trade]);
        h.Engine.ReconcileOrderReport(report, [trade]);

        Assert.Equal(OrderStatus.Filled, order.Status);
        Assert.Single(order.Events.OfType<OrderSubmitted>());
        Assert.Single(h.OrderEvents.Of<OrderFilled>());
        Assert.Equal(1m, Assert.Single(h.Cache.Positions()).SignedQuantity);
    }

    [Fact]
    public void A_lagging_fill_page_never_adds_to_the_reported_total()
    {
        ExecHarness h = new();
        LimitOrder order = h.SubmitAndAccept(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));
        OrderStatusReport report = Report("V-O-1", OrderStatus.PartiallyFilled, "1.000", "0.400", "O-1");
        FillReport oldTrade = Fill("V-O-1", "late", "0.400", "50000.00", 4);
        h.Engine.ReconcileOrderReport(report, []);
        h.Engine.ReconcileOrderReport(report, [oldTrade]);
        Assert.Equal(0.4m, order.FilledQuantity.Value);
        Assert.Single(h.OrderEvents.Of<OrderFilled>());

        h.Engine.Process(TestEvents.Filled(order, "late", "0.400", "50000.00", ts: At(4)));
        Assert.Equal(0.4m, order.FilledQuantity.Value);
        FillReport next = Fill("V-O-1", "new", "0.200", "50100.00", 10);
        OrderStatusReport updated = report with { FilledQuantity = Quantity.Parse("0.600"), TsLast = At(11) };
        h.Engine.ReconcileOrderReport(updated, [oldTrade, next]);
        h.Engine.ReconcileOrderReport(updated, [oldTrade, next]);
        Assert.Equal(0.6m, Assert.Single(h.Cache.Positions()).SignedQuantity);
        Assert.Equal(next.TradeId, order.TradeIds.Last());
    }

    [Fact]
    public void A_stale_page_cannot_supply_the_price_or_fee_for_the_new_delta()
    {
        ExecHarness h = new();
        LimitOrder order = h.SubmitAndAccept(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));
        OrderStatusReport report = Report("V-O-1", OrderStatus.PartiallyFilled, "1.000", "0.400", "O-1", avgPx: 100m);
        h.Engine.ReconcileOrderReport(report, []);
        FillReport stale = Fill("V-O-1", "old", "0.200", "100.00", 4, commission: "3");
        h.Engine.ReconcileOrderReport(report with { FilledQuantity = Quantity.Parse("0.600"), AvgPx = 110m, TsLast = At(11) }, [stale]);
        OrderFilled delta = order.Events.OfType<OrderFilled>().Last();
        Assert.Equal(110m, order.AvgPx);
        Assert.Equal(130m, delta.LastPx.Value);
        Assert.Equal(0m, delta.Commission.Amount);
        Assert.DoesNotContain(stale.TradeId, order.TradeIds);
        h.Engine.Process(TestEvents.Filled(order, "fresh", "0.100", "120.00", ts: At(12)));
        Assert.Equal(0.7m, order.FilledQuantity.Value);
    }

    [Fact]
    public void A_rejected_fill_leaves_the_trade_id_available_for_the_correct_execution()
    {
        ExecHarness h = new();
        LimitOrder order = h.SubmitAndAccept(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));
        OrderFilled fill = TestEvents.Filled(order, "venue", "0.400", "50000.00", "1");
        int count = order.Events.Count;
        Assert.Throws<ArgumentException>(() => order.Apply(fill with { LastQty = Quantity.Zero(3) }));
        Assert.Throws<ArgumentException>(() => order.Apply(fill with { MarketKey = TestIds.EthUsdt }));
        Assert.Throws<ArgumentException>(() => order.Apply(fill with { OrderSide = OrderSide.Sell }));
        Assert.Equal(count, order.Events.Count);
        Assert.Empty(order.TradeIds);
        h.Engine.Process(fill);
        Assert.Equal(0.4m, order.FilledQuantity.Value);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Reconciled_entry_releases_both_exits_only_once(bool withTrade)
    {
        ExecHarness h = new();
        OrderList bracket = new Bytex.Core.Trading.OrderFactory(TestIds.ModuleHost, TestIds.Strategy, h.Clock)
            .BracketOrder(TestIds.BtcUsdt, OrderSide.Buy, Quantity.Parse("1.000"), Price.Parse("45000.00"), Price.Parse("55000.00"));
        h.Engine.Execute(new SubmitOrderList(TestIds.ModuleHost, TestIds.Strategy, bracket, null, null, null, Guid.NewGuid(), At(1)));
        h.Client.EmitAccepted(bracket.First, "venue");
        Assert.Single(h.Client.Received<SubmitOrder>());
        OrderStatusReport report = Report("venue", OrderStatus.Filled, "1.000", "1.000", bracket.First.ClientOrderId.Value,
            type: OrderType.Market, price: null, avgPx: 50000m);
        FillReport[] fills = withTrade ? [Fill("venue", "trade", "1.000", "50000.00", 6)] : [];

        h.Engine.ReconcileOrderReport(report, fills);
        h.Engine.ReconcileOrderReport(report, fills);

        Assert.Equal(bracket.Orders, h.Client.Received<SubmitOrder>().Select(c => c.Order));
    }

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
        // The ordinary case, and the one that would make the command unusable if it were wrong: asking must not be
        // able to alter anything by itself. A strategy that polls an order would otherwise fill its own position.
        ExecHarness h = new();
        MarketOrder order = h.FillMarket("O-1", OrderSide.Buy, "1.000", "50000.00");
        h.OrderEvents.Messages.Clear();
        h.Client.OrderReport = Report("V-O-1", OrderStatus.Filled, "1.000", "1.000", clientOrderId: "O-1", type: OrderType.Market, price: null, avgPx: 50_000m);
        h.Client.Fills = [Fill("V-O-1", order.TradeIds[0].Value, "1.000", "50000.00", 1)];

        h.Bus.Send(
            Endpoints.OrderCoordinatorExecute,
            new QueryOrder(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId, order.VenueOrderId, null, Guid.NewGuid(), h.Clock.Timestamp));

        Assert.Empty(h.OrderEvents.TypeNames);
        Assert.Equal(Quantity.Parse("1.000"), h.Cache.Order(order.ClientOrderId)!.FilledQuantity);
    }

    [Fact]
    public void A_query_the_venue_cannot_answer_changes_nothing_either()
    {
        // A venue that has never heard of the order, or a client that cannot ask after one: nothing comes back, so
        // nothing is applied. What must not happen is the order being treated as gone.
        ExecHarness h = new();
        LimitOrder order = h.SubmitAndAccept(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));
        h.OrderEvents.Messages.Clear();
        h.Client.OrderReport = null;

        h.Bus.Send(
            Endpoints.OrderCoordinatorExecute,
            new QueryOrder(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId, order.VenueOrderId, null, Guid.NewGuid(), h.Clock.Timestamp));

        Assert.Empty(h.OrderEvents.TypeNames);
        Assert.Equal(OrderStatus.Accepted, h.Cache.Order(order.ClientOrderId)!.Status);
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
    public void Filled_quantity_without_fill_reports_is_synthesised_at_the_reported_average_price()
    {
        ExecHarness h = new();
        LimitOrder order = h.SubmitAndAccept(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));

        h.Engine.ReconcileOrderReport(Report("V-O-1", OrderStatus.PartiallyFilled, "1.000", "0.400", clientOrderId: "O-1", avgPx: 49_990m), []);

        Assert.Equal(OrderStatus.PartiallyFilled, order.Status);
        Assert.Equal(Quantity.Parse("0.400"), order.FilledQuantity);
        Assert.Equal(49_990m, order.AvgPx);
        OrderFilled synthetic = Assert.Single(h.OrderEvents.Of<OrderFilled>());
        Assert.StartsWith("RECON-V-O-1", synthetic.TradeId.Value, StringComparison.Ordinal);
        Assert.Equal(Money.Parse("0 USDT"), synthetic.Commission);
        Assert.Equal(0.4m, Assert.Single(h.Cache.PositionsOpen()).SignedQuantity);
    }

    [Fact]
    public void Only_the_quantity_missing_after_the_fill_reports_is_synthesised()
    {
        ExecHarness h = new();
        LimitOrder order = h.SubmitAndAccept(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));

        h.Engine.ReconcileOrderReport(
            Report("V-O-1", OrderStatus.PartiallyFilled, "1.000", "0.700", clientOrderId: "O-1", avgPx: 50_000m),
            [Fill("V-O-1", "T-1", "0.500", "50000.00", atSeconds: 2)]);

        // 0.700 reported - 0.500 from the fill report = 0.200 synthesised.
        IReadOnlyList<OrderFilled> fills = h.OrderEvents.Of<OrderFilled>();
        Assert.Equal([Quantity.Parse("0.500"), Quantity.Parse("0.200")], fills.Select(f => f.LastQty));
        Assert.Equal(Quantity.Parse("0.700"), order.FilledQuantity);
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

    [Fact]
    public void Missing_execution_price_is_the_residual_of_the_cumulative_cost()
    {
        ExecHarness h = new();
        var order = h.SubmitAndAccept(TestOrders.Limit("A", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));
        var report = Report("V-A", OrderStatus.PartiallyFilled, "1.000", "0.800", "A", avgPx: 49995m);
        h.Engine.ReconcileOrderReport(report, [Fill("V-A", "T", "0.600", "50000.00", 2)]);
        Assert.Equal(49980m, order.Events.OfType<OrderFilled>().Last().LastPx.Value);
        Assert.Equal(49995m, order.AvgPx);
        Assert.Equal(49995m, Assert.Single(h.Cache.PositionsOpen()).AvgPxOpen);
    }

    [Fact]
    public void A_split_reversal_reconciles_without_a_new_difference()
    {
        ExecHarness h = new();
        h.FillMarket("A", OrderSide.Buy, "1.000", "50000.00");
        h.FillMarket("B", OrderSide.Sell, "1.500", "51000.00");
        h.Engine.ReconcileOrderReport(Report("V-B", OrderStatus.Filled, "1.500", "1.500", "B", OrderSide.Sell, OrderType.Market, null),
            [Fill("V-B", "T-B", "1.500", "51000.00", 1, OrderSide.Sell)]);
        Assert.Equal(0, h.Engine.ReconciledDifferences);
        Assert.Equal(-.5m, Assert.Single(h.Cache.PositionsOpen()).SignedQuantity);
    }

    [Fact]
    public void Reported_trigger_without_an_explicit_time_uses_last_venue_update_once()
    {
        ExecHarness h = new();
        var order = h.SubmitAndAccept(TestOrders.StopLimit("A", TestIds.BtcUsdt, OrderSide.Sell, "1.000", "49000.00", "49100.00"));
        var report = Report("V-A", OrderStatus.Triggered, "1.000", "0.000", "A", OrderSide.Sell, OrderType.StopLimit, "49000.00", "49100.00");
        h.Engine.ReconcileOrderReport(report, []);
        h.Engine.ReconcileOrderReport(report, []);
        Assert.Equal(OrderStatus.Triggered, order.Status);
        Assert.Equal(report.TsLast, Assert.Single(order.Events.OfType<OrderTriggered>()).EventTime);
        Assert.Equal(1, h.Engine.ReconciledDifferences);
    }

    [Fact]
    public void Resting_market_to_limit_gets_its_first_price_exactly_once()
    {
        ExecHarness h = new();
        var order = h.SubmitAndAccept(MarketToLimitOrder.Create(TestOrders.Params("A", TestIds.BtcUsdt, OrderSide.Buy, "1.000")));
        var report = Report("V-A", OrderStatus.PartiallyFilled, "1.000", "0.400", "A", type: OrderType.MarketToLimit, price: "49950.00", avgPx: 50000m);
        h.Engine.ReconcileOrderReport(report, []);
        h.Engine.ReconcileOrderReport(report, []);
        Assert.Equal(report.Price, order.Price);
        Assert.Equal(.6m, order.LeavesQuantity.Value);
        Assert.Single(order.Events.OfType<OrderUpdated>());
    }

    [Fact]
    public void Reconciled_price_and_size_ignore_padding_but_count_real_amendments()
    {
        ExecHarness h = new();
        var order = h.SubmitAndAccept(TestOrders.Limit("A", TestIds.BtcUsdt, OrderSide.Buy, "1", "50000"));
        var report = Report("V-A", OrderStatus.Accepted, "1.000", "0.000", "A");
        h.Engine.ReconcileOrderReport(report, []);
        Assert.Empty(order.Events.OfType<OrderUpdated>());
        h.Engine.ReconcileOrderReport(report with { Price = Price.Parse("49000.00") }, []);
        Assert.Single(order.Events.OfType<OrderUpdated>());
        Assert.Equal(1, h.Engine.ReconciledDifferences);
    }

    [Theory]
    [InlineData(OrderStatus.Rejected)]
    [InlineData(OrderStatus.Expired)]
    [InlineData(OrderStatus.Canceled)]
    public void An_accepted_order_takes_the_terminal_reason_once_and_counts_one_difference(OrderStatus terminal)
    {
        ExecHarness h = new();
        var order = h.SubmitAndAccept(TestOrders.Limit("A", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));
        var report = Report("V-A", terminal, "1.000", "0.000", "A", cancelReason: "venue refusal");
        h.Engine.ReconcileOrderReport(report, []);
        h.Engine.ReconcileOrderReport(report, []);
        Assert.Equal(terminal, order.Status);
        Assert.Equal(report.TsLast, order.LastEvent.EventTime);
        Assert.True(order.LastEvent.Reconciliation);
        if (terminal == OrderStatus.Rejected)
        {
            Assert.Equal("venue refusal", Assert.IsType<OrderRejected>(order.LastEvent).Reason);
        }

        Assert.Equal(1, h.Engine.ReconciledDifferences);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Venue_fills_use_the_quote_currency_and_keep_the_fee_asset_even_without_open_order_reports(bool omitted)
    {
        ExecHarness h = new();
        var order = h.SubmitAndAccept(TestOrders.Limit("A", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));
        var trade = Fill("V-A", "T", "1.000", "50000.00", 2) with { Commission = new Money(.01m, Currencies.BTC) };
        ExecutionMassStatus status = new(h.Client.ClientId, TestIds.BinanceAccount, TestIds.Binance,
            omitted ? [] : [Report("V-A", OrderStatus.Filled, "1.000", "1.000", "A")], [trade],
            [PositionReport(PositionSide.Long, "1.000")], At(10), Guid.NewGuid());
        h.Engine.ReconcileMassStatus(status);
        h.Engine.ReconcileMassStatus(status);

        Assert.Equal(OrderStatus.Filled, order.Status);
        var fill = Assert.Single(order.Events.OfType<OrderFilled>());
        Assert.Equal(Currencies.USDT, fill.Currency);
        Assert.Equal(trade.Commission, fill.Commission);
        Assert.Equal(TestIds.Strategy, Assert.Single(h.Cache.PositionsOpen()).StrategyId);
        Assert.Equal(1, h.Engine.ReconciledDifferences);
    }

    [Fact]
    public void Fill_history_alone_cannot_overwrite_a_different_account_market_or_synthetic_delta()
    {
        ExecHarness h = new();
        var order = h.SubmitAndAccept(TestOrders.Limit("A", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));
        h.Engine.ReconcileOrderReport(Report("V-A", OrderStatus.PartiallyFilled, "1.000", "0.500", "A", avgPx: 50000m), []);
        var trade = Fill("V-A", "old", "0.500", "50000.00", 2);
        h.Engine.ReconcileMassStatus(new ExecutionMassStatus(h.Client.ClientId, TestIds.BinanceAccount, TestIds.Binance, [],
            [trade, trade with { AccountId = new AccountId("OTHER-001"), TradeId = new TradeId("X"), EventTime = At(11) },
                trade with { MarketKey = TestIds.EthUsdt, TradeId = new TradeId("Y"), EventTime = At(12) }],
            [], At(13), Guid.NewGuid()));
        Assert.Equal(.5m, order.FilledQuantity.Value);
        Assert.Equal(1, h.Engine.ReconciledDifferences);
    }

    [Fact]
    public void Each_adopted_position_counts_once_and_order_ids_survive_a_sequence_restart()
    {
        ExecHarness h = new();
        h.Engine.ReconcileMassStatus(PositionsOnly(h, PositionReport(PositionSide.Long, "0.500")));
        long adopted = h.Engine.ReconciledDifferences;
        h.Engine.Reset();
        var larger = PositionsOnly(h, PositionReport(PositionSide.Long, "0.750"));
        h.Engine.ReconcileMassStatus(larger);
        h.Engine.ReconcileMassStatus(larger);
        Assert.Equal(1, adopted);
        Assert.Equal(1, h.Engine.ReconciledDifferences);
        Assert.Equal(.75m, Assert.Single(h.Cache.PositionsOpen()).SignedQuantity);
        Assert.Equal(2, h.Cache.Orders().Count);
    }

    [Theory]
    [InlineData(PositionSide.Long, "0.250", 0.25)]
    [InlineData(PositionSide.Flat, "0.000", 0)]
    [InlineData(PositionSide.Short, "0.500", -0.5)]
    public void Unclaimed_position_reductions_close_the_actual_strategy_before_adopting_any_remainder(PositionSide side, string size, double expected)
    {
        ExecHarness h = new();
        var entry = h.FillMarket("A", OrderSide.Buy, "1.000", "50000.00");
        var status = PositionsOnly(h, PositionReport(side, size, 51000m));
        h.Engine.ReconcileMassStatus(status);
        h.Engine.ReconcileMassStatus(status);
        if (side == PositionSide.Flat)
        {
            Assert.Empty(h.Cache.PositionsOpen());
        }
        else
        {
            var position = Assert.Single(h.Cache.PositionsOpen());
            Assert.Equal((decimal)expected, position.SignedQuantity);
            if (side == PositionSide.Long)
            {
                Assert.Equal(TestIds.Strategy, position.StrategyId);
                Assert.Equal(entry.PositionId, position.Id);
            }
        }

        if (side != PositionSide.Long)
        {
            Assert.Equal(TestIds.Strategy, Assert.Single(h.PositionEvents.Of<PositionClosed>()).StrategyId);
        }

        Assert.Equal(1, h.Engine.ReconciledDifferences);
    }

    [Fact]
    public void Hedged_venue_reports_reconcile_only_the_named_leg()
    {
        ExecHarness h = new(clientOms: OmsType.Hedging);
        var buy = h.FillMarket("A", OrderSide.Buy, "1.000", "50000.00", commandPositionId: new PositionId("LONG"));
        var sell = h.FillMarket("B", OrderSide.Sell, "0.750", "51000.00", commandPositionId: new PositionId("SHORT"));
        var up = PositionReport(PositionSide.Long, "1.000") with { VenuePositionId = buy.PositionId };
        var down = PositionReport(PositionSide.Short, "0.750") with { VenuePositionId = sell.PositionId };
        h.Engine.ReconcileMassStatus(PositionsOnly(h, up, down));
        Assert.Equal(0, h.Engine.ReconciledDifferences);
        h.Engine.ReconcileMassStatus(PositionsOnly(h, up with { Quantity = Quantity.Parse("0.400") }, down));
        Assert.Equal(.4m, h.Cache.Position(buy.PositionId!.Value)!.SignedQuantity);
        Assert.Equal(-.75m, h.Cache.Position(sell.PositionId!.Value)!.SignedQuantity);
        Assert.Equal(1, h.Engine.ReconciledDifferences);
    }

    [Fact]
    public void Missing_execution_can_average_between_price_ticks()
    {
        ExecHarness h = new();
        var order = h.SubmitAndAccept(TestOrders.Limit("A", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));
        h.Engine.Process(TestEvents.Filled(order, "known", "0.400", "50000.00"));
        h.Engine.ReconcileOrderReport(Report("V-A", OrderStatus.PartiallyFilled, "1.000", "0.800", "A", avgPx: 50000.0075m), []);
        Assert.Equal(50000.015m, order.Events.OfType<OrderFilled>().Last().LastPx.Value);
        Assert.Equal(50000.0075m, order.AvgPx);
        Assert.Equal(50000.0075m, Assert.Single(h.Cache.PositionsOpen()).AvgPxOpen);
    }

    [Theory]
    [InlineData(TrailingOffsetType.Price, 100)]
    [InlineData(TrailingOffsetType.Ticks, 10000)]
    [InlineData(TrailingOffsetType.BasisPoints, 20)]
    public void Restored_trailing_limits_recover_the_gap_in_the_original_offset_units(TrailingOffsetType type, decimal expected)
    {
        ExecHarness h = new();
        var report = Report("V-T", OrderStatus.Accepted, "0.100", "0.000", "T", OrderSide.Sell,
            OrderType.TrailingStopLimit, "49900.00", "50000.00") with { TrailingOffset = 100m, TrailingOffsetType = type };
        h.Engine.ReconcileOrderReport(report, []);
        var order = Assert.IsType<TrailingStopLimitOrder>(Assert.Single(h.Cache.Orders()));
        Assert.Equal(expected, order.LimitOffset);
        Assert.Equal(report.Price, order.Price);
        Assert.Equal(report.TriggerPrice, order.TriggerPrice);
    }

    [Fact]
    public void A_missing_GTD_expiry_does_not_hide_the_next_resting_order()
    {
        ExecHarness h = new();
        var first = Report("V-1", OrderStatus.Accepted, "0.050", "0.000") with { TimeInForce = TimeInForce.Gtd };
        var second = Report("V-2", OrderStatus.Accepted, "0.010", "0.000") with { TimeInForce = TimeInForce.Gtd, ExpireTime = At(500) };
        ExecutionMassStatus batch = new(h.Client.ClientId, TestIds.BinanceAccount, TestIds.Binance, [first, second], [], [], At(10), Guid.NewGuid());
        h.Engine.ReconcileMassStatus(batch);
        h.Engine.ReconcileMassStatus(batch);
        Assert.Equal(2, h.Cache.OrdersOpen().Count);
        var unknown = h.Cache.OrderForVenueId(first.VenueOrderId)!;
        Assert.Null(unknown.ExpireTime);
        Assert.Equal(TimeInForce.Gtc, unknown.TimeInForce);
        var known = h.Cache.OrderForVenueId(second.VenueOrderId)!;
        Assert.Equal(At(500), known.ExpireTime);
        Assert.Equal(TimeInForce.Gtd, known.TimeInForce);
        h.Engine.ReconcileOrderReport(first with { OrderStatus = OrderStatus.Expired }, []);
        Assert.True(unknown.IsClosed);
        Assert.Same(known, Assert.Single(h.Cache.OrdersOpen()));
    }

    [Theory]
    [InlineData(OrderStatus.Accepted, "0.000")]
    [InlineData(OrderStatus.PartiallyFilled, "0.400")]
    public void Reconciling_an_open_venue_report_clears_stuck_pending_cancel_and_unlocks_future_cancels(OrderStatus openStatus, string filledQty)
    {
        ExecHarness h = new();
        LimitOrder order = h.SubmitAndAccept(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));
        if (openStatus == OrderStatus.PartiallyFilled)
        {
            h.Engine.Process(TestEvents.Filled(order, "T-1", filledQty, "50000.00"));
        }

        h.Engine.Execute(new CancelOrder(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId, order.VenueOrderId, null, Guid.NewGuid(), At(2)));
        h.Engine.Process(TestEvents.PendingCancel(order));
        Assert.Equal(OrderStatus.PendingCancel, order.Status);
        Assert.True(h.Cache.IsOrderPendingCancelLocal(order.ClientOrderId));

        int cancelsBefore = h.Client.Received<CancelOrder>().Count();
        h.OrderEvents.Messages.Clear();
        long differencesBefore = h.Engine.ReconciledDifferences;

        OrderStatusReport stillOpen = Report("V-O-1", openStatus, "1.000", filledQty, "O-1");
        h.Engine.ReconcileOrderReport(stillOpen, []);

        Assert.Equal(openStatus, order.Status);
        Assert.False(h.Cache.IsOrderPendingCancelLocal(order.ClientOrderId));
        OrderCancelRejected rejected = Assert.Single(h.OrderEvents.Of<OrderCancelRejected>());
        Assert.True(rejected.Reconciliation);
        Assert.Equal(differencesBefore + 1, h.Engine.ReconciledDifferences);

        // Idempotent second reconciliation produces no extra events or differences.
        h.OrderEvents.Messages.Clear();
        h.Engine.ReconcileOrderReport(stillOpen, []);
        Assert.Empty(h.OrderEvents.Messages);
        Assert.Equal(differencesBefore + 1, h.Engine.ReconciledDifferences);

        // Order can now be cancelled again instead of being permanently blocked by PrepareCancel.
        h.Engine.Execute(new CancelOrder(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId, order.VenueOrderId, null, Guid.NewGuid(), At(12)));
        Assert.Equal(cancelsBefore + 1, h.Client.Received<CancelOrder>().Count());
    }

    [Theory]
    [InlineData(OrderStatus.Accepted, "0.000")]
    [InlineData(OrderStatus.PartiallyFilled, "0.400")]
    public void Reconciling_an_unchanged_open_venue_report_clears_stuck_pending_update(OrderStatus openStatus, string filledQty)
    {
        ExecHarness h = new();
        LimitOrder order = h.SubmitAndAccept(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));
        if (openStatus == OrderStatus.PartiallyFilled)
        {
            h.Engine.Process(TestEvents.Filled(order, "T-1", filledQty, "50000.00"));
        }

        h.Engine.Process(TestEvents.PendingUpdate(order));
        Assert.Equal(OrderStatus.PendingUpdate, order.Status);
        h.OrderEvents.Messages.Clear();
        long differencesBefore = h.Engine.ReconciledDifferences;

        OrderStatusReport unchanged = Report("V-O-1", openStatus, "1.000", filledQty, "O-1", price: "50000.00");
        h.Engine.ReconcileOrderReport(unchanged, []);

        Assert.Equal(openStatus, order.Status);
        Assert.False(order.IsPending);
        OrderModifyRejected rejected = Assert.Single(h.OrderEvents.Of<OrderModifyRejected>());
        Assert.True(rejected.Reconciliation);
        Assert.Equal(differencesBefore + 1, h.Engine.ReconciledDifferences);

        // Idempotent second reconciliation produces no extra events or differences.
        h.OrderEvents.Messages.Clear();
        h.Engine.ReconcileOrderReport(unchanged, []);
        Assert.Empty(h.OrderEvents.Messages);
        Assert.Equal(differencesBefore + 1, h.Engine.ReconciledDifferences);
    }

    [Fact]
    public void Reconciling_an_activated_trailing_stop_populates_initial_trigger_and_limit_prices()
    {
        ExecHarness h = new();
        TrailingStopLimitOrder order = TrailingStopLimitOrder.Create(
            TestOrders.Params("O-TR-1", TestIds.BtcUsdt, OrderSide.Sell, "0.500"),
            trailingOffset: 100m,
            limitOffset: 20m,
            offsetType: TrailingOffsetType.Price,
            price: null,
            triggerPrice: null,
            activationPrice: Price.Parse("51000.00"));
        h.SubmitAndAccept(order);
        Assert.Null(order.TriggerPrice);
        Assert.Null(order.Price);
        h.OrderEvents.Messages.Clear();

        OrderStatusReport activated = Report("V-O-TR-1", OrderStatus.Accepted, "0.500", "0.000", "O-TR-1",
            OrderSide.Sell, OrderType.TrailingStopLimit, price: "50880.00", trigger: "50900.00");
        h.Engine.ReconcileOrderReport(activated, []);

        Assert.Equal(Price.Parse("50900.00"), order.TriggerPrice);
        Assert.Equal(Price.Parse("50880.00"), order.Price);
        OrderUpdated updated = Assert.Single(h.OrderEvents.Of<OrderUpdated>());
        Assert.True(updated.Reconciliation);

        // Idempotent second reconciliation produces no extra events.
        h.OrderEvents.Messages.Clear();
        h.Engine.ReconcileOrderReport(activated, []);
        Assert.Empty(h.OrderEvents.Messages);
    }

    [Fact]
    public void Reconciling_an_open_venue_report_clears_local_pending_cancel_without_pending_cancel_event()
    {
        ExecHarness h = new();
        LimitOrder order = h.SubmitAndAccept(TestOrders.Limit("O-LOC-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));

        // Cancel command was routed locally, but the network dropped before OrderPendingCancel arrived.
        h.Engine.Execute(new CancelOrder(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId, order.VenueOrderId, null, Guid.NewGuid(), At(2)));
        Assert.Equal(OrderStatus.Accepted, order.Status);
        Assert.True(h.Cache.IsOrderPendingCancelLocal(order.ClientOrderId));

        int cancelsBefore = h.Client.Received<CancelOrder>().Count();
        h.OrderEvents.Messages.Clear();

        OrderStatusReport stillOpen = Report("V-O-LOC-1", OrderStatus.Accepted, "1.000", "0.000", "O-LOC-1");
        h.Engine.ReconcileOrderReport(stillOpen, []);

        Assert.Equal(OrderStatus.Accepted, order.Status);
        Assert.False(h.Cache.IsOrderPendingCancelLocal(order.ClientOrderId));
        Assert.Single(h.OrderEvents.Of<OrderCancelRejected>());

        // Future cancel commands are no longer silently dropped.
        h.Engine.Execute(new CancelOrder(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId, order.VenueOrderId, null, Guid.NewGuid(), At(12)));
        Assert.Equal(cancelsBefore + 1, h.Client.Received<CancelOrder>().Count());
    }
}
