using System.Diagnostics;
using Bytex.Adapters.Bybit;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;

namespace Bytex.Adapters.Tests.Bybit;

// Why: Bybit allows ten order cancels a second per UID and answers the rest with retCode 10006 in a 200 body, which the
// transport's 429 retry never sees. A refused cancel was not processed, so the order is still working and the request
// can be sent again. https://bybit-exchange.github.io/docs/v5/rate-limit
public sealed class BybitCancelRateTests
{
    private const string Ok = """{"retCode":0,"retMsg":"OK","result":{}}""";
    private const string TooManyVisits = """{"retCode":10006,"retMsg":"Too many visits. Exceeded the API Rate Limit.","result":{}}""";

    private static CancelOrder Cancel(BybitExecRig rig) =>
        new(rig.TradingRuntime.Services.ModuleHostId, BybitExecRig.Strategy, rig.Instrument.Id, new ClientOrderId("O-1"), null, null, Guid.NewGuid(), TestTradingRuntime.Now);

    [Fact]
    public async Task A_cancel_refused_for_rate_is_sent_again_and_not_reported_as_rejected()
    {
        await using BybitExecRig rig = new(BybitProductType.Linear);
        int calls = 0;
        rig.Routes.On("POST", "/v5/order/cancel", _ => StubResponse.Json(Interlocked.Increment(ref calls) == 1 ? TooManyVisits : Ok));

        long started = Stopwatch.GetTimestamp();

        await rig.Client.CancelOrderAsync(Cancel(rig), CancellationToken.None).WaitAsync(Wait.Timeout);

        // The limit is counted over a rolling second, so an immediate repeat would only be refused again.
        Assert.True(Stopwatch.GetElapsedTime(started) >= TimeSpan.FromMilliseconds(900));
        Assert.Equal(2, rig.Server.RequestsTo("/v5/order/cancel").Count);
        Assert.Equal([typeof(OrderPendingCancel)], rig.Sink.AllOrderEvents.Select(e => e.GetType()));
        BybitExecRig.AssertSigned(rig.Server.RequestsTo("/v5/order/cancel")[1]);
    }

    [Fact]
    public async Task A_cancel_the_venue_keeps_refusing_for_rate_is_given_up_on_and_rejected()
    {
        await using BybitExecRig rig = new(BybitProductType.Linear);
        rig.Routes.On("POST", "/v5/order/cancel", _ => StubResponse.Json(TooManyVisits));

        await rig.Client.CancelOrderAsync(Cancel(rig), CancellationToken.None).WaitAsync(Wait.Timeout);

        Assert.Equal(5, rig.Server.RequestsTo("/v5/order/cancel").Count);
        Assert.IsType<OrderCancelRejected>(rig.Sink.AllOrderEvents[^1]);
    }
}
