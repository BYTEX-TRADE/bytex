using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bytex.Adapters.Bybit;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Model.Reports;
using Bytex.Core.Trading;

namespace Bytex.Adapters.Tests.Bybit;

public sealed partial class BybitExecutionClientTests
{
    [Fact]
    public async Task Issue4082_Cancel_all_targets_only_orders_of_the_requesting_strategy()
    {
        await using BybitExecRig rig = new(BybitProductType.Spot);
        var runtime = rig.TradingRuntime;
        var owner = new StrategyId("First-001");
        foreach (var (strategy, client, venue) in new[] { (owner, "FirstOrder", "101"), (new StrategyId("Other-002"), "OtherOrder", "202") })
        {
            var factory = new OrderFactory(runtime.Services.ModuleHostId, strategy, runtime.Clock);
            var order = factory.Limit(rig.Instrument.Id, OrderSide.Buy, rig.Qty(0.05m), rig.Px(85000m), clientOrderId: new ClientOrderId(client));
            TrackedOrders.Accept(order, rig.Client.AccountId, venue);
            runtime.TradingRuntime.Cache.AddOrder(order);
            var stop = factory.StopMarket(rig.Instrument.Id, OrderSide.Buy, rig.Qty(0.05m), rig.Px(85000m), clientOrderId: new ClientOrderId(client + "Stop"));
            TrackedOrders.Accept(stop, rig.Client.AccountId, venue + "5");
            runtime.TradingRuntime.Cache.AddOrder(stop);
        }
        int before = rig.Server.Requests.Count;
        await rig.Client.CancelAllOrdersAsync(new CancelAllOrders(runtime.Services.ModuleHostId, owner, rig.Instrument.Id,
            null, null, Guid.NewGuid(), TestTradingRuntime.Now), CancellationToken.None);

        var requests = rig.Server.Requests.Skip(before).Where(r => r.Method == "POST").ToArray();
        Assert.Equal(2, requests.Length);
        string transmitted = string.Join(" ", requests.Select(r => r.Path + r.Body + r.RawQuery));
        Assert.Contains("FirstOrderStop", transmitted, StringComparison.Ordinal);
        Assert.Contains("StopOrder", transmitted, StringComparison.Ordinal);
        Assert.True(transmitted.Contains("FirstOrder", StringComparison.Ordinal) || transmitted.Contains("101", StringComparison.Ordinal));
        Assert.DoesNotContain("OtherOrder", transmitted, StringComparison.Ordinal);
        Assert.DoesNotContain("202", transmitted, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Issue3402_Uncertain_placement_is_sent_once_and_reconciled_when_visible(bool visible)
    {
        await using BybitExecRig rig = new(BybitProductType.Linear);
        rig.Routes.On("POST", "/v5/order/create", _ => StubResponse.Error(503, "{}"));
        var order = Build(rig, "limit-gtc");
        var listing = new { symbol = "BTCUSDT", orderLinkId = order.ClientOrderId.Value, orderId = "417",
            side = "Buy", orderType = "Limit", timeInForce = "GTC", orderStatus = "New", qty = "0.5",
            cumExecQty = "0", price = "25000.1", createdTime = "1700000000000", updatedTime = "1700000000000" };
        rig.Routes.On("GET", "/v5/order/realtime", BybitPayloads.Envelope(JsonSerializer.Serialize(new { list = visible ? new[] { listing } : [] })))
            .On("GET", "/v5/order/history", BybitPayloads.Envelope("""{"list":[]}"""))
            .On("GET", "/v5/execution/list", BybitPayloads.Envelope("""{"list":[]}"""));
        await rig.SubmitAsync(order);

        Assert.Single(rig.Server.RequestsTo("/v5/order/create"));
        Assert.Equal(order.ClientOrderId.Value, Assert.Single(rig.Server.RequestsTo("/v5/order/realtime")).Query("orderLinkId"));
        if (visible)
        {
            Assert.Equal(OrderStatus.Accepted, order.Status);
            Assert.Equal(new VenueOrderId("417"), order.VenueOrderId);
        }
        else
        {
            Assert.Single(rig.Server.RequestsTo("/v5/order/history"));
            Assert.IsType<OrderSubmitted>(Assert.Single(rig.Sink.AllOrderEvents));
        }
        Assert.DoesNotContain(rig.Sink.AllOrderEvents, e => e is OrderRejected && e.ClientOrderId == order.ClientOrderId);
    }

    [Theory]
    [InlineData(BybitProductType.Linear, 10000, "Server Timeout")]
    [InlineData(BybitProductType.Linear, 10016, "Server error.")]
    [InlineData(BybitProductType.Spot, 170001, "Internal error.")]
    [InlineData(BybitProductType.Spot, 170007, "Timeout waiting for response from backend server.")]
    [InlineData(BybitProductType.Spot, 170032, "Network error. Please try again later")]
    [InlineData(BybitProductType.Spot, 170146, "Order creation timeout")]
    public async Task A_placement_the_venue_failed_inside_is_not_reported_as_rejected(BybitProductType product, int code, string message)
    {
        await using BybitExecRig rig = new(product);
        rig.Routes.On("POST", "/v5/order/create", _ => StubResponse.Json(
                JsonSerializer.Serialize(new { retCode = code, retMsg = message, result = new { } })))
            .On("GET", "/v5/order/realtime", BybitPayloads.Envelope("""{"list":[]}"""))
            .On("GET", "/v5/order/history", BybitPayloads.Envelope("""{"list":[]}"""))
            .On("GET", "/v5/execution/list", BybitPayloads.Envelope("""{"list":[]}"""));
        var order = Build(rig, "limit-gtc");

        await rig.SubmitAsync(order);

        Assert.IsType<OrderSubmitted>(Assert.Single(rig.Sink.AllOrderEvents));
        Assert.Single(rig.Server.RequestsTo("/v5/order/create"));
        Assert.Equal(order.ClientOrderId.Value, Assert.Single(rig.Server.RequestsTo("/v5/order/realtime")).Query("orderLinkId"));
    }
}
