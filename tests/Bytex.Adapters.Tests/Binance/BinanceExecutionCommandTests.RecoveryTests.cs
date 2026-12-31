using Bytex.Adapters.Binance;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;

namespace Bytex.Adapters.Tests.Binance;

public sealed partial class BinanceExecutionCommandTests
{
    [Theory]
    [InlineData(BinanceAccountType.Spot)]
    [InlineData(BinanceAccountType.UsdMFutures)]
    public async Task Issue4447_Adopted_orders_are_managed_by_their_numeric_venue_id(BinanceAccountType account)
    {
        await using BinanceExecRig rig = new(account);
        var order = Build(rig, "limit-gtc");
        TrackedOrders.Accept(order, rig.Client.AccountId, "417");
        rig.TradingRuntime.TradingRuntime.Cache.AddOrder(order);
        rig.Routes.On("GET", rig.OrderPath, request => request.Query("orderId") == "417" ? StubResponse.Json("""
            {"symbol":"BTCUSDT","orderId":417,"clientOrderId":"foreign-entry","side":"BUY","type":"LIMIT","price":"25000",
             "origQty":"0.5","executedQty":"0","status":"NEW"}
            """) : StubResponse.Error(404, "{}"));
        await rig.Client.ModifyOrderAsync(new ModifyOrder(order.ModuleHostId, order.StrategyId, order.MarketKey,
            order.ClientOrderId, order.VenueOrderId, null, rig.Px(26000m), null, null, Guid.NewGuid(), TestTradingRuntime.Now), CancellationToken.None);
        await rig.Client.CancelOrderAsync(new CancelOrder(order.ModuleHostId, order.StrategyId, order.MarketKey,
            order.ClientOrderId, order.VenueOrderId, null, Guid.NewGuid(), TestTradingRuntime.Now), CancellationToken.None);
        var report = await rig.Client.GenerateOrderStatusReportAsync(order.MarketKey, order.ClientOrderId, order.VenueOrderId, CancellationToken.None);

        Assert.NotNull(report);
        Assert.Equal(order.ClientOrderId, report.ClientOrderId);
        Assert.Equal(order.VenueOrderId, report.VenueOrderId);
        var requests = rig.Server.RequestsTo(rig.OrderPath);
        Assert.All(requests, r => Assert.Equal("417", r.Query("orderId")));
        if (account == BinanceAccountType.Spot)
        {
            Assert.Equal(2, requests.Count);
            Assert.Equal("417", Assert.Single(rig.Server.RequestsTo("/api/v3/order/cancelReplace")).Query("cancelOrderId"));
        }
        else { Assert.Equal(3, requests.Count); }
    }
}
