using Bytex.Adapters.Bybit;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Orders;

namespace Bytex.Adapters.Tests.Bybit;

public sealed partial class BybitExecutionClientTests
{
    /// <summary>
    /// Since 2026-12-03 the venue leaves Cancelled, Rejected and Deactivated orders out of an order-history answer
    /// unless orderStatus names them, and a request naming Cancelled leaves out partially filled orders.
    /// </summary>
    [Fact]
    public async Task Order_history_includes_the_cancelled_orders_the_venue_returns_only_when_asked()
    {
        await using var rig = new BybitExecRig(BybitProductType.Linear);
        string filled = OrderRow("Filled");
        string cancelled = OrderRow("Cancelled").Replace("1321052653536515584", "cancelled-1", StringComparison.Ordinal);
        rig.Routes.On("GET", "/v5/order/history", request =>
        {
            string asked = request.QueryPairs.FirstOrDefault(p => p.Key == "orderStatus").Value ?? string.Empty;
            string row = asked.Split(',').Contains("Cancelled") ? cancelled : filled;
            return StubResponse.Json(BybitPayloads.Envelope("{\"list\":[" + row + "]}"));
        });

        var reports = await rig.Client.GenerateOrderStatusReportsAsync(rig.Instrument.Id, null, null, false, default);

        Assert.Equal(2, reports.Count);
        Assert.Equal(OrderStatus.Canceled, Assert.Single(reports, r => r.VenueOrderId.Value == "cancelled-1").OrderStatus);
    }
}
