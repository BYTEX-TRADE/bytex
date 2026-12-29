using System.Security.Cryptography;
using System.Text;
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

public sealed partial class KucoinExecutionClientTests
{
    [Fact]
    public async Task Issue3672_Unsupported_iceberg_does_not_expose_the_full_size()
    {
        await using Rig rig = await new Rig().ConnectAsync();
        var order = rig.Orders.Limit(rig.Instrument.Id, OrderSide.Sell, rig.Qty(0.05m), rig.Px(85000m), displayQuantity: rig.Qty(0.01m));

        await rig.SubmitAsync(rig.Track(order));

        Assert.Empty(rig.Server.RequestsTo("/api/v1/hf/orders"));
        Assert.Contains(rig.Sink.AllOrderEvents, e => e is OrderRejected && e.ClientOrderId == order.ClientOrderId);
    }

    [Theory]
    [InlineData(TimeInForce.Ioc)]
    [InlineData(TimeInForce.Fok)]
    public async Task Issue4148_Limit_instructions_cannot_be_weakened(TimeInForce lifetime)
    {
        await using Rig rig = await new Rig().ConnectAsync();
        var order = rig.Orders.Limit(rig.Instrument.Id, OrderSide.Sell, rig.Qty(0.05m), rig.Px(85000m), timeInForce: lifetime, postOnly: true);

        await rig.SubmitAsync(rig.Track(order));

        Assert.Empty(rig.Server.RequestsTo("/api/v1/hf/orders"));
        Assert.Contains(rig.Sink.AllOrderEvents, e => e is OrderRejected && e.ClientOrderId == order.ClientOrderId);
    }
}
