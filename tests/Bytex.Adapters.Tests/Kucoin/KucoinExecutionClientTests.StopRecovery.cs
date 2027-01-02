using System.Text.Json;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Reports;

namespace Bytex.Adapters.Tests.Kucoin;

public sealed partial class KucoinExecutionClientTests
{
    private const string StopLookup = "/api/v1/stop-order/queryOrderByClientOid";
    private const string StopCancel = "/api/v1/stop-order/cancelOrderByClientOid";
    private const string ActiveSpot = "/api/v1/hf/orders/active";
    private const string RegularLookup = "/api/v1/hf/orders/client-order/";

    private static Order AcceptedStop(Rig rig, bool touched = false)
    {
        Order order = touched
            ? rig.Orders.LimitIfTouched(rig.Instrument.Id, OrderSide.Sell, rig.Qty(1), rig.Px(94), rig.Px(95))
            : rig.Orders.StopLimit(rig.Instrument.Id, OrderSide.Sell, rig.Qty(1), rig.Px(94), rig.Px(95));
        TrackedOrders.Accept(order, rig.Client.AccountId, "parent");
        return rig.Track(order);
    }

    private static string Resting(string oid, string id = "child", string side = "sell", bool active = true,
        string dealSize = "0", string symbol = "BTC-USDT", string type = "limit") =>
        JsonSerializer.Serialize(new
        {
            id, symbol, clientOid = oid, type, side, size = "1", price = "94",
            dealSize, active, createdAt = 1700000000000L, lastUpdatedAt = 1700000000500L,
        });

    private static void SpotSnapshot(Rig rig, string active, string pending = "")
    {
        rig.Routes.On("GET", ActiveSpot + "/symbols", KucoinPayloads.Envelope("""{"symbols":["BTC-USDT"]}"""));
        rig.Routes.On("GET", ActiveSpot, KucoinPayloads.Envelope("[" + active + "]"));
        rig.Routes.On("GET", "/api/v1/stop-order", KucoinPayloads.Envelope("{\"items\":[" + pending + "]}"));
        rig.Routes.On("GET", "/api/v1/hf/fills", KucoinPayloads.Envelope("""{"items":[]}"""));
        rig.Routes.On("GET", StopLookup, KucoinPayloads.Envelope("[]"));
        rig.Routes.On("DELETE", StopCancel, KucoinPayloads.Envelope("{}"));
    }

    private static Task CancelSpot(Rig rig, Order order) =>
        rig.Client.CancelOrderAsync(new CancelOrder(order.ModuleHostId, order.StrategyId, order.MarketKey,
            order.ClientOrderId, order.VenueOrderId, null, Guid.NewGuid(), TestTradingRuntime.Now), default);

    [Theory]
    [InlineData("child", false, false)]
    [InlineData("parent", false, true)]
    [InlineData("child", true, true)]
    [InlineData("parent", true, false)]
    public async Task Issue2673_Missed_trigger_recovers_once_and_cancels_the_regular_order(
        string venueId, bool touched, bool cancelAll)
    {
        await using Rig rig = new();
        var stop = AcceptedStop(rig, touched);
        string oid = stop.ClientOrderId.Value;
        SpotSnapshot(rig, Resting(oid, venueId));
        rig.Routes.On("DELETE", RegularLookup + oid, KucoinPayloads.Envelope("{}"));
        var snapshot = await rig.Client.GenerateMassStatusAsync(null, default);
        var report = Assert.Single(snapshot!.OrderReports);
        Assert.Empty(snapshot.FillReports);
        Assert.Equal(OrderStatus.Accepted, stop.Status); // A discarded snapshot must not affect routing.
        var coordinator = rig.TradingRuntime.TradingRuntime.OrderCoordinator;
        coordinator.ReconcileMassStatus(snapshot);
        coordinator.ReconcileMassStatus(snapshot);

        if (cancelAll)
        {
            await rig.Client.CancelAllOrdersAsync(new CancelAllOrders(stop.ModuleHostId, stop.StrategyId,
                stop.MarketKey, null, null, Guid.NewGuid(), TestTradingRuntime.Now), default);
        }
        else
        {
            await CancelSpot(rig, stop);
        }

        Assert.Equal(RegularLookup + oid, Assert.Single(rig.Server.Requests, r => r.Method == "DELETE").Path);
        Assert.Equal(OrderStatus.Triggered, report.OrderStatus);
        Assert.Equal(OrderStatus.Triggered, stop.Status);
        Assert.Equal(new VenueOrderId(venueId), stop.VenueOrderId);
        Assert.Single(stop.Events.OfType<OrderTriggered>());
        Assert.Empty(stop.Events.OfType<OrderFilled>());
        Assert.True(stop.IsOpen);
        Assert.Equal(0, coordinator.ReconciliationFailures);
    }

