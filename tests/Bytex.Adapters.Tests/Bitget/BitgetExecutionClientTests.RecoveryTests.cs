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
}
