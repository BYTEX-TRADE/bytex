using System.Text.Json;
using Bytex.Adapters.Bybit;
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

namespace Bytex.Adapters.Tests.Bybit;

public sealed partial class BybitRecordedTests
{
    [Fact]
    public async Task Issue4115_BatchThree_EmptyAmendLeavesWorkingOrderAlone()
    {
        using Fixture f = new();
        var order = f.Add();
        await f.Exec.ModifyOrderAsync(new ModifyOrder(order.ModuleHostId, _strategy, f.Key, order.ClientOrderId,
            null, null, null, null, null, Guid.NewGuid(), _now), default);
        Assert.Empty(f.Calls);
        var rejection = Assert.IsType<OrderModifyRejected>(Assert.Single(f.Sink.AllOrderEvents));
        Assert.Equal(order.VenueOrderId, rejection.VenueOrderId);
        Assert.Equal(OrderStatus.Accepted, order.Status);
    }

    [Fact]
    public async Task Issue4944_BatchThree_ClientIdOnlyRefusalsAreCorrelatedAcrossAmendAndCancel()
    {
        using Fixture f = new();
        var order = f.Add();
        f.Reply = _ => """{"retCode":110001,"retMsg":"refused","result":{}}""";
        await f.Exec.ModifyOrderAsync(new ModifyOrder(order.ModuleHostId, _strategy, f.Key, order.ClientOrderId, null,
            null, f.Instrument.MakePrice(49900m), null, null, Guid.NewGuid(), _now), default);
        await f.Exec.CancelOrderAsync(new CancelOrder(order.ModuleHostId, _strategy, f.Key, order.ClientOrderId,
            null, null, Guid.NewGuid(), _now), default);
        Assert.Equal(2, f.Calls.Count);
        Assert.Collection(f.Sink.AllOrderEvents,
            e => Assert.Equal(order.VenueOrderId, Assert.IsType<OrderPendingUpdate>(e).VenueOrderId),
            e => Assert.Equal(order.VenueOrderId, Assert.IsType<OrderModifyRejected>(e).VenueOrderId),
            e => Assert.Equal(order.VenueOrderId, Assert.IsType<OrderPendingCancel>(e).VenueOrderId),
            e => Assert.Equal(order.VenueOrderId, Assert.IsType<OrderCancelRejected>(e).VenueOrderId));
    }

    [Theory]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("1688888000000")]
    public async Task Issue4963_BatchThree_PositionTimeUsesObservationOnlyForMissingTime(string time)
    {
        using Fixture f = new();
        f.Reply = _ => Page([new { symbol = "BTCUSDT", size = ".3", side = "Sell", updatedTime = time }]);
        var report = Assert.Single(await f.Exec.GeneratePositionStatusReportsAsync(f.Key, null, null, default));
        Assert.Equal(time.Length > 1 ? UnixNanos.FromMilliseconds(1688888000000) : _now, report.TsLast);
    }
}
