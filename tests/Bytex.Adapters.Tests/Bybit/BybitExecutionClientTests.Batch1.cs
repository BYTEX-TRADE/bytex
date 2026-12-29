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
namespace Bytex.Adapters.Tests.Bybit;

public sealed partial class BybitExecutionClientTests
{
    [Fact]
    public async Task Issue4321_Unsupported_iceberg_does_not_expose_the_full_size()
    {
        await using BybitExecRig rig = new(BybitProductType.Linear);
        var order = rig.Orders.Limit(rig.Instrument.Id, OrderSide.Sell, rig.Qty(0.05m), rig.Px(85000m), displayQuantity: rig.Qty(0.01m));

        await rig.SubmitAsync(order);

        Assert.Empty(rig.Server.RequestsTo("/v5/order/create"));
        Assert.Contains(rig.Sink.AllOrderEvents, e => e is OrderRejected && e.ClientOrderId == order.ClientOrderId);
    }

    [Theory]
    [InlineData(TimeInForce.Ioc)]
    [InlineData(TimeInForce.Fok)]
    [InlineData(TimeInForce.Day)]
    [InlineData(TimeInForce.Gtd)]
    public async Task Issue4242_Limit_instructions_cannot_be_weakened(TimeInForce lifetime)
    {
        await using BybitExecRig rig = new(BybitProductType.Linear);
        var order = rig.Orders.Limit(rig.Instrument.Id, OrderSide.Sell, rig.Qty(0.05m), rig.Px(85000m), timeInForce: lifetime,
            expireTime: lifetime == TimeInForce.Gtd ? UnixNanos.FromMilliseconds(1_700_003_600_000) : null,
            postOnly: lifetime is TimeInForce.Ioc or TimeInForce.Fok);

        await rig.SubmitAsync(order);

        Assert.Empty(rig.Server.RequestsTo("/v5/order/create"));
        Assert.Contains(rig.Sink.AllOrderEvents, e => e is OrderRejected && e.ClientOrderId == order.ClientOrderId);
    }

    [Fact]
    public async Task Issue3471_Option_reduce_only_cannot_open_an_unrestricted_short()
    {
        await using BybitExecRig rig = new(BybitProductType.Option);
        var order = rig.Orders.Limit(rig.Instrument.Id, OrderSide.Sell, rig.Qty(0.05m), rig.Px(85000m), reduceOnly: true);

        await rig.SubmitAsync(order);

        Assert.Empty(rig.Server.RequestsTo("/v5/order/create"));
        Assert.Contains(rig.Sink.AllOrderEvents, e => e is OrderRejected && e.ClientOrderId == order.ClientOrderId);
    }
}
