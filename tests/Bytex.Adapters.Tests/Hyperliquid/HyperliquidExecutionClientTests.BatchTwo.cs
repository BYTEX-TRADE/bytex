using System.Text.Json;
using Bytex.Adapters.Hyperliquid;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Adapters;
using Bytex.Core.Model.Reports;
using Bytex.Core.Trading;

namespace Bytex.Adapters.Tests.Hyperliquid;

public sealed partial class HyperliquidExecutionClientTests
{
    private static LimitOrder Pending(Rig rig) =>
        rig.Orders.Limit(rig.Btc.Id, OrderSide.Buy, rig.Btc.MakeQuantity(1m), rig.Btc.MakePrice(81000m));

    private static Task Amend(Rig rig, Order order) =>
        rig.Client.ModifyOrderAsync(new ModifyOrder(order.ModuleHostId, order.StrategyId, order.MarketKey,
            order.ClientOrderId, order.VenueOrderId, null, rig.Btc.MakePrice(80100m), null, null,
            Guid.NewGuid(), TestTradingRuntime.Now), default);

    private static async Task ReplayThenBarrier(Rig rig, Order order, string status)
    {
        var barrier = rig.Track(Pending(rig));
        await rig.Session.SendTextAsync(OrderUpdate(order.ClientOrderId, status));
        await rig.Session.SendTextAsync(OrderUpdate(barrier.ClientOrderId));
        Assert.Equal(barrier.ClientOrderId, (await rig.Sink.NextOrderEventAsync<OrderAccepted>()).ClientOrderId);
        Assert.Single(rig.Sink.AllOrderEvents);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Issue3355_BatchTwo_RepeatedOpenCannotReverseCancellation(bool pending)
    {
        await using var rig = await new Rig().ConnectAsync();
        var order = Pending(rig);
        TrackedOrders.Accept(order, rig.Client.AccountId, "556696349186");
        if (pending)
        {
            order.Apply(new OrderPendingCancel(order.ModuleHostId, order.StrategyId, order.MarketKey,
                order.ClientOrderId, order.VenueOrderId, rig.Client.AccountId, Guid.NewGuid(),
                TestTradingRuntime.Now, TestTradingRuntime.Now));
        }

        rig.Track(order);
        await ReplayThenBarrier(rig, order, "open");
        Assert.Equal(pending ? OrderStatus.PendingCancel : OrderStatus.Accepted, order.Status);
    }

    [Theory]
    [InlineData("triggered")]
    [InlineData("rejected")]
    [InlineData("canceled")]
    public async Task Issue4331_BatchTwo_TriggerAndTerminalEventsAreIdempotent(string status)
    {
        await using var rig = await new Rig().ConnectAsync();
        var order = Pending(rig);
        TrackedOrders.Accept(order, rig.Client.AccountId, "556696349186");
        var now = TestTradingRuntime.Now;
        order.Apply(status switch
        {
            "triggered" => new OrderTriggered(order.ModuleHostId, order.StrategyId, order.MarketKey,
                order.ClientOrderId, order.VenueOrderId, rig.Client.AccountId, Guid.NewGuid(), now, now),
            "rejected" => new OrderRejected(order.ModuleHostId, order.StrategyId, order.MarketKey,
                order.ClientOrderId, rig.Client.AccountId, "test", Guid.NewGuid(), now, now),
            _ => new OrderCanceled(order.ModuleHostId, order.StrategyId, order.MarketKey,
                order.ClientOrderId, order.VenueOrderId, rig.Client.AccountId, Guid.NewGuid(), now, now),
        });
        rig.Track(order);
        await ReplayThenBarrier(rig, order, status);
    }

    private static object RecoveryRow(string type, long oid, bool trigger = false) => new
    {
        coin = "BTC", oid, orderType = type, isPositionTpsl = trigger, isTrigger = trigger,
        sz = "0.1", origSz = "0.1", side = "B", tif = trigger ? "Gtc" : "FrontendMarket",
        limitPx = "80000", triggerPx = trigger ? "79000" : "0", timestamp = 1780000000000L,
    };

    private static StubResponse StatusReply(string type, bool trigger = false) =>
        StubResponse.Json(JsonSerializer.Serialize(new
        {
            status = "order", order = new { order = RecoveryRow(type, 556696349186L, trigger),
                status = trigger ? "open" : "filled", statusTimestamp = 1780000000100L },
        }));

    [Fact]
    public async Task Filled_reduction_uses_the_acknowledged_size_when_the_position_was_smaller()
    {
        await using Rig rig = await new Rig().ConnectAsync();
        var order = rig.Track(rig.Orders.Limit(rig.Btc.Id, OrderSide.Sell, rig.Btc.MakeQuantity(1m),
            rig.Btc.MakePrice(80000m), TimeInForce.Ioc, reduceOnly: true));
        rig.Server.Handler = request => StubResponse.Json(request.Path == HyperliquidVenue.ExchangePath
            ? """
                {"status":"ok","response":{"type":"order","data":{"statuses":[
                  {"filled":{"oid":42,"totalSz":"0.3","avgPx":"80100"}}]}}}
                """
            : """
                {"status":"order","order":{"order":{"coin":"BTC","oid":42,"side":"A","orderType":"Limit",
                  "limitPx":"80000","origSz":"1","sz":"0","tif":"Ioc","reduceOnly":true,"timestamp":1780000000000},
                  "status":"filled","statusTimestamp":1780000000100}}
                """);

        await rig.SubmitAsync(order);
        var report = await rig.Client.GenerateOrderStatusReportAsync(rig.Btc.Id, order.ClientOrderId, null, default);

        Assert.NotNull(report);
        Assert.Equal(OrderStatus.Filled, report.OrderStatus);
        Assert.Equal(0.3m, report.FilledQuantity.Value);
        Assert.Equal(0m, report.LeavesQuantity.Value);
    }

    private const string ClosedReduction = """
        {"order":{"coin":"BTC","oid":42,"side":"A","orderType":"Stop Market","isTrigger":true,
          "triggerPx":"80500","origSz":"1","sz":"0","reduceOnly":true,"timestamp":1780000000000},
          "status":"filled","statusTimestamp":1780000000100}
        """;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_resting_or_recovered_reduction_counts_each_matching_trade_once(bool submit)
    {
        await using Rig rig = await new Rig().ConnectAsync();
        rig.Server.Handler = request => StubResponse.Json(request.Path == HyperliquidVenue.ExchangePath
            ? """{"status":"ok","response":{"type":"order","data":{"statuses":[{"resting":{"oid":42}}]}}}"""
            : JsonSerializer.Deserialize<JsonElement>(request.Body).GetProperty("type").GetString() switch
            {
                "orderStatus" => """{"status":"order","order":""" + ClosedReduction + "}",
                "historicalOrders" => "[" + ClosedReduction + "]",
                "userFillsByTime" => """
                    [{"coin":"BTC","oid":42,"tid":7,"side":"A","px":"80100","sz":"0.1","time":1780000000040},
                     {"coin":"BTC","oid":42,"tid":7,"side":"A","px":"80100","sz":"0.1","time":1780000000040},
                     {"coin":"BTC","oid":42,"tid":8,"side":"A","px":"80000","sz":"0.2","time":1780000000100},
                     {"coin":"SOL","oid":42,"tid":9,"side":"A","px":"150","sz":"0.4","time":1780000000100},
                     {"coin":"BTC","oid":43,"tid":10,"side":"A","px":"80100","sz":"0.5","time":1780000000100}]
                    """,
                _ => "[]",
            });

        ClientOrderId? clientId = null;
        if (submit)
        {
            var order = rig.Track(rig.Orders.StopMarket(rig.Btc.Id, OrderSide.Sell, rig.Btc.MakeQuantity(1m),
                rig.Btc.MakePrice(80500m), reduceOnly: true));
            await rig.SubmitAsync(order);
            clientId = order.ClientOrderId;
        }

        var single = await rig.Client.GenerateOrderStatusReportAsync(rig.Btc.Id, clientId, submit ? null : new VenueOrderId("42"), default);
        Assert.NotNull(single);
        var history = await rig.Client.GenerateOrderStatusReportsAsync(null, null, null, false, default);
        foreach (var report in new[] { single, Assert.Single(history) })
        {
            Assert.Equal(OrderStatus.Filled, report.OrderStatus);
            Assert.Equal(0.3m, report.FilledQuantity.Value);
            Assert.Equal(0m, report.LeavesQuantity.Value);
        }
    }

    [Fact]
    public async Task Missing_execution_history_cannot_confirm_the_requested_reduction()
    {
        await using Rig rig = await new Rig().ConnectAsync();
        rig.Server.Handler = request => StubResponse.Json(request.Body.Contains("orderStatus", StringComparison.Ordinal)
            ? """{"status":"order","order":""" + ClosedReduction + "}" : "[]");

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            rig.Client.GenerateOrderStatusReportAsync(rig.Btc.Id, null, new VenueOrderId("42"), default));
    }

