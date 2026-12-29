using System.Text.Json;
using Bytex.Adapters.Hyperliquid;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Adapters;
using Bytex.Core.Model.Reports;
using Bytex.Core.Trading;
namespace Bytex.Adapters.Tests.Hyperliquid;

public sealed partial class HyperliquidExecutionClientTests
{
    [Fact]
    public async Task Issue4248_Unsupported_iceberg_does_not_expose_the_full_size()
    {
        await using Rig rig = await new Rig().ConnectAsync();
        var order = rig.Orders.Limit(rig.Btc.Id, OrderSide.Sell, rig.Btc.MakeQuantity(0.05m), rig.Btc.MakePrice(85000m), displayQuantity: rig.Btc.MakeQuantity(0.01m));

        await rig.SubmitAsync(rig.Track(order));

        Assert.Empty(rig.Server.RequestsTo("/exchange"));
        Assert.Contains(rig.Sink.AllOrderEvents, e => e is OrderRejected && e.ClientOrderId == order.ClientOrderId);
    }

    [Theory]
    [InlineData(TimeInForce.Ioc)]
    [InlineData(TimeInForce.Fok)]
    [InlineData(TimeInForce.Day)]
    [InlineData(TimeInForce.Gtd)]
    public async Task Issue3711_Limit_instructions_cannot_be_weakened(TimeInForce lifetime)
    {
        await using Rig rig = await new Rig().ConnectAsync();
        var order = rig.Orders.Limit(rig.Btc.Id, OrderSide.Sell, rig.Btc.MakeQuantity(0.05m), rig.Btc.MakePrice(85000m), timeInForce: lifetime,
            expireTime: lifetime == TimeInForce.Gtd ? UnixNanos.FromMilliseconds(1_700_003_600_000) : null,
            postOnly: lifetime is TimeInForce.Ioc or TimeInForce.Fok);

        await rig.SubmitAsync(rig.Track(order));

        Assert.Empty(rig.Server.RequestsTo("/exchange"));
        Assert.Contains(rig.Sink.AllOrderEvents, e => e is OrderRejected && e.ClientOrderId == order.ClientOrderId);
    }

    [Theory]
    [InlineData(TimeInForce.Ioc, false)]
    [InlineData(TimeInForce.Gtc, true)]
    public async Task Issue3711_Trigger_orders_cannot_drop_requested_terms(TimeInForce lifetime, bool postOnly)
    {
        await using Rig rig = await new Rig().ConnectAsync();
        var order = rig.Orders.StopLimit(rig.Btc.Id, OrderSide.Sell, rig.Btc.MakeQuantity(0.05m), rig.Btc.MakePrice(84000m),
            rig.Btc.MakePrice(85000m), timeInForce: lifetime, postOnly: postOnly);
        await rig.SubmitAsync(rig.Track(order));
        Assert.Empty(rig.Server.RequestsTo("/exchange"));
        Assert.Contains(rig.Sink.AllOrderEvents, e => e is OrderRejected && e.ClientOrderId == order.ClientOrderId);
    }
}
