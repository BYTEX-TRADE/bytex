using Bytex.Core.Model;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Orders;

namespace Bytex.Adapters.Tests.Kucoin;

public sealed partial class KucoinExecutionClientTests
{
    [Theory]
    [InlineData(TriggerType.BidAsk)]
    [InlineData(TriggerType.MarkPrice)]
    [InlineData(TriggerType.IndexPrice)]
    public async Task A_spot_stop_on_a_reference_spot_cannot_watch_is_not_sent_as_last(TriggerType reference)
    {
        await using Rig rig = await new Rig().ConnectAsync();
        StopMarketOrder stop = rig.Track(rig.Orders.StopMarket(rig.Instrument.Id, OrderSide.Sell, rig.Qty(0.5m), rig.Px(49_000m), reference));

        await rig.SubmitAsync(stop);

        Assert.IsType<OrderRejected>(await rig.Sink.NextOrderEventAsync());
        Assert.Empty(rig.Server.RequestsTo("/api/v1/stop-order"));
    }
}