    [Fact]
    public async Task Issue3476_BatchTwo_RecoveryRecognizesFrontendMarket()
    {
        await using var rig = await new Rig().ConnectAsync();
        rig.Server.Handler = _ => StatusReply("Market");
        var report = await rig.Client.GenerateOrderStatusReportAsync(rig.Btc.Id, null, new VenueOrderId("556696349186"), default);
        Assert.NotNull(report);
        Assert.Equal(OrderType.Market, report.OrderType);
        Assert.Equal(TimeInForce.Ioc, report.TimeInForce);
        Assert.Null(report.Price);
    }

    [Theory]
    [InlineData("Take Profit Limit", OrderType.LimitIfTouched)]
    [InlineData("Stop Limit", OrderType.StopLimit)]
    public async Task Issue3612_BatchTwo_PositionTriggerKeepsItsLimit(string description, OrderType expected)
    {
        await using var rig = await new Rig().ConnectAsync();
        rig.Server.Handler = _ => StatusReply(description, true);
        var report = await rig.Client.GenerateOrderStatusReportAsync(rig.Btc.Id, null, new VenueOrderId("556696349186"), default);
        Assert.NotNull(report);
        Assert.Equal(expected, report.OrderType);
        Assert.Equal(80000m, report.Price?.Value);
    }

