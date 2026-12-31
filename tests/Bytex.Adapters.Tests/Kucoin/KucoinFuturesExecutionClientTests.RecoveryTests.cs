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
}