    [Fact]
    public async Task Issue2673_Empty_stop_lookup_recovers_current_regular_order_and_amends_without_replacing()
    {
        await using Rig rig = new();
        var stop = AcceptedStop(rig);
        string oid = stop.ClientOrderId.Value;
        rig.Routes.On("GET", StopLookup, KucoinPayloads.Envelope("[]"));
        rig.Routes.On("GET", RegularLookup + oid, KucoinPayloads.Envelope(Resting(oid)));
        var report = await rig.Client.GenerateOrderStatusReportAsync(stop.MarketKey, stop.ClientOrderId, stop.VenueOrderId, default);
        Assert.NotNull(report);
        Assert.Equal(OrderStatus.Triggered, report.OrderStatus);
        rig.TradingRuntime.TradingRuntime.OrderCoordinator.ReconcileOrderReport(report, []);
        Assert.Equal(oid, Assert.Single(rig.Server.RequestsTo(StopLookup)).Query("clientOid"));
        var request = Assert.Single(rig.Server.RequestsTo(RegularLookup + oid));
        Assert.Equal("BTC-USDT", request.Query("symbol"));
        Assert.Null(request.Query("clientOid"));

        const string alter = "/api/v1/hf/orders/alter";
        rig.Routes.On("POST", alter, KucoinPayloads.Envelope("{}"));
        await rig.Client.ModifyOrderAsync(new ModifyOrder(stop.ModuleHostId, stop.StrategyId, stop.MarketKey,
            stop.ClientOrderId, stop.VenueOrderId, null, rig.Px(93), null, null, Guid.NewGuid(), TestTradingRuntime.Now), default);
        Assert.Equal(oid, rig.Body(alter).GetProperty("clientOid").GetString());
        Assert.Empty(rig.Server.RequestsTo(StopCancel));
        Assert.Empty(rig.Server.RequestsTo("/api/v1/stop-order"));
    }

    [Fact]
    public async Task Issue2673_Pending_stop_keeps_its_conditional_route()
    {
        await using Rig rig = new();
        var stop = AcceptedStop(rig);
        string oid = stop.ClientOrderId.Value;
        string pending = PendingSpot(oid);
        SpotSnapshot(rig, "", pending);
        rig.Routes.On("GET", StopLookup, KucoinPayloads.Envelope("[" + pending + "]"));
        var report = await rig.Client.GenerateOrderStatusReportAsync(stop.MarketKey, stop.ClientOrderId, stop.VenueOrderId, default);
        Assert.Equal(OrderStatus.Accepted, report!.OrderStatus);
        var mass = await rig.Client.GenerateMassStatusAsync(null, default);
        rig.TradingRuntime.TradingRuntime.OrderCoordinator.ReconcileMassStatus(mass!);
        Assert.Empty(stop.Events.OfType<OrderTriggered>());
        await CancelSpot(rig, stop);
        Assert.Equal(oid, Assert.Single(rig.Server.RequestsTo(StopCancel)).Query("clientOid"));
        Assert.Empty(rig.Server.RequestsTo(RegularLookup + oid));
    }

    private static string PendingSpot(string oid) => $$"""
        {"symbol":"BTC-USDT","id":"parent","clientOid":"{{oid}}","side":"sell","type":"limit",
         "size":"1","price":"94","stopPrice":"95","status":"NEW"}
        """;

