using System.Text.Json;
using Bytex.Adapters.Gate;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;

namespace Bytex.Adapters.Tests.Gate;

public sealed partial class GateExecutionClientTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Issue5123_Delivery_cancellation_uses_the_first_confirmed_numeric_id(bool replyFirst)
    {
        await using Rig rig = await new Rig(GateProductType.Delivery).ConnectAsync();
        var order = rig.Track(rig.Orders.Limit(rig.Traded.Id, OrderSide.Buy, rig.Qty(.05m), rig.Px(83000m),
            clientOrderId: new ClientOrderId("O-1")));
        string ack = GatePayloads.FuturesOrder("t-O-1", 500, left: 500)
            .Replace("BTC_USDT", rig.Traded.RawSymbol.Value, StringComparison.Ordinal);
        rig.Routes.On("POST", rig.Prefix + "/orders", replyFirst ? ack : "{}")
            .On("DELETE", rig.Prefix + "/orders/900000001", "{}");
        await rig.SubmitAsync(order);
        order.Apply(Assert.Single(rig.Sink.AllOrderEvents.OfType<OrderSubmitted>()));
        var request = new CancelOrder(order.ModuleHostId, order.StrategyId, order.MarketKey,
            order.ClientOrderId, null, null, Guid.NewGuid(), TestTradingRuntime.Now);
        Task cancel = rig.Client.CancelOrderAsync(request, default);
        order.Apply(Assert.Single(rig.Sink.AllOrderEvents.OfType<OrderPendingCancel>()));
        if (!replyFirst)
        {
            Assert.DoesNotContain(rig.Server.Requests, r => r.Method == "DELETE");
            var push = OfflineVenue.Delegate<Action<JsonElement>>(rig.Client, "HandleOrderChange");
            push(JsonSerializer.Deserialize<JsonElement>(ack));
        }
        await cancel.WaitAsync(Wait.Timeout);
        Assert.Equal(rig.Prefix + "/orders/900000001", Assert.Single(rig.Server.Requests, r => r.Method == "DELETE").Path);
        Assert.DoesNotContain(rig.Sink.AllOrderEvents, e => e is OrderCancelRejected or OrderCanceled);
        Assert.Equal(OrderStatus.PendingCancel, order.Status);
    }

    [Fact]
    public async Task Issue5123_Untracked_text_never_dispatches_a_delivery_cancel()
    {
        await using Rig rig = await new Rig(GateProductType.Delivery).ConnectAsync();
        await rig.Client.CancelOrderAsync(new CancelOrder(rig.TradingRuntime.Services.ModuleHostId, Rig.Strategy,
            rig.Traded.Id, new ClientOrderId("O-unknown"), null, null, Guid.NewGuid(), TestTradingRuntime.Now), default);
        Assert.Single(rig.Sink.AllOrderEvents.OfType<OrderCancelRejected>());
        Assert.DoesNotContain(rig.Server.Requests, r => r.Method == "DELETE");
    }
}
