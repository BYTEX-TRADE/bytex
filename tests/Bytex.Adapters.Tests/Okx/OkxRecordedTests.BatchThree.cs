using System.Text.Json;
using Bytex.Adapters.Okx;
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

namespace Bytex.Adapters.Tests.Okx;

public sealed partial class OkxRecordedTests
{
    [Fact]
    public async Task Issue4946_BatchThree_ClientOnlyAmendAndCancelKeepVenueIdentityThroughRefusals()
    {
        using Fixture f = new();
        await f.Client.Instruments.LoadAllAsync(default);
        var order = f.Add();
        f.Reply = _ => """{"code":"1","msg":"declined","data":[{"sCode":"51000","sMsg":"refused"}]}""";
        await f.Amend(order);
        await f.Cancel(order);
        Assert.Equal(2, f.Calls.Count);
        Assert.Collection(f.Sink.AllOrderEvents,
            e => Assert.Equal(order.VenueOrderId, Assert.IsType<OrderPendingUpdate>(e).VenueOrderId),
            e => Assert.Equal(order.VenueOrderId, Assert.IsType<OrderModifyRejected>(e).VenueOrderId),
            e => Assert.Equal(order.VenueOrderId, Assert.IsType<OrderPendingCancel>(e).VenueOrderId),
            e => Assert.Equal(order.VenueOrderId, Assert.IsType<OrderCancelRejected>(e).VenueOrderId));
    }

    [Fact]
    public async Task Issue4969_BatchThree_PositionRowsDistinguishZeroFromRealValues()
    {
        using Fixture f = new(OkxInstrumentType.Swap);
        await f.Client.Instruments.LoadAllAsync(default);
        f.Reply = _ => OkxPayloads.Envelope("""
            [{"instId":"BTC-USDT-SWAP","pos":"2","avgPx":"0","uTime":"0"},
             {"instId":"BTC-USDT-SWAP","pos":"-1","avgPx":"76000","uTime":"1688888000000"}]
            """);
        var reports = await f.Client.GeneratePositionStatusReportsAsync(_swap, null, null, default);
        Assert.Equal(new[] { _now, UnixNanos.FromMilliseconds(1688888000000) }, reports.Select(r => r.TsLast));
        Assert.Equal(new decimal?[] { null, 76000m }, reports.Select(r => r.AvgPxOpen));
    }

    [Theory]
    [InlineData(0L, 0L)]
    [InlineData(1688888000000L, 0L)]
    [InlineData(1688888000000L, 1688888000500L)]
    public async Task Issue5257_BatchThree_BalanceAndOrderUpdatesUseMeaningfulTimes(long created, long changed)
    {
        using Fixture f = new();
        await f.Client.Instruments.LoadAllAsync(default);
        var order = f.Add();
        string account = JsonSerializer.Serialize(new[] { new { uTime = changed, details = new[] { new { ccy = "USDT", eq = "500" } } } });
        string orders = JsonSerializer.Serialize(new[] { new
        {
            instId = "BTC-USDT", ordId = Ord, clOrdId = order.ClientOrderId.Value, state = "canceled", side = "buy",
            ordType = "limit", px = "100", sz = "1", cTime = created, uTime = changed,
        } });
        await f.Account($"{{\"arg\":{{\"channel\":\"account\"}},\"data\":{account}}}");
        await f.Account($"{{\"arg\":{{\"channel\":\"orders\"}},\"data\":{orders}}}");
        f.Reply = _ => OkxPayloads.Envelope(orders);
        var report = await f.Client.GenerateOrderStatusReportAsync(_btc, order.ClientOrderId, order.VenueOrderId, default);
        Assert.NotNull(report);
        var acceptedAt = created > 0 ? UnixNanos.FromMilliseconds(created) : _now;
        var last = changed > 0 ? UnixNanos.FromMilliseconds(changed) : acceptedAt;
        Assert.Equal(changed > 0 ? last : _now, (await f.Sink.NextAccountStateAsync()).EventTime);
        Assert.Equal(last, Assert.IsType<OrderCanceled>(Assert.Single(f.Sink.AllOrderEvents)).EventTime);
        Assert.Equal(acceptedAt, report.TsAccepted);
        Assert.Equal(last, report.TsLast);
    }
}
