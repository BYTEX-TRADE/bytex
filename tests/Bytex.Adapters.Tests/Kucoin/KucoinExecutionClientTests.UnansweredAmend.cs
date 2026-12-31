using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Orders;

namespace Bytex.Adapters.Tests.Kucoin;

public sealed partial class KucoinExecutionClientTests
{
    // Why: a request that times out ends in OperationCanceledException. The order is already PendingUpdate by then, so
    // something has to move it out of that state. The token is cancelled here because a real timeout, with its retries, takes about 90 seconds.
    [Fact]
    public async Task An_alter_that_gets_no_answer_does_not_leave_the_order_pending()
    {
        await using Rig rig = await new Rig().ConnectAsync();
        using CancellationTokenSource unanswered = new();
        rig.Routes.On("POST", "/api/v1/hf/orders/alter", _ => Unanswered(unanswered));
        LimitOrder order = rig.Track(rig.Orders.Limit(rig.Instrument.Id, OrderSide.Buy, rig.Qty(0.5m), rig.Px(50_000m)));
        ModifyOrder move = new(rig.TradingRuntime.Services.ModuleHostId, Rig.Strategy, order.MarketKey, order.ClientOrderId, null, null, rig.Px(49_500m), null, null, Guid.NewGuid(), TestTradingRuntime.Now);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => rig.Client.ModifyOrderAsync(move, unanswered.Token).WaitAsync(Wait.Timeout));

        Assert.Equal([typeof(OrderPendingUpdate), typeof(OrderModifyRejected)], rig.Sink.AllOrderEvents.Select(e => e.GetType()));
    }

    [Theory]
    [InlineData("cancel the old stop")]
    [InlineData("place the new stop")]
    [InlineData("place the previous stop again")]
    public async Task A_stop_replacement_that_gets_no_answer_does_not_leave_the_order_pending(string unansweredStep)
    {
        await using Rig rig = await new Rig().ConnectAsync();
        StopMarketOrder stop = await PlacedStopAsync(rig);
        using CancellationTokenSource unanswered = new();
        int placements = 0;
        if (unansweredStep == "cancel the old stop")
        {
            rig.Routes.On("DELETE", "/api/v1/stop-order/cancelOrderByClientOid", _ => Unanswered(unanswered));
        }
        else
        {
            rig.Routes.On("POST", "/api/v1/stop-order", _ => unansweredStep == "place the previous stop again" && Interlocked.Increment(ref placements) == 1
                ? StubResponse.Error(400, KucoinPayloads.Error("400100", "refused"))
                : Unanswered(unanswered));
        }

        ModifyOrder move = new(rig.TradingRuntime.Services.ModuleHostId, Rig.Strategy, stop.MarketKey, stop.ClientOrderId, null, null, null, rig.Px(49_400m), null, Guid.NewGuid(), TestTradingRuntime.Now);
        int before = rig.Sink.AllOrderEvents.Count;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => rig.Client.ModifyOrderAsync(move, unanswered.Token).WaitAsync(Wait.Timeout));

        Assert.Equal([typeof(OrderPendingUpdate), typeof(OrderModifyRejected)], rig.Sink.AllOrderEvents.Skip(before).Select(e => e.GetType()));
    }

    private static StubResponse Unanswered(CancellationTokenSource request)
    {
        request.Cancel();
        return StubResponse.Json(KucoinPayloads.Envelope("{}"));
    }
}
