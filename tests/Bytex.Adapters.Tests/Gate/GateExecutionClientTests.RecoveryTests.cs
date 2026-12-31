using System.Text.Json;
using Bytex.Adapters.Gate;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Model.Reports;
using Bytex.Core.Trading;

namespace Bytex.Adapters.Tests.Gate;

public sealed partial class GateExecutionClientTests
{
    [Theory]
    [InlineData(GateProductType.Spot)]
    [InlineData(GateProductType.Futures)]
    [InlineData(GateProductType.Delivery)]
    public async Task Issue4104_Cancel_all_targets_only_orders_of_the_requesting_strategy(GateProductType product)
    {
        await using Rig rig = await new Rig(product).ConnectAsync();
        var runtime = rig.TradingRuntime;
        var owner = new StrategyId("First-001");
        foreach (var (strategy, client, venue) in new[] { (owner, "FirstOrder", "101"), (new StrategyId("Other-002"), "OtherOrder", "202") })
        {
            var factory = new OrderFactory(runtime.Services.ModuleHostId, strategy, runtime.Clock);
            var order = factory.Limit(rig.Traded.Id, OrderSide.Buy, rig.Qty(0.05m), rig.Px(85000m), clientOrderId: new ClientOrderId(client));
            TrackedOrders.Accept(order, rig.Client.AccountId, venue);
            runtime.TradingRuntime.Cache.AddOrder(order);
        }
        int before = rig.Server.Requests.Count;
        await rig.Client.CancelAllOrdersAsync(new CancelAllOrders(runtime.Services.ModuleHostId, owner, rig.Traded.Id,
            null, null, Guid.NewGuid(), TestTradingRuntime.Now), CancellationToken.None);

        var request = Assert.Single(rig.Server.Requests.Skip(before), r => r.Method == "DELETE");
        string transmitted = request.Path + request.Body + request.RawQuery;
        Assert.True(transmitted.Contains("FirstOrder", StringComparison.Ordinal) || transmitted.Contains("101", StringComparison.Ordinal));
        Assert.DoesNotContain("OtherOrder", transmitted, StringComparison.Ordinal);
        Assert.DoesNotContain("202", transmitted, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Issue3940_Filled_market_buy_reports_base_units()
    {
        await using Rig rig = await new Rig(GateProductType.Spot).ConnectAsync();
        rig.Routes.On("GET", "/api/v4/spot/orders/417", """
            {"id":"417","currency_pair":"BTC_USDT","type":"market","side":"buy","status":"closed","finish_as":"filled",
             "amount":"100","left":"0","filled_total":"100","filled_amount":"0.02","avg_deal_price":"5000"}
            """);
        var report = await rig.Client.GenerateOrderStatusReportAsync(rig.Traded.Id, null, new VenueOrderId("417"), CancellationToken.None);

        Assert.NotNull(report);
        Assert.Equal(0.02m, report.FilledQuantity.Value);
        Assert.Equal(0.02m, report.Quantity.Value);
    }

    [Theory]
    [InlineData(GateProductType.Spot)]
    [InlineData(GateProductType.Futures)]
    public async Task Issue4356_Adopted_orders_receive_private_events_by_venue_id(GateProductType product)
    {
        await using Rig rig = await new Rig(product).ConnectAsync();
        var socket = await rig.Server.NextSessionAsync();
        var order = rig.Orders.Limit(rig.Traded.Id, OrderSide.Buy, rig.Qty(0.1m), rig.Px(100m));
        TrackedOrders.Accept(order, rig.Client.AccountId, "417");
        rig.Track(order);
        string prefix = product == GateProductType.Spot ? "spot" : "futures";
        await socket.SendTextAsync(JsonSerializer.Serialize(new { channel = prefix + ".orders", @event = "update",
            result = new[] { new { id = "417", text = "manual", @event = "finish", status = "finished", finish_as = "cancelled" } } }));
        string Trade(string id) => JsonSerializer.Serialize(new { channel = prefix + ".usertrades", @event = "update",
            result = new[] { new { id, trade_id = id, order_id = "417", text = "manual", amount = "0.01", size = 1, price = "100", side = "buy" } } });
        await socket.SendTextAsync(Trade("903"));
        await socket.SendTextAsync(Trade("903"));
        await socket.SendTextAsync(Trade("904"));
        Assert.Equal(order.ClientOrderId, (await rig.Sink.NextOrderEventAsync<OrderCanceled>()).ClientOrderId);
        var first = await rig.Sink.NextOrderEventAsync<OrderFilled>();
        var next = await rig.Sink.NextOrderEventAsync<OrderFilled>();
        Assert.Equal(order.ClientOrderId, first.ClientOrderId);
        Assert.Equal(order.ClientOrderId, next.ClientOrderId);
        Assert.Equal("903", first.TradeId.Value);
        Assert.Equal("904", next.TradeId.Value);
    }


    [Theory]
    [InlineData(GateProductType.Spot, true)]
    [InlineData(GateProductType.Spot, false)]
    [InlineData(GateProductType.Futures, true)]
    [InlineData(GateProductType.Futures, false)]
    public async Task Uncertain_placement_is_sent_once_and_not_reported_as_rejected(GateProductType product, bool visible)
    {
        await using Rig rig = await new Rig(product).ConnectAsync();
        bool spot = product == GateProductType.Spot;
        var order = rig.Track(rig.Orders.Limit(rig.Traded.Id, OrderSide.Buy, spot ? rig.Qty(1m) : rig.Qty(0.05m), rig.Px(83_000m),
            clientOrderId: new ClientOrderId("O-1")));
        rig.Routes.On("POST", rig.Prefix + "/orders", _ => StubResponse.Error(503, GatePayloads.Error("SERVER_ERROR", "Internal server error")));
        rig.Routes.On("GET", rig.Prefix + "/orders/t-O-1", _ => !visible
            ? StubResponse.Error(404, GatePayloads.Error("ORDER_NOT_FOUND", "Order not found"))
            : StubResponse.Json(spot ? GatePayloads.SpotOrder("t-O-1", left: "1") : GatePayloads.FuturesOrder("t-O-1", 500, left: 500)));

        await rig.SubmitAsync(order);

        Assert.Single(rig.Server.RequestsTo(rig.Prefix + "/orders"), r => r.Method == "POST");
        Assert.Single(rig.Server.RequestsTo(rig.Prefix + "/orders/t-O-1"));
        Assert.DoesNotContain(rig.Sink.AllOrderEvents, e => e is OrderRejected);
        if (visible)
        {
            Assert.Equal(OrderStatus.Accepted, order.Status);
            Assert.Equal(new VenueOrderId(spot ? "170000001" : "900000001"), order.VenueOrderId);
        }
        else
        {
            Assert.IsType<OrderSubmitted>(Assert.Single(rig.Sink.AllOrderEvents));
        }
    }
}
