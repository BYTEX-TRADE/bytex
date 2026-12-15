using Bytex.Adapters.Binance;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;

namespace Bytex.Adapters.Tests.Binance;

public sealed class BinanceSubmitTifTests
{
    [Theory]
    [InlineData(TimeInForce.Gtd)]
    [InlineData(TimeInForce.Day)]
    public async Task Spot_limit_orders_with_unsupported_time_in_force_are_rejected_locally(TimeInForce tif)
    {
        await using BinanceExecRig rig = new(BinanceAccountType.Spot);
        UnixNanos? expire = tif == TimeInForce.Gtd ? UnixNanos.FromMilliseconds(1_700_003_600_000) : null;
        LimitOrder order = rig.Orders.Limit(rig.Instrument.Id, OrderSide.Buy, rig.Qty(0.5m), rig.Px(25_000m), tif, expire);

        await rig.SubmitAsync(order);

        OrderRejected rejected = Assert.IsType<OrderRejected>(Assert.Single(rig.Sink.AllOrderEvents));
        Assert.Contains(tif.ToString(), rejected.Reason, StringComparison.Ordinal);
        Assert.Empty(rig.Server.Requests);
    }

    [Theory]
    [InlineData(BinanceAccountType.Spot, TimeInForce.Ioc)]
    [InlineData(BinanceAccountType.Spot, TimeInForce.Fok)]
    [InlineData(BinanceAccountType.Spot, TimeInForce.Gtd)]
    [InlineData(BinanceAccountType.UsdMFutures, TimeInForce.Ioc)]
    [InlineData(BinanceAccountType.UsdMFutures, TimeInForce.Fok)]
    [InlineData(BinanceAccountType.UsdMFutures, TimeInForce.Gtd)]
    public async Task Post_only_combined_with_non_gtc_time_in_force_is_rejected_locally(BinanceAccountType accountType, TimeInForce tif)
    {
        await using BinanceExecRig rig = new(accountType);
        UnixNanos? expire = tif == TimeInForce.Gtd ? UnixNanos.FromMilliseconds(1_700_003_600_000) : null;
        LimitOrder order = rig.Orders.Limit(rig.Instrument.Id, OrderSide.Buy, rig.Qty(0.5m), rig.Px(25_000m), tif, expire, postOnly: true);

        await rig.SubmitAsync(order);

        OrderRejected rejected = Assert.IsType<OrderRejected>(Assert.Single(rig.Sink.AllOrderEvents));
        Assert.Contains("PostOnly", rejected.Reason, StringComparison.Ordinal);
        Assert.Empty(rig.Server.Requests);
    }

    [Fact]
    public async Task Spot_stop_limit_with_post_only_is_rejected_locally()
    {
        await using BinanceExecRig rig = new(BinanceAccountType.Spot);
        StopLimitOrder order = rig.Orders.StopLimit(rig.Instrument.Id, OrderSide.Sell, rig.Qty(0.5m), rig.Px(23_990m), rig.Px(24_000m), postOnly: true);

        await rig.SubmitAsync(order);

        OrderRejected rejected = Assert.IsType<OrderRejected>(Assert.Single(rig.Sink.AllOrderEvents));
        Assert.Contains("PostOnly", rejected.Reason, StringComparison.Ordinal);
        Assert.Empty(rig.Server.Requests);
    }

    [Fact]
    public async Task Futures_day_limit_order_is_rejected_locally()
    {
        await using BinanceExecRig rig = new(BinanceAccountType.UsdMFutures);
        LimitOrder dayOrder = rig.Orders.Limit(rig.Instrument.Id, OrderSide.Buy, rig.Qty(0.5m), rig.Px(25_000m), TimeInForce.Day);

        await rig.SubmitAsync(dayOrder);

        OrderRejected rejected = Assert.IsType<OrderRejected>(Assert.Single(rig.Sink.AllOrderEvents));
        Assert.Contains("Day", rejected.Reason, StringComparison.Ordinal);
        Assert.Empty(rig.Server.Requests);
    }
}
