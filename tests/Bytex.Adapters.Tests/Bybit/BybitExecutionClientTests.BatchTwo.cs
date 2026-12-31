using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bytex.Adapters.Bybit;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Model.Reports;

namespace Bytex.Adapters.Tests.Bybit;

public sealed partial class BybitExecutionClientTests
{
    [Fact]
    public async Task Issue3727_BatchTwo_OrderWindowRetainsNanosecondPrecision()
    {
        await using var rig = new BybitExecRig(BybitProductType.Linear);
        string first = OrderRow();
        string second = first.Replace("1672217748287", "1672217748288", StringComparison.Ordinal)
            .Replace("1321052653536515584", "next", StringComparison.Ordinal);
        rig.Routes.On("GET", "/v5/order/history", BybitPayloads.Envelope("{\"list\":[" + first + "," + second + "]}"));
        var start = UnixNanos.FromMilliseconds(1672217748287).AddNanos(500000);
        var rows = await rig.Client.GenerateOrderStatusReportsAsync(rig.Instrument.Id, start,
            UnixNanos.FromMilliseconds(1672217748288), false, default);
        Assert.Equal("next", Assert.Single(rows).VenueOrderId.Value);
    }

    [Theory]
    [InlineData("Triggered")]
    [InlineData("Cancelled")]
    [InlineData("Rejected")]
    public async Task Issue4313_BatchTwo_ReplayingAnAppliedTransitionDoesNotPublishItTwice(string status)
    {
        await using var rig = new BybitExecRig(BybitProductType.Linear);
        var (session, _, _) = await rig.ConnectAsync(Wallet);
        var order = rig.Placed("O-1");
        rig.Placed("barrier");
        TrackedOrders.Accept(order, rig.Client.AccountId, "5cf98598-39a7-459e-97bf-76ca765ee020");
        await session.SendTextAsync(OrderMessage(status));
        order.Apply(await rig.Sink.NextOrderEventAsync());
        var applied = order.Status;
        await session.SendTextAsync(OrderMessage(status));
        await session.SendTextAsync(OrderMessage("New", "barrier"));
        Assert.Equal("barrier", (await rig.Sink.NextOrderEventAsync()).ClientOrderId.Value);
        Assert.Equal(applied, order.Status);
    }

    [Theory]
    [InlineData("Buy", "Market", 2, OrderType.MarketIfTouched)]
    [InlineData("Sell", "Limit", 1, OrderType.LimitIfTouched)]
    public async Task Issue5798_BatchTwo_TriggerDirectionMeansTheSameInExecutionAndRecovery(
        string side, string kind, int direction, OrderType type)
    {
        await using var rig = new BybitExecRig(BybitProductType.Linear);
        var (session, _, _) = await rig.ConnectAsync(Wallet);
        rig.Placed("O-1");
        string fields = $"\"side\":\"{side}\",\"triggerDirection\":{direction}";
        string row = OrderRow(orderType: kind, stopOrderType: "Stop")
            .Replace("\"side\":\"Sell\"", fields, StringComparison.Ordinal);
        var report = await SingleReportAsync(rig, row);
        Assert.Equal(type, report.OrderType);
        await session.SendTextAsync(ExecutionMessage("hit")
            .Replace("\"side\":\"Sell\"", fields, StringComparison.Ordinal)
            .Replace("\"Market\"", $"\"{kind}\"", StringComparison.Ordinal)
            .Replace("\"UNKNOWN\"", "\"Stop\"", StringComparison.Ordinal));
        var fill = await rig.Sink.NextOrderEventAsync<OrderFilled>();
        Assert.Equal(report.OrderType, fill.OrderType);
    }

    [Fact]
    public async Task Issue3696_BatchTwo_InterruptedCancelAllowsRetryOnConfirmedOpenOrder()
    {
        await using var rig = new BybitExecRig(BybitProductType.Linear);
        var order = rig.Placed("O-20231114-001");
        TrackedOrders.Accept(order, rig.Client.AccountId, "1321052653536515584");
        var command = new CancelOrder(order.ModuleHostId, order.StrategyId, order.MarketKey,
            order.ClientOrderId, order.VenueOrderId, null, Guid.NewGuid(), TestTradingRuntime.Now);
        using var timeout = new CancellationTokenSource();
        int calls = 0;
        rig.Routes.On("POST", "/v5/order/cancel", _ =>
        {
            if (++calls == 1) { timeout.Cancel(); }
            return StubResponse.Json(_ok);
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => rig.Client.CancelOrderAsync(command, timeout.Token));
        var report = await SingleReportAsync(rig, OrderRow());
        Assert.True(report.IsOpen);
        foreach (var e in rig.Sink.AllOrderEvents) { order.Apply(e); }
        Assert.Equal(OrderStatus.Accepted, order.Status);
        Assert.DoesNotContain(rig.Sink.AllOrderEvents, e => e is OrderCanceled);
        await rig.Client.CancelOrderAsync(command, default);
        Assert.Equal(2, calls);
    }
}
