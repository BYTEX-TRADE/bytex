using Bytex.Adapters.Hyperliquid;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;

namespace Bytex.Adapters.Tests.Hyperliquid;

// Why: an immediate order that executes only in part ends on this venue with the status "filled" and the unexecuted
// quantity left in "sz". Its fills never add up to the order, so without a cancellation it stays open for good.
public sealed partial class HyperliquidExecutionClientTests
{
    private static string FilledInPart(ClientOrderId clientOrderId) =>
        OrderUpdate(clientOrderId, "filled").Replace("\"sz\":\"0.01\"", "\"sz\":\"0.006\"", StringComparison.Ordinal);

    private static string PartOfTheFill(ClientOrderId clientOrderId) =>
        Fill(clientOrderId)
            .Replace("\"sz\":\"0.31975\"", "\"sz\":\"0.004\"", StringComparison.Ordinal)
            .Replace("\"side\":\"A\"", "\"side\":\"B\"", StringComparison.Ordinal);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_immediate_order_filled_in_part_is_canceled_once_its_fills_have_arrived(bool fillsFirst)
    {
        await using Rig rig = await new Rig().ConnectAsync();
        LimitOrder order = rig.Track(rig.Orders.Limit(rig.Btc.Id, OrderSide.Buy, rig.Btc.MakeQuantity(0.01m),
            rig.Btc.MakePrice(83000m), TimeInForce.Ioc));
        await rig.SubmitAsync(order);
        await rig.Sink.NextOrderEventAsync<OrderSubmitted>();

        await rig.Session.SendTextAsync(fillsFirst ? PartOfTheFill(order.ClientOrderId) : FilledInPart(order.ClientOrderId));
        await rig.Session.SendTextAsync(fillsFirst ? FilledInPart(order.ClientOrderId) : PartOfTheFill(order.ClientOrderId));

        // The fill is reported first either way: a fill applied after the cancellation would reopen the order.
        Assert.Equal(0.004m, (await rig.Sink.NextOrderEventAsync<OrderFilled>()).LastQty.Value);
        Assert.Equal(order.ClientOrderId, (await rig.Sink.NextOrderEventAsync<OrderCanceled>()).ClientOrderId);
    }

    [Fact]
    public async Task A_status_report_for_an_order_filled_in_part_says_it_was_canceled()
    {
        await using Rig rig = await new Rig().ConnectAsync();
        rig.Server.Handler = _ => StubResponse.Json("""
            {"status":"order","order":{"order":{"coin":"BTC","side":"B","limitPx":"83000.0","sz":"0.006","oid":556696349186,"timestamp":1790360256851,"origSz":"0.01","orderType":"Limit","tif":"Ioc"},"status":"filled","statusTimestamp":1790360256851}}
            """);

        var report = await rig.Client.GenerateOrderStatusReportAsync(rig.Btc.Id, null, new VenueOrderId("556696349186"), default);

        Assert.NotNull(report);
        Assert.Equal(0.004m, report.FilledQuantity.Value);
        Assert.Equal(OrderStatus.Canceled, report.OrderStatus);
    }
}
