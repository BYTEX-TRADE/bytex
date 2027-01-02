using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Tests.Support;

namespace Bytex.Core.Tests.Engines;

public sealed class Review42CancelTests
{
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void Issue2575_Deferred_cancellation_preserves_the_resolved_cancel_route(bool explicitCancel, bool batch)
    {
        ExecHarness h = new();
        var client = new RecordingExecutionClient(h.Services, TestIds.Binance, clientId: "DESK-B");
        h.Engine.RegisterClient(client);
        var order = TestOrders.Limit("early", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "120.00");
        h.Submit(order, clientId: explicitCancel ? h.Client.ClientId : client.ClientId);
        h.Engine.Process(TestEvents.Submitted(order));
        var cancel = new CancelOrder(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId,
            null, explicitCancel ? client.ClientId : null, Guid.NewGuid(), h.Clock.Timestamp);
        if (batch)
        {
            h.Engine.Execute(new BatchCancelOrders(order.ModuleHostId, order.StrategyId, order.MarketKey,
                [cancel with { ClientId = null }], client.ClientId, Guid.NewGuid(), h.Clock.Timestamp));
        }
        else
        {
            h.Engine.Execute(cancel);
        }
        Assert.Single(client.Received<CancelOrder>());
        h.Engine.Process(new OrderCancelRejected(order.ModuleHostId, order.StrategyId, order.MarketKey,
            order.ClientOrderId, null, order.AccountId, "not yet listed", Guid.NewGuid(), h.Clock.Timestamp, h.Clock.Timestamp));
        h.Engine.Process(TestEvents.Accepted(order, "venue-1"));
        Assert.Empty(h.Client.Received<CancelOrder>());
        var retry = Assert.Single(client.Received<CancelOrder>().Skip(1));
        Assert.Equal(client.ClientId, retry.ClientId);
        Assert.Equal(new VenueOrderId("venue-1"), retry.VenueOrderId);
        h.Engine.Process(TestEvents.Canceled(order));
        Assert.Equal(2, client.Received<CancelOrder>().Count());
    }
}
