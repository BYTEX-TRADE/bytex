using System.Text.Json;
using Bytex.Adapters.Gate;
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
namespace Bytex.Adapters.Tests.Gate;

public sealed partial class GateExecutionClientTests
{
    [Theory]
    [InlineData(GateProductType.Futures)]
    [InlineData(GateProductType.Delivery)]
    public async Task Issue3965_Unsupported_iceberg_does_not_expose_the_full_size(GateProductType product)
    {
        await using Rig rig = await new Rig(product).ConnectAsync();
        var order = rig.Orders.Limit(rig.Traded.Id, OrderSide.Sell, rig.Qty(0.05m), rig.Px(85000m), displayQuantity: rig.Qty(0.01m));

        await rig.SubmitAsync(rig.Track(order));

        Assert.Empty(rig.Server.RequestsTo(rig.Prefix + "/orders"));
        Assert.Contains(rig.Sink.AllOrderEvents, e => e is OrderRejected && e.ClientOrderId == order.ClientOrderId);
    }

    [Theory]
    [InlineData(GateProductType.Spot, TimeInForce.Ioc)]
    [InlineData(GateProductType.Spot, TimeInForce.Day)]
    [InlineData(GateProductType.Futures, TimeInForce.Ioc)]
    [InlineData(GateProductType.Futures, TimeInForce.Fok)]
    [InlineData(GateProductType.Futures, TimeInForce.Day)]
    public async Task Issue3753_Limit_instructions_cannot_be_weakened(GateProductType product, TimeInForce lifetime)
    {
        await using Rig rig = await new Rig(product).ConnectAsync();
        var order = rig.Orders.Limit(rig.Traded.Id, OrderSide.Sell, rig.Qty(0.05m), rig.Px(85000m), timeInForce: lifetime, postOnly: lifetime != TimeInForce.Day);

        await rig.SubmitAsync(rig.Track(order));

        Assert.Empty(rig.Server.RequestsTo(rig.Prefix + "/orders"));
        Assert.Contains(rig.Sink.AllOrderEvents, e => e is OrderRejected && e.ClientOrderId == order.ClientOrderId);
    }
}
