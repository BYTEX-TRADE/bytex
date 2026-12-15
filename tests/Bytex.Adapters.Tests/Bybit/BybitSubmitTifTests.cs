using Bytex.Adapters.Bybit;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;

namespace Bytex.Adapters.Tests.Bybit;

public sealed class BybitSubmitTifTests
{
    [Theory]
    [InlineData(BybitProductType.Spot, TimeInForce.Gtd)]
    [InlineData(BybitProductType.Spot, TimeInForce.Day)]
    [InlineData(BybitProductType.Linear, TimeInForce.Gtd)]
    [InlineData(BybitProductType.Linear, TimeInForce.Day)]
    public async Task Limit_with_unsupported_time_in_force_is_rejected_locally(BybitProductType product, TimeInForce tif)
    {
        await using BybitExecRig rig = new(product);
        UnixNanos? expire = tif == TimeInForce.Gtd ? UnixNanos.FromMilliseconds(1_700_003_600_000) : null;
        LimitOrder order = rig.Orders.Limit(rig.Instrument.Id, OrderSide.Buy, rig.Qty(0.1m), rig.Px(50_000m), tif, expire);

        await rig.SubmitAsync(order);

        OrderRejected rejected = Assert.IsType<OrderRejected>(Assert.Single(rig.Sink.AllOrderEvents));
        Assert.Contains(tif.ToString(), rejected.Reason, StringComparison.Ordinal);
        Assert.Empty(rig.Server.RequestsTo("/v5/order/create"));
    }

    [Theory]
    [InlineData(BybitProductType.Spot, TimeInForce.Ioc)]
    [InlineData(BybitProductType.Spot, TimeInForce.Fok)]
    [InlineData(BybitProductType.Linear, TimeInForce.Ioc)]
    [InlineData(BybitProductType.Linear, TimeInForce.Fok)]
    public async Task Post_only_with_non_gtc_time_in_force_is_rejected_locally(BybitProductType product, TimeInForce tif)
    {
        await using BybitExecRig rig = new(product);
        LimitOrder order = rig.Orders.Limit(rig.Instrument.Id, OrderSide.Buy, rig.Qty(0.1m), rig.Px(50_000m), tif, postOnly: true);

        await rig.SubmitAsync(order);

        OrderRejected rejected = Assert.IsType<OrderRejected>(Assert.Single(rig.Sink.AllOrderEvents));
        Assert.Contains("PostOnly", rejected.Reason, StringComparison.Ordinal);
        Assert.Empty(rig.Server.RequestsTo("/v5/order/create"));
    }

    [Fact]
    public async Task Stop_limit_with_gtd_time_in_force_is_rejected_locally()
    {
        await using BybitExecRig rig = new(BybitProductType.Linear);
        UnixNanos expire = UnixNanos.FromMilliseconds(1_700_003_600_000);
        StopLimitOrder order = rig.Orders.StopLimit(rig.Instrument.Id, OrderSide.Sell, rig.Qty(0.1m), rig.Px(49_000m), rig.Px(49_500m), timeInForce: TimeInForce.Gtd, expireTime: expire);

        await rig.SubmitAsync(order);

        OrderRejected rejected = Assert.IsType<OrderRejected>(Assert.Single(rig.Sink.AllOrderEvents));
        Assert.Contains("Gtd", rejected.Reason, StringComparison.Ordinal);
        Assert.Empty(rig.Server.RequestsTo("/v5/order/create"));
    }
}
