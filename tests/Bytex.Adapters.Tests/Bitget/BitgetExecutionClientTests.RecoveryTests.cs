using System.Text.Json;
using Bytex.Adapters.Bitget;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Adapters;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Model.Reports;
using Bytex.Core.Trading;

namespace Bytex.Adapters.Tests.Bitget;

public sealed partial class BitgetExecutionClientTests
{
    [Theory]
    [InlineData(BitgetProductType.Spot)]
    [InlineData(BitgetProductType.UsdtFutures)]
    public async Task Issue4384_Cancel_all_targets_only_orders_of_the_requesting_strategy(BitgetProductType product)
    {
        await using Rig rig = await new Rig(product).ConnectAsync();
        var runtime = rig.TradingRuntime;
        var owner = new StrategyId("First-001");
        foreach (var (strategy, client, venue) in new[] { (owner, "FirstOrder", "101"), (new StrategyId("Other-002"), "OtherOrder", "202") })
        {
            var factory = new OrderFactory(runtime.Services.ModuleHostId, strategy, runtime.Clock);
            var order = factory.Limit(rig.Instrument, OrderSide.Buy, rig.Qty(0.05m), rig.At(85000m), clientOrderId: new ClientOrderId(client));
            TrackedOrders.Accept(order, rig.Client.AccountId, venue);
            runtime.TradingRuntime.Cache.AddOrder(order);
        }
        int before = rig.Server.Requests.Count;
        await rig.Client.CancelAllOrdersAsync(new CancelAllOrders(runtime.Services.ModuleHostId, owner, rig.Instrument,
            null, null, Guid.NewGuid(), TestTradingRuntime.Now), CancellationToken.None);

        var request = Assert.Single(rig.Server.Requests.Skip(before), r => r.Method == "POST");
        string transmitted = request.Path + request.Body + request.RawQuery;
        Assert.True(transmitted.Contains("FirstOrder", StringComparison.Ordinal) || transmitted.Contains("101", StringComparison.Ordinal));
        Assert.DoesNotContain("OtherOrder", transmitted, StringComparison.Ordinal);
        Assert.DoesNotContain("202", transmitted, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(BitgetProductType.Spot)]
    [InlineData(BitgetProductType.UsdtFutures)]
    public async Task Issue4358_Adopted_order_is_managed_by_venue_identity(BitgetProductType product)
    {
        await using Rig rig = await new Rig(product).ConnectAsync();
        var order = rig.Orders.Limit(rig.Instrument, OrderSide.Buy, rig.Qty(1m), rig.At(90m));
        TrackedOrders.Accept(order, rig.Client.AccountId, "417");
        rig.TradingRuntime.TradingRuntime.Cache.AddOrder(order);
        await rig.Client.ModifyOrderAsync(new ModifyOrder(order.ModuleHostId, order.StrategyId, order.MarketKey,
            order.ClientOrderId, order.VenueOrderId, null, rig.At(88m), null, null, Guid.NewGuid(), TestTradingRuntime.Now), CancellationToken.None);
        // Use a separate adopted order for cancellation so that a successful spot replacement does not change its ID.
        var cancelOrder = rig.Orders.Limit(rig.Instrument, OrderSide.Buy, rig.Qty(1m), rig.At(90m));
        TrackedOrders.Accept(cancelOrder, rig.Client.AccountId, "418");
        rig.TradingRuntime.TradingRuntime.Cache.AddOrder(cancelOrder);
        await rig.Client.CancelOrderAsync(new CancelOrder(order.ModuleHostId, order.StrategyId, order.MarketKey,
            cancelOrder.ClientOrderId, cancelOrder.VenueOrderId, null, Guid.NewGuid(), TestTradingRuntime.Now), CancellationToken.None);

        foreach (var path in (product == BitgetProductType.Spot ? new[] { SpotCancelReplace, SpotCancelOrder } : new[] { FuturesModifyOrder, FuturesCancelOrder }))
        {
            using var body = JsonDocument.Parse(Assert.Single(rig.Server.RequestsTo(path)).Body);
            Assert.Equal(path == SpotCancelReplace || path == FuturesModifyOrder ? "417" : "418", body.RootElement.GetProperty("orderId").GetString());
            Assert.False(body.RootElement.TryGetProperty("clientOid", out _));
        }
    }


    [Theory]
    [InlineData(BitgetProductType.Spot, true, false)]
    [InlineData(BitgetProductType.Spot, false, false)]
    [InlineData(BitgetProductType.Spot, true, true)]
    [InlineData(BitgetProductType.UsdtFutures, true, false)]
    [InlineData(BitgetProductType.UsdtFutures, false, false)]
    public async Task Uncertain_placement_is_sent_once_and_not_reported_as_rejected(BitgetProductType type, bool visible, bool gatewayPage)
    {
        await using Rig rig = await new Rig(type).ConnectAsync();
        bool spot = type == BitgetProductType.Spot;
        string place = spot ? SpotPlaceOrder : FuturesPlaceOrder;
        string lookup = spot ? "/api/v2/spot/trade/orderInfo" : "/api/v2/mix/order/detail";
        LimitOrder order = rig.Orders.Limit(rig.Instrument, OrderSide.Buy, rig.Qty(0.05m), rig.At(80_000m),
            clientOrderId: new ClientOrderId("O-1"));
        rig.Routes.On("POST", place, _ => StubResponse.Error(503,
            gatewayPage ? "<html>Service Unavailable</html>" : BitgetPayloads.Error("40015", "System error")));
        const string row = """{"symbol":"BTCUSDT","orderId":"417","clientOid":"O-1","price":"80000","size":"0.05","orderType":"limit","side":"buy","status":"live","state":"live","baseVolume":"0","force":"gtc","cTime":"1700000000000","uTime":"1700000000000"}""";
        rig.Routes.On("GET", lookup, BitgetPayloads.Envelope(visible ? (spot ? "[" + row + "]" : row) : (spot ? "[]" : "{}")));
        rig.Routes.On("GET", spot ? SpotFills : FuturesFills, BitgetPayloads.Envelope(spot ? "[]" : """{"fillList":[]}"""));

        await rig.SubmitAsync(order);

        Assert.Single(rig.Server.RequestsTo(place));
        Assert.Single(rig.Server.RequestsTo(lookup));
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
