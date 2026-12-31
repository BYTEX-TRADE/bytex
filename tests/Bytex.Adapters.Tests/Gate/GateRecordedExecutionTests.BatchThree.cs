using System.Text.Json;
using Bytex.Adapters.Gate;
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

namespace Bytex.Adapters.Tests.Gate;

public sealed partial class GateRecordedExecutionTests
{
    [Fact]
    public async Task Issue4710_BatchThree_DeliveryRejectionReachesRequestingStrategyWithoutCache()
    {
        using Fixture f = new(GateProductType.Delivery);
        ModifyOrder change = new(f.Runtime.Services.ModuleHostId, _strategy, _btc, new ClientOrderId("uncached"),
            new VenueOrderId("459"), null, new Price(55m, 1), null, null, Guid.NewGuid(), _time);
        await f.Client.ModifyOrderAsync(change, default);
        var response = Assert.IsType<OrderModifyRejected>(Assert.Single(f.Sink.AllOrderEvents));
        Assert.Equal((_strategy, change.MarketKey, change.ClientOrderId, change.VenueOrderId),
            (response.StrategyId, response.MarketKey, response.ClientOrderId, response.VenueOrderId));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Issue4614_BatchThree_FinishReplayCannotRecancelOrUndoAFill(bool filled)
    {
        using Fixture f = new(GateProductType.Spot);
        await f.Instruments.LoadAllAsync(default);
        var order = f.Add("G31");
        const string finish = """{"event":"finish","text":"t-G31","id":"28","finish_as":"cancelled","update_time_ms":"1700000000000"}""";
        if (filled)
        {
            TrackedOrders.PartFill(order, f.Client.AccountId, f.Instruments.Find(_btc)!, order.Quantity.Value);
        }
        else
        {
            TrackedOrders.Accept(order, f.Client.AccountId, "28");
            f.Push("HandleOrderChange", finish);
            order.Apply(Assert.IsType<OrderCanceled>(Assert.Single(f.Sink.AllOrderEvents)));
        }

        f.Push("HandleOrderChange", finish);
        f.Push("HandleOrderChange", finish);
        Assert.Equal(filled ? OrderStatus.Filled : OrderStatus.Canceled, order.Status);
        Assert.Equal(filled ? 0 : 1, f.Sink.AllOrderEvents.Count);
    }
}
