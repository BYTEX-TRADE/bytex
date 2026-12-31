using System.Text.Json;
using Bytex.Adapters.Kraken;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Adapters;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Model.Reports;
using Bytex.Core.Trading;
namespace Bytex.Adapters.Tests.Kraken;

public sealed partial class KrakenExecutionClientTests
{
    [Fact]
    public async Task Issue4325_Unsupported_iceberg_does_not_expose_the_full_size()
    {
        await using FuturesRig rig = await new FuturesRig().ConnectAsync();
        var order = rig.Orders.Limit(rig.Instrument.Id, OrderSide.Sell, rig.Instrument.MakeQuantity(0.05m), rig.Instrument.MakePrice(85000m), displayQuantity: rig.Instrument.MakeQuantity(0.01m));

        await rig.SubmitAsync(order);

        Assert.Empty(rig.Server.RequestsTo("/derivatives/api/v3/sendorder"));
        Assert.Contains(rig.Sink.AllOrderEvents, e => e is OrderRejected && e.ClientOrderId == order.ClientOrderId);
    }

    [Theory]
    [InlineData(TriggerType.LastPrice, "last")]
    [InlineData(TriggerType.IndexPrice, "index")]
    [InlineData(TriggerType.MarkPrice, "mark")]
    public async Task Issue3703_Stop_uses_the_requested_reference(TriggerType reference, string expected)
    {
        await using FuturesRig rig = await new FuturesRig().ConnectAsync();
        var order = rig.Orders.StopMarket(_perp, OrderSide.Sell, rig.Instrument.MakeQuantity(0.01m), rig.Instrument.MakePrice(50000m), reference);

        await rig.SubmitAsync(order);

        Assert.Equal(expected, Form(rig.LastOrder())["triggerSignal"]);
    }
}