    [Fact]
    public async Task Issue3614_BatchTwo_OnlyACompleteAccountSnapshotCanFlattenCachedPositions()
    {
        await using var rig = await new Rig().ConnectAsync();
        var order = Pending(rig);
        TrackedOrders.PartFill(order, rig.Client.AccountId, rig.Btc, 0.1m);
        var fill = (OrderFilled)order.LastEvent;
        rig.TradingRuntime.TradingRuntime.Cache.AddPosition(new Core.Model.Positions.Position(rig.Btc,
            fill with { PositionId = new PositionId("btc-held") }));
        rig.Server.Handler = _ => StubResponse.Json("{}");
        Assert.Empty(await rig.Client.GeneratePositionStatusReportsAsync(null, null, null, default));
        rig.Server.Handler = _ => StubResponse.Json("""{"assetPositions":[]}""");
        var flat = Assert.Single(await rig.Client.GeneratePositionStatusReportsAsync(null, null, null, default));
        Assert.Equal((rig.Btc.Id, PositionSide.Flat, 0m), (flat.MarketKey, flat.PositionSide, flat.Quantity.Value));
    }

    [Fact]
    public async Task Issue3618_BatchTwo_AcknowledgedOrderCanBeAmendedAndQueriedBeforeSocketData()
    {
        await using var rig = await new Rig().ConnectAsync();
        var order = rig.Track(Pending(rig));
        await rig.SubmitAsync(order);
        await Amend(rig, order);
        rig.Server.Handler = _ => StatusReply("Market");
        var report = await rig.Client.GenerateOrderStatusReportAsync(rig.Btc.Id, order.ClientOrderId, null, default);
        Assert.NotNull(report);
        Assert.Equal(556696349186L, rig.LastAction().GetProperty("oid").GetInt64());
        Assert.IsType<OrderUpdated>(rig.Sink.AllOrderEvents.Last());
        Assert.Contains(rig.Server.RequestsTo(HyperliquidVenue.InfoPath),
            r => r.Body.Contains("556696349186", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Issue3649_BatchTwo_PerMarketLeveragesRemainSeparateFromDefault()
    {
        await using var rig = new Rig(leverage: 2);
        rig.Server.Handler = request => StubResponse.Json(request.Path == HyperliquidVenue.ExchangePath
            ? HyperliquidPayloads.ExchangeOrderAccepted
            : request.Body.Contains("clearinghouseState", StringComparison.Ordinal)
                ? """
                  {"marginSummary":{"accountValue":"2000","totalMarginUsed":"100"},"assetPositions":[
                  {"position":{"coin":"BTC","leverage":{"value":5},"szi":"1"}},
                  {"position":{"coin":"SOL","leverage":{"value":3},"szi":"2"}}]}
                  """
                : HyperliquidPayloads.Meta);
        await rig.ConnectAsync();
        var state = await rig.Sink.NextAccountStateAsync();
        Assert.Equal(2m, state.DefaultLeverage);
        Assert.NotNull(state.Leverages);
        Assert.Equal(5m, state.Leverages[rig.Btc.Id]);
        Assert.Equal(3m, state.Leverages[rig.Sol.Id]);
    }

    [Fact]
    public async Task Issue4067_BatchTwo_AllOrdersIncludeClosedHistoryExactlyOnce()
    {
        await using var rig = await new Rig().ConnectAsync();
        rig.Server.Handler = req => StubResponse.Json(req.Body.Contains("historicalOrders", StringComparison.Ordinal)
            ? JsonSerializer.Serialize(new[] { new { order = RecoveryRow("Limit", 2), status = "canceled" },
                new { order = RecoveryRow("Limit", 1), status = "open" } })
            : JsonSerializer.Serialize(new[] { RecoveryRow("Limit", 1) }));
        var open = await rig.Client.GenerateOrderStatusReportsAsync(null, null, null, true, default);
        Assert.Equal(OrderStatus.Accepted, Assert.Single(open).OrderStatus);
        var all = await rig.Client.GenerateOrderStatusReportsAsync(null, null, null, false, default);
        Assert.Equal(2, all.Count);
        Assert.Contains(all, r => r.OrderStatus == OrderStatus.Canceled && r.VenueOrderId.Value == "2");
    }

    [Fact]
    public async Task Issue4669_BatchTwo_NonnumericIdCancelsByClientId()
    {
        await using var rig = await new Rig().ConnectAsync();
        var order = rig.Track(Pending(rig));
        await rig.Client.CancelOrderAsync(new CancelOrder(order.ModuleHostId, order.StrategyId, rig.Btc.Id,
            order.ClientOrderId, new VenueOrderId("missing"), null, Guid.NewGuid(), TestTradingRuntime.Now), default);
        Assert.DoesNotContain(rig.Sink.AllOrderEvents, e => e is OrderCancelRejected);
        var action = rig.LastAction();
        Assert.Equal("cancelByCloid", action.GetProperty("type").GetString());
        Assert.Equal(HyperliquidVenue.CloidFor(order.ClientOrderId), action.GetProperty("cancels")[0].GetProperty("cloid").GetString());
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"statuses\":[]}")]
    public async Task Issue4693_BatchTwo_MissingActionStatusCannotConfirmAmend(string data)
    {
        await using var rig = await new Rig().ConnectAsync();
        var order = Pending(rig);
        TrackedOrders.Accept(order, rig.Client.AccountId, "131");
        rig.Track(order);
        rig.Server.Handler = _ => StubResponse.Json("{\"status\":\"ok\",\"response\":{\"data\":" + data + "}}");
        await Amend(rig, order);
        Assert.DoesNotContain(rig.Sink.AllOrderEvents, e => e is OrderUpdated);
        Assert.IsType<OrderModifyRejected>(rig.Sink.AllOrderEvents.Last());
    }

    [Fact]
    public async Task Issue4974_BatchTwo_ZeroBookTouchRejectsBeforeSubmission()
    {
        await using var rig = await new Rig().ConnectAsync();
        rig.Server.Handler = _ => StubResponse.Json("""{"levels":[[{"px":"81"}],[{"px":"0"}]]}""");
        await rig.SubmitAsync(rig.Track(rig.Orders.Market(rig.Btc.Id, OrderSide.Buy, rig.Btc.MakeQuantity(1m))));
        Assert.Empty(rig.Actions());
        Assert.IsType<OrderRejected>(Assert.Single(rig.Sink.AllOrderEvents));
    }

    [Fact]
    public async Task Issue5397_BatchTwo_InvalidFillDoesNotReserveATradeKey()
    {
        await using var rig = await new Rig().ConnectAsync();
        var order = rig.Track(Pending(rig));
        string valid = Fill(order.ClientOrderId);
        await rig.Session.SendTextAsync(valid.Replace("0.31975", "0", StringComparison.Ordinal));
        await rig.Session.SendTextAsync(valid);
        await rig.Session.SendTextAsync(valid);
        await rig.Session.SendTextAsync(OrderUpdate(order.ClientOrderId));
        await rig.Sink.NextOrderEventAsync<OrderFilled>();
        await rig.Sink.NextOrderEventAsync<OrderAccepted>();
        Assert.Equal(0.31975m, Assert.Single(rig.Sink.AllOrderEvents.OfType<OrderFilled>()).LastQty.Value);
    }

    [Fact]
    public async Task Issue5397_BatchTwo_EpochIsNotAValidExecution()
    {
        await using var rig = await new Rig().ConnectAsync();
        rig.Server.Handler = _ => StubResponse.Json("""
            [{"coin":"BTC","px":"81000","sz":"1","time":0,"oid":13,"tid":7,"side":"B"}]
            """);
        Assert.Empty(await rig.Client.GenerateFillReportsAsync(null, null, null, null, default));
    }
}
