using Bytex.Adapters.Binance;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;

namespace Bytex.Adapters.Tests.Binance;

public sealed partial class BinanceExecutionCommandTests
{
    [Theory]
    [InlineData("limit-iceberg", false, "0.1")]
    [InlineData("limit-iceberg", true, "0.05")]
    [InlineData("limit-gtc", true, null)]
    public async Task Issue2671_Spot_amendment_never_exposes_the_hidden_remainder(string kind, bool shrink, string? display)
    {
        await using BinanceExecRig rig = new(BinanceAccountType.Spot);
        Order order = Build(rig, kind);
        TrackedOrders.Accept(order, rig.Client.AccountId, "28");
        rig.TradingRuntime.TradingRuntime.Cache.AddOrder(order);
        rig.Routes.On("POST", ReplacePath, """{"cancelResult":"SUCCESS","newOrderResult":"SUCCESS","newOrderResponse":{"orderId":29}}""");
        await AmendSpot(rig, order, shrink ? rig.Qty(0.05m) : null);
        var request = Assert.Single(rig.Server.RequestsTo(ReplacePath));
        BinanceExecRig.AssertSigned(request);
        BinanceExecRig.AssertParameters(request, $"price=24900;quantity={(shrink ? "0.05" : "0.5")};timeInForce=GTC", "");
        if (display is null) { Assert.Null(request.Query("icebergQty")); }
        else { BinanceExecRig.AssertParameters(request, "icebergQty=" + display, ""); }
        Assert.Equal("29", Assert.Single(rig.Sink.AllOrderEvents.OfType<OrderUpdated>()).VenueOrderId?.Value);
    }
}
