using System.Text.Json;
using Bytex.Adapters.Kucoin;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Adapters;
using Bytex.Core.Common;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Live.Network;

namespace Bytex.Adapters.Tests.Kucoin;

public sealed partial class KucoinExecutionClientTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Issue4860_BatchThree_SpotStopReplyCannotReplayAnEarlierStreamAcceptance(bool trigger)
    {
        await using Rig rig = new();
        var stop = rig.Track(rig.Orders.StopMarket(rig.Instrument.Id, OrderSide.Sell, rig.Qty(.02m), rig.Px(80000m)));
        rig.Routes.On("POST", "/api/v1/stop-order", _ =>
        {
            // Complete the private stream transition in the HTTP handler, before returning the placement reply.
            stop.Apply(Assert.IsType<OrderSubmitted>(Assert.Single(rig.Sink.AllOrderEvents)));
            void Push(string handler, string type)
            {
                var update = JsonSerializer.SerializeToElement(new { type, orderId = "783", clientOid = stop.ClientOrderId.Value });
                OfflineVenue.Delegate<Action<JsonElement>>(rig.Client, handler)(update);
                stop.Apply(rig.Sink.AllOrderEvents.Last());
            }
            Push("HandleStopOrder", "open");
            if (trigger) { Push("HandleStopOrder", "triggered"); }
            return StubResponse.Json(KucoinPayloads.Envelope("""{"orderId":"783"}"""));
        });
        await rig.SubmitAsync(stop);
        Assert.Equal(trigger ? OrderStatus.Triggered : OrderStatus.Accepted, stop.Status);
        Assert.Single(rig.Sink.AllOrderEvents.OfType<OrderAccepted>());
        Assert.Equal(trigger ? 3 : 2, rig.Sink.AllOrderEvents.Count);
    }

    [Theory]
    [InlineData("triggered")]
    [InlineData("TRIGGERED")]
    public async Task Spot_stop_that_fails_when_triggered_is_closed_with_the_venues_reason(string eventType)
    {
        await using Rig rig = new();
        var stop = rig.Track(rig.Orders.StopMarket(rig.Instrument.Id, OrderSide.Sell, rig.Qty(.02m), rig.Px(80000m)));
        rig.Routes.On("POST", "/api/v1/stop-order", KucoinPayloads.Envelope("""{"orderId":"783"}"""));
        await rig.SubmitAsync(stop);
        foreach (var e in rig.Sink.AllOrderEvents) { stop.Apply(e); }
        Assert.Equal(OrderStatus.Accepted, stop.Status);

        OfflineVenue.Delegate<Action<JsonElement>>(rig.Client, "HandleStopOrder")(JsonSerializer.SerializeToElement(new
        {
            type = eventType, orderId = "783", clientOid = stop.ClientOrderId.Value,
            triggerSuccess = false, error = "error.createOrder.accountBalanceInsufficient",
        }));

        var rejected = Assert.IsType<OrderRejected>(rig.Sink.AllOrderEvents[^1]);
        Assert.Equal("error.createOrder.accountBalanceInsufficient", rejected.Reason);
        stop.Apply(rejected);
        Assert.True(stop.IsClosed);
    }

    [Fact]
    public async Task Issue5073_BatchThree_SpotCorrectedTradeIsNotSuppressedByInvalidRows()
    {
        await using Rig rig = new();
        var items = new[] { (0, 100), (1, 0), (1, 100), (1, 100) }.Select(row => new
        {
            symbol = "BTC-USDT", tradeId = "t-8", orderId = "26", side = "buy",
            size = row.Item1, price = row.Item2, createdAt = 1688888000000L,
        });
        rig.Routes.On("GET", "/api/v1/hf/fills",
            KucoinPayloads.Envelope(JsonSerializer.Serialize(new { currentPage = 1, totalPage = 1, items })));
        var reports = await rig.Client.GenerateFillReportsAsync(rig.Instrument.Id, null, null, null, default);
        var fill = Assert.Single(reports);
        Assert.Equal("t-8", fill.TradeId.Value);
        Assert.True(fill.LastQty.Value > 0m);
        Assert.Equal(100m, fill.LastPx.Value);
    }
}