    [Theory]
    [InlineData("parent")]
    [InlineData("child")]
    public async Task Issue2673_Conflicting_lists_do_not_commit_a_trigger(string venue)
    {
        await using Rig rig = new();
        var stop = AcceptedStop(rig);
        string oid = stop.ClientOrderId.Value;
        SpotSnapshot(rig, Resting(oid, venue), PendingSpot(oid));
        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Client.GenerateMassStatusAsync(null, default));
        Assert.Equal(OrderStatus.Accepted, stop.Status);
        Assert.DoesNotContain(rig.Server.Requests, r => r.Method == "DELETE");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Issue2673_Two_active_children_are_ambiguous_in_either_order(bool partialFirst)
    {
        await using Rig rig = new();
        var stop = AcceptedStop(rig);
        string oid = stop.ClientOrderId.Value;
        string partial = Resting(oid, "partly-filled", dealSize: "0.5");
        string open = Resting(oid);
        SpotSnapshot(rig, partialFirst ? partial + "," + open : open + "," + partial);
        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Client.GenerateMassStatusAsync(null, default));
        Assert.Empty(stop.Events.OfType<OrderTriggered>());
    }

    [Fact]
    public async Task Issue2673_Partial_fills_and_ordinary_limits_keep_their_own_states()
    {
        await using Rig rig = new();
        var stop = AcceptedStop(rig);
        var limit = rig.Orders.Limit(rig.Instrument.Id, OrderSide.Sell, rig.Qty(1), rig.Px(94));
        TrackedOrders.Accept(limit, rig.Client.AccountId, "ordinary");
        rig.Track(limit);
        SpotSnapshot(rig, Resting(stop.ClientOrderId.Value, dealSize: "0.5") + "," + Resting(limit.ClientOrderId.Value, "ordinary"));
        var mass = await rig.Client.GenerateMassStatusAsync(null, default);
        var partial = Assert.Single(mass!.OrderReports, r => r.ClientOrderId == stop.ClientOrderId);
        Assert.Equal(OrderStatus.PartiallyFilled, partial.OrderStatus);
        Assert.Equal(0.5m, partial.FilledQuantity.Value);
        Assert.Equal(OrderStatus.Accepted, Assert.Single(mass.OrderReports, r => r.ClientOrderId == limit.ClientOrderId).OrderStatus);
    }

    [Theory]
    [InlineData("different-client")]
    [InlineData("missing-client")]
    [InlineData("wrong-side")]
    [InlineData("wrong-type")]
    [InlineData("wrong-account")]
    [InlineData("wrong-market")]
    [InlineData("another-owner")]
    public async Task Issue2673_Similar_order_is_insufficient_for_ownership(string reason)
    {
        await using Rig rig = new();
        var stop = rig.Orders.StopLimit(rig.Instrument.Id, OrderSide.Sell, rig.Qty(1), rig.Px(94), rig.Px(95));
        TrackedOrders.Accept(stop, reason == "wrong-account" ? new AccountId("KUCOIN-OTHER") : rig.Client.AccountId, "parent");
        rig.Track(stop);
        if (reason == "another-owner")
        {
            var other = rig.Orders.Limit(rig.Instrument.Id, OrderSide.Sell, rig.Qty(1), rig.Px(94));
            TrackedOrders.Accept(other, rig.Client.AccountId, "child");
            rig.Track(other);
        }

        string oid = stop.ClientOrderId.Value;
        string row = reason switch
        {
            "different-client" => Resting("unrelated"),
            "missing-client" => Resting(""),
            "wrong-side" => Resting(oid, side: "buy"),
            "wrong-market" => Resting(oid, symbol: "ETH-USDT"),
            "wrong-type" => Resting(oid, type: "market"),
            _ => Resting(oid),
        };
        SpotSnapshot(rig, row);
        rig.Routes.On("GET", RegularLookup + oid, KucoinPayloads.Envelope(row));
        Assert.Null(await rig.Client.GenerateOrderStatusReportAsync(stop.MarketKey, stop.ClientOrderId, stop.VenueOrderId, default));
        var snapshot = await rig.Client.GenerateMassStatusAsync(null, default);
        Assert.DoesNotContain(snapshot!.OrderReports, r => r.ClientOrderId == stop.ClientOrderId);
        rig.TradingRuntime.TradingRuntime.OrderCoordinator.ReconcileMassStatus(snapshot);
        Assert.Equal(OrderStatus.Accepted, stop.Status);
        Assert.Empty(stop.Events.OfType<OrderTriggered>());
        Assert.DoesNotContain(rig.Server.Requests, r => r.Method is "DELETE" or "POST");
    }

    [Fact]
    public async Task Issue2673_Only_the_latest_replacement_can_trigger_and_receive_cancel()
    {
        await using Rig rig = new();
        var stop = AcceptedStop(rig);
        string oid = stop.ClientOrderId.Value;
        rig.Routes.On("DELETE", StopCancel, KucoinPayloads.Envelope("{}"));
        rig.Routes.On("POST", "/api/v1/stop-order", KucoinPayloads.Envelope("""{"orderId":"replacement"}"""));
        await MoveStopAsync(rig, stop, 96);
        stop.Apply(await rig.Sink.NextOrderEventAsync<OrderPendingUpdate>());
        stop.Apply(await rig.Sink.NextOrderEventAsync<OrderUpdated>());
        string current = rig.Body("/api/v1/stop-order").GetProperty("clientOid").GetString()!;
        Assert.NotEqual(oid, current);
        SpotSnapshot(rig, string.Join(",", Resting(oid, "stale-child"), Resting(current, "parent"), Resting(current)));
        rig.Routes.On("DELETE", RegularLookup + current, KucoinPayloads.Envelope("{}"));
        var mass = await rig.Client.GenerateMassStatusAsync(null, default);
        var recovered = Assert.Single(mass!.OrderReports);
        Assert.Equal(stop.ClientOrderId, recovered.ClientOrderId);
        Assert.Equal(new VenueOrderId("child"), recovered.VenueOrderId);
        rig.TradingRuntime.TradingRuntime.OrderCoordinator.ReconcileMassStatus(mass);
        await CancelSpot(rig, stop);
        Assert.Single(rig.Server.RequestsTo(StopCancel)); // Original amendment only.
        Assert.Single(rig.Server.RequestsTo(RegularLookup + current));
        Assert.Empty(rig.Server.RequestsTo(RegularLookup + oid));

        string retired = Resting(oid, "parent", active: false);
        rig.Routes.On("GET", "/api/v1/hf/orders/done", KucoinPayloads.Envelope("{\"items\":[" + retired + "]}"));
        var history = await rig.Client.GenerateOrderStatusReportsAsync(stop.MarketKey, null, null, false, default);
        Assert.Equal(OrderStatus.Canceled, Assert.Single(history, r => r.VenueOrderId.Value == "parent").OrderStatus);
        Assert.Equal(OrderStatus.Triggered, stop.Status);
    }

    [Fact]
    public async Task Issue2673_Late_trigger_and_cancel_ack_leave_order_open_until_terminal_report()
    {
        await using Rig rig = new();
        var stop = AcceptedStop(rig);
        string oid = stop.ClientOrderId.Value;
        string path = RegularLookup + oid;
        SpotSnapshot(rig, Resting(oid));
        var reports = await rig.Client.GenerateOrderStatusReportsAsync(stop.MarketKey, null, null, true, default);
        var coordinator = rig.TradingRuntime.TradingRuntime.OrderCoordinator;
        coordinator.ReconcileOrderReport(Assert.Single(reports), []);
        OfflineVenue.Delegate<Action<JsonElement>>(rig.Client, "HandleStopOrder")(
            JsonSerializer.SerializeToElement(new { type = "triggered", orderId = "parent", clientOid = oid }));
        Assert.Empty(rig.Sink.AllOrderEvents);
        rig.Routes.On("DELETE", path, KucoinPayloads.Envelope("{}"));
        await CancelSpot(rig, stop);
        stop.Apply(await rig.Sink.NextOrderEventAsync<OrderPendingCancel>());
        Assert.True(stop.IsOpen);
        rig.Routes.On("GET", path, KucoinPayloads.Envelope(Resting(oid, active: false)));
        var terminal = await rig.Client.GenerateOrderStatusReportAsync(stop.MarketKey, stop.ClientOrderId, stop.VenueOrderId, default);
        coordinator.ReconcileOrderReport(Assert.IsType<OrderStatusReport>(terminal), []);
        Assert.Equal(OrderStatus.Canceled, stop.Status);
        Assert.Single(stop.Events.OfType<OrderTriggered>());
        Assert.Empty(rig.Server.RequestsTo(StopLookup));
    }
}
