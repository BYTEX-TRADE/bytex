using System.Text.Json;
using Bytex.Adapters.Kucoin;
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

namespace Bytex.Adapters.Tests.Kucoin;

public sealed partial class KucoinFuturesExecutionClientTests
{
    [Fact]
    public async Task Issue3505_An_order_update_with_only_the_venue_id_reaches_the_adopted_order()
    {
        await using Rig rig = await new Rig().ConnectAsync();
        var order = rig.Orders.Limit(rig.Contract.Id, OrderSide.Buy, rig.Qty(0.02m), rig.Px(100m));
        TrackedOrders.Accept(order, rig.Client.AccountId, "417");
        rig.Track(order);
        await rig.Session.SendTextAsync("""
            {"type":"message","topic":"/contractMarket/tradeOrders","data":{"type":"canceled","status":"done","orderId":"417","clientOid":"","ts":1700000000000000000}}
            """);

        var canceled = await rig.Sink.NextOrderEventAsync<OrderCanceled>();
        Assert.Equal(order.ClientOrderId, canceled.ClientOrderId);
    }


    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task Uncertain_placement_is_sent_once_and_not_reported_as_rejected(bool visible, bool gatewayPage)
    {
        await using Rig rig = await new Rig().ConnectAsync();
        LimitOrder order = rig.Track(rig.Orders.Limit(rig.Contract.Id, OrderSide.Buy, rig.Qty(0.05m), rig.Px(80_000m),
            clientOrderId: new ClientOrderId("O-1")));
        rig.Routes.On("POST", "/api/v1/orders", _ => StubResponse.Error(503,
            gatewayPage ? "<html>Service Unavailable</html>" : KucoinPayloads.Error("500000", "Internal Server Error")));
        rig.Routes.On("GET", "/api/v1/orders/byClientOid", KucoinPayloads.Envelope(visible
            ? """{"id":"417","clientOid":"O-1","symbol":"XBTUSDTM","type":"limit","side":"buy","price":"80000","size":50,"dealSize":0,"timeInForce":"GTC","isActive":true,"createdAt":1729235902748,"updatedAt":1729235909862}"""
            : "null"));

        await rig.SubmitAsync(order);

        Assert.Single(rig.Server.RequestsTo("/api/v1/orders"), r => r.Method == "POST");
        Assert.Single(rig.Server.RequestsTo("/api/v1/orders/byClientOid"));
        Assert.DoesNotContain(rig.Sink.AllOrderEvents, e => e is OrderRejected);
        if (visible)
        {
            Assert.Equal(OrderStatus.Accepted, order.Status);
            Assert.Equal(new VenueOrderId("417"), order.VenueOrderId);
        }
        else
        {
            Assert.IsType<OrderSubmitted>(Assert.Single(rig.Sink.AllOrderEvents));
        }
    }
}
