using System.Text.Json;
using Bytex.Adapters.Okx;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Adapters;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Reports;
using Bytex.Core.Trading;
namespace Bytex.Adapters.Tests.Okx;

public sealed partial class OkxExecutionClientTests
{
    [Fact]
    public async Task Issue4315_Unsupported_iceberg_does_not_expose_the_full_size()
    {
        await using Rig rig = new();
        await rig.LoggedInAsync();
        var order = rig.Orders.Limit(_pair, OrderSide.Sell, rig.Instrument(_pair).MakeQuantity(0.05m), rig.Instrument(_pair).MakePrice(85000m), displayQuantity: rig.Instrument(_pair).MakeQuantity(0.01m));

        await rig.SubmitAsync(order);

        Assert.Empty(rig.Server.RequestsTo(OrderPath));
        Assert.Contains(rig.Sink.AllOrderEvents, e => e is OrderRejected && e.ClientOrderId == order.ClientOrderId);
    }

    [Theory]
    [InlineData(TimeInForce.Ioc)]
    [InlineData(TimeInForce.Fok)]
    public async Task Issue4240_Limit_instructions_cannot_be_weakened(TimeInForce lifetime)
    {
        await using Rig rig = new();
        await rig.LoggedInAsync();
        var order = rig.Orders.Limit(_pair, OrderSide.Sell, rig.Instrument(_pair).MakeQuantity(0.05m), rig.Instrument(_pair).MakePrice(85000m), timeInForce: lifetime, postOnly: true);

        await rig.SubmitAsync(order);

        Assert.Empty(rig.Server.RequestsTo(OrderPath));
        Assert.Contains(rig.Sink.AllOrderEvents, e => e is OrderRejected && e.ClientOrderId == order.ClientOrderId);
    }
}
