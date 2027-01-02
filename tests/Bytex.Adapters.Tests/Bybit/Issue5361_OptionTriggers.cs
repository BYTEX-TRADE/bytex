using Bytex.Adapters.Bybit;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Orders;

namespace Bytex.Adapters.Tests.Bybit;

public sealed class OptionTriggerTests
{
    [Theory]
    [InlineData(OrderType.StopLimit)]
    [InlineData(OrderType.StopMarket)]
    [InlineData(OrderType.LimitIfTouched)]
    [InlineData(OrderType.MarketIfTouched)]
    public async Task Issue5361_Conditional_options_never_reach_the_regular_order_endpoint(OrderType type)
    {
        await using BybitExecRig rig = new(BybitProductType.Option);
        rig.Routes.On("POST", "/v5/order/create", BybitPayloads.Envelope("""{"orderId":"1","orderLinkId":"x"}"""));
        var id = rig.Instrument.Id;
        var qty = rig.Qty(0.1m);
        var trigger = rig.Px(5000m);
        Order order = type switch
        {
            OrderType.StopLimit => rig.Orders.StopLimit(id, OrderSide.Buy, qty, rig.Px(5010m), trigger),
            OrderType.StopMarket => rig.Orders.StopMarket(id, OrderSide.Buy, qty, trigger),
            OrderType.LimitIfTouched => rig.Orders.LimitIfTouched(id, OrderSide.Buy, qty, rig.Px(4990m), trigger),
            _ => rig.Orders.MarketIfTouched(id, OrderSide.Buy, qty, trigger),
        };
        await rig.SubmitAsync(order);

        Assert.Empty(rig.Server.RequestsTo("/v5/order/create"));
        var refused = Assert.Single(rig.Sink.AllOrderEvents.OfType<OrderRejected>());
        Assert.Equal(order.ClientOrderId, refused.ClientOrderId);
        Assert.Contains("option", refused.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Issue5361_Amend_cannot_add_an_unsupported_option_trigger()
    {
        await using BybitExecRig rig = new(BybitProductType.Option);
        rig.Routes.On("POST", "/v5/order/create", BybitPayloads.Envelope("""{"orderId":"1","orderLinkId":"x"}"""));
        var order = rig.Orders.Limit(rig.Instrument.Id, OrderSide.Buy, rig.Qty(0.1m), rig.Px(4900m));
        await rig.SubmitAsync(order);
        Assert.Single(rig.Server.RequestsTo("/v5/order/create"));

        await rig.Client.ModifyOrderAsync(new ModifyOrder(
            rig.TradingRuntime.Services.ModuleHostId, BybitExecRig.Strategy, order.MarketKey,
            order.ClientOrderId, null, null, rig.Px(4901m), rig.Px(5000m), null, Guid.NewGuid(), TestTradingRuntime.Now),
            CancellationToken.None).WaitAsync(Wait.Timeout);

        Assert.Empty(rig.Server.RequestsTo("/v5/order/amend"));
        Assert.Single(rig.Sink.AllOrderEvents.OfType<OrderModifyRejected>());
    }
}
