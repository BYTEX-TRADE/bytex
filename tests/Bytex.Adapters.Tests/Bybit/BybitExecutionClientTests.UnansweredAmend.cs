using Bytex.Adapters.Bybit;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;

namespace Bytex.Adapters.Tests.Bybit;

public sealed partial class BybitExecutionClientTests
{
    // Why: a request that times out ends in OperationCanceledException. The order is already PendingUpdate by then, so
    // something has to move it out of that state. The token is cancelled here because a real timeout, with its retries, takes about 90 seconds.
    [Fact]
    public async Task An_amendment_that_gets_no_answer_does_not_leave_the_order_pending()
    {
        await using BybitExecRig rig = new(BybitProductType.Linear);
        using CancellationTokenSource unanswered = new();
        rig.Routes.On("POST", "/v5/order/amend", _ =>
        {
            unanswered.Cancel();
            return StubResponse.Json(_ok);
        });
        ModifyOrder move = new(rig.TradingRuntime.Services.ModuleHostId, BybitExecRig.Strategy, rig.Instrument.Id, new ClientOrderId("O-1"), null, null, rig.Px(24_900m), null, null, Guid.NewGuid(), TestTradingRuntime.Now);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => rig.Client.ModifyOrderAsync(move, unanswered.Token).WaitAsync(Wait.Timeout));

        Assert.Equal([typeof(OrderPendingUpdate), typeof(OrderModifyRejected)], rig.Sink.AllOrderEvents.Select(e => e.GetType()));
    }
}
