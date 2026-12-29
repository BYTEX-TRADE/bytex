using System.Text.Json;
using Bytex.Adapters.Bitget;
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
namespace Bytex.Adapters.Tests.Bitget;

public sealed partial class BitgetExecutionClientTests
{
    [Theory]
    [InlineData(BitgetProductType.Spot)]
    [InlineData(BitgetProductType.UsdtFutures)]
    public async Task Issue4327_Unsupported_iceberg_does_not_expose_the_full_size(BitgetProductType product)
    {
        await using Rig rig = await new Rig(product).ConnectAsync();
        var order = rig.Orders.Limit(rig.Instrument, OrderSide.Sell, rig.Qty(0.05m), rig.At(85000m), displayQuantity: rig.Qty(0.01m));

        await rig.SubmitAsync(order);

        Assert.Empty(rig.Server.RequestsTo(product == BitgetProductType.Spot ? SpotPlaceOrder : FuturesPlaceOrder));
        Assert.Contains(rig.Sink.AllOrderEvents, e => e is OrderRejected && e.ClientOrderId == order.ClientOrderId);
    }

    [Theory]
    [InlineData(BitgetProductType.Spot, TimeInForce.Ioc)]
    [InlineData(BitgetProductType.Spot, TimeInForce.Fok)]
    [InlineData(BitgetProductType.UsdtFutures, TimeInForce.Ioc)]
    [InlineData(BitgetProductType.UsdtFutures, TimeInForce.Fok)]
    public async Task Issue4252_Limit_instructions_cannot_be_weakened(BitgetProductType product, TimeInForce lifetime)
    {
        await using Rig rig = await new Rig(product).ConnectAsync();
        var order = rig.Orders.Limit(rig.Instrument, OrderSide.Sell, rig.Qty(0.05m), rig.At(85000m), timeInForce: lifetime, postOnly: true);

        await rig.SubmitAsync(order);

        Assert.Empty(rig.Server.RequestsTo(product == BitgetProductType.Spot ? SpotPlaceOrder : FuturesPlaceOrder));
        Assert.Contains(rig.Sink.AllOrderEvents, e => e is OrderRejected && e.ClientOrderId == order.ClientOrderId);
    }
}
