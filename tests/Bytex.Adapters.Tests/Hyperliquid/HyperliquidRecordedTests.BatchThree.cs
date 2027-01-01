using System.Text.Json;
using Bytex.Adapters.Hyperliquid;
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

namespace Bytex.Adapters.Tests.Hyperliquid;

public sealed partial class HyperliquidRecordedTests
{
    [Fact]
    public async Task Issue4150_BatchThree_EmptyAmendDoesNotReplaceTheWorkingOrder()
    {
        using Fixture f = new();
        var order = await f.OrderAsync(accepted: true);
        await f.Exec.ModifyOrderAsync(new ModifyOrder(order.ModuleHostId, _strategy, _btc, order.ClientOrderId,
            null, null, null, null, null, Guid.NewGuid(), TestTradingRuntime.Now), default);
        Assert.Empty(f.Writes);
        Assert.Equal(order.VenueOrderId, Assert.IsType<OrderModifyRejected>(Assert.Single(f.Events.AllOrderEvents)).VenueOrderId);
        Assert.Equal("101", order.VenueOrderId!.Value.Value);
        Assert.Equal(OrderStatus.Accepted, order.Status);
    }

    [Theory]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("88000")]
    public async Task Issue4985_BatchThree_AccountSnapshotTimeAndEntryPrice(string entry)
    {
        using Fixture f = new();
        await f.Exec.Instruments.LoadAllAsync(default);
        f.Read = _ => JsonSerializer.Serialize(new
        {
            time = 1688888000000L,
            assetPositions = new[] { new { position = new { coin = "BTC", szi = "1", entryPx = entry } } },
        });
        var report = Assert.Single(await f.Exec.GeneratePositionStatusReportsAsync(_btc, null, null, default));
        Assert.Equal(UnixNanos.FromMilliseconds(1688888000000), report.TsLast);
        Assert.Equal(entry == "88000" ? 88000m : (decimal?)null, report.AvgPxOpen);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Issue5244_BatchThree_StreamAndRecoveryNeverTreatZeroAsEpoch(bool valid)
    {
        using Fixture f = new();
        var order = await f.OrderAsync(accepted: true);
        long created = valid ? 1688888000000 : 0;
        long changed = valid ? 1688888000300 : 0;
        string row = Row(cloid: HyperliquidVenue.CloidFor(order.ClientOrderId))
            .Replace("1700000000000", created.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
        string update = $"{{\"order\":{row},\"status\":\"canceled\",\"statusTimestamp\":{changed}}}";
        f.Read = _ => $"{{\"order\":{update}}}";
        await f.Account($"{{\"channel\":\"orderUpdates\",\"data\":[{update}]}}");
        var report = await f.Exec.GenerateOrderStatusReportAsync(_btc, null, order.VenueOrderId, default);
        Assert.NotNull(report);
        var changedAt = valid ? UnixNanos.FromMilliseconds(changed) : TestTradingRuntime.Now;
        Assert.Equal(changedAt, Assert.IsType<OrderCanceled>(Assert.Single(f.Events.AllOrderEvents)).EventTime);
        Assert.Equal(changedAt, report.TsLast);
        Assert.Equal(valid ? UnixNanos.FromMilliseconds(created) : TestTradingRuntime.Now, report.TsAccepted);
    }
}
