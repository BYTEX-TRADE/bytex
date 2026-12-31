using System.Text.Json;
using Bytex.Adapters.Bitget;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Adapters;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Model.Reports;
using Bytex.Core.Trading;

namespace Bytex.Adapters.Tests.Bitget;

public sealed partial class BitgetExecutionClientTests
{
    private static Task Change(Rig rig, Order order, CancellationToken token = default) =>
        rig.Client.ModifyOrderAsync(new ModifyOrder(order.ModuleHostId, _strategy, order.MarketKey,
            order.ClientOrderId, order.VenueOrderId, null, rig.At(90m), null, null, Guid.NewGuid(), TestTradingRuntime.Now), token);

    private static Task Withdraw(Rig rig, Order order, CancellationToken token = default) =>
        rig.Client.CancelOrderAsync(new CancelOrder(order.ModuleHostId, _strategy, order.MarketKey, order.ClientOrderId,
            order.VenueOrderId, null, Guid.NewGuid(), TestTradingRuntime.Now), token);

    [Fact]
    public async Task Issue3356_BatchTwo_SpotCancelRemainsPendingUntilTheTerminalPush()
    {
        await using var rig = await new Rig().ConnectAsync();
        var order = await WorkingOrder(rig);
        await Withdraw(rig, order);
        order.Apply(await rig.Sink.NextOrderEventAsync<OrderPendingCancel>());
        foreach (var state in new[] { "live", "new", "canceled" })
        {
            await rig.Session.SendTextAsync(OrderUpdate(order.ClientOrderId.Value, "1", state));
        }
        order.Apply(await rig.Sink.NextOrderEventAsync<OrderCanceled>());
        Assert.Equal(OrderStatus.Canceled, order.Status);
    }

    [Fact]
    public async Task Issue3454_BatchTwo_SecondReplacementRejectedWhileFirstRetainsItsMapping()
    {
        await using var rig = await new Rig().ConnectAsync();
        var order = await WorkingOrder(rig);
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Routes.On("POST", SpotCancelReplace, _ =>
        {
            entered.TrySetResult();
            if (!release.Wait(Wait.Timeout)) { throw new TimeoutException(); }
            return StubResponse.Json(BitgetPayloads.Envelope("""{"orderId":"2","success":"success"}"""));
        });
        var first = Change(rig, order);
        try
        {
            await entered.Task.WaitAsync(Wait.Timeout);
            await Change(rig, order);
        }
        finally
        {
            release.Set();
            await first;
        }
        Assert.Single(rig.Sink.AllOrderEvents.OfType<OrderModifyRejected>());
        Assert.Single(rig.Server.RequestsTo(SpotCancelReplace));
        await Withdraw(rig, order);
        using var request = rig.LastBody(SpotCancelOrder);
        Assert.Equal(order.ClientOrderId.Value + "-R", request.RootElement.GetProperty("clientOid").GetString());
    }

    private static string RowsForRecovery(string tradeScope = "M") =>
        BitgetPayloads.Envelope(JsonSerializer.Serialize(Enumerable.Range(1, 3).Select(i => new
        {
            symbol = "BTCUSDT", orderId = $"order{i}", tradeId = $"trade{i}", orderType = "limit", side = "buy",
            tradeScope = i == 1 ? tradeScope : "taker", size = "1", price = "100", status = "filled",
            cTime = (1700000000000L + i).ToString(System.Globalization.CultureInfo.InvariantCulture),
        })));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Issue3563_BatchTwo_ReportsRespectOriginalNanosecondBounds(bool orders)
    {
        await using var rig = await new Rig().ConnectAsync();
        rig.Routes.On("GET", "/api/v2/spot/trade/history-orders", RowsForRecovery())
            .On("GET", SpotOpenOrders, BitgetPayloads.Envelope("[]"))
            .On("GET", SpotFills, RowsForRecovery());
        var at = UnixNanos.FromMilliseconds(1700000000002L);
        if (orders)
        {
            var rows = await rig.Client.GenerateOrderStatusReportsAsync(rig.Instrument, at.AddNanos(-1), at.AddNanos(1), false, default);
            Assert.Equal("order2", Assert.Single(rows).VenueOrderId.Value);
        }
        else
        {
            var rows = await rig.Client.GenerateFillReportsAsync(rig.Instrument, null, at.AddNanos(-1), at.AddNanos(1), default);
            Assert.Equal("trade2", Assert.Single(rows).TradeId.Value);
        }
    }

    [Theory]
    [InlineData(BitgetProductType.Spot)]
    [InlineData(BitgetProductType.UsdtFutures)]
    public async Task Issue3750_BatchTwo_CurrentAndArchivedOrdersAreBothRecovered(BitgetProductType product)
    {
        await using var rig = await new Rig(product).ConnectAsync();
        bool spot = product == BitgetProductType.Spot;
        string Result(string status) => BitgetPayloads.Envelope(spot
            ? JsonSerializer.Serialize(new[] { new { orderId = status, status, symbol = "BTCUSDT", side = "buy", size = "1", price = "100" } })
            : JsonSerializer.Serialize(new { entrustedList = new[] { new { orderId = status, status, symbol = "BTCUSDT", side = "buy", size = "1", price = "100" } } }));
        rig.Routes.On("GET", spot ? SpotOpenOrders : "/api/v2/mix/order/orders-pending", Result("live"))
            .On("GET", spot ? "/api/v2/spot/trade/history-orders" : "/api/v2/mix/order/orders-history", Result("canceled"));
        var orders = await rig.Client.GenerateOrderStatusReportsAsync(rig.Instrument, null, null, false, default);
        Assert.Equal(new[] { "canceled", "live" }, orders.Select(o => o.VenueOrderId.Value).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Issue3862_BatchTwo_UnidentifiedOrderCannotBeRecoveredFromSymbolAlone()
    {
        await using var rig = await new Rig().ConnectAsync();
        const string path = "/api/v2/spot/trade/orderInfo";
        rig.Routes.On("GET", path, RowsForRecovery());
        Assert.Null(await rig.Client.GenerateOrderStatusReportAsync(rig.Instrument, null, null, default));
        Assert.Empty(rig.Server.RequestsTo(path));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Issue4113_BatchTwo_OnlyRepresentableFuturesChangesReachTheWire(bool trigger)
    {
        await using var rig = await new Rig(BitgetProductType.UsdtFutures).ConnectAsync();
        await rig.Client.ModifyOrderAsync(new ModifyOrder(rig.TradingRuntime.Services.ModuleHostId, _strategy, rig.Instrument,
            new ClientOrderId("order"), null, null, null, trigger ? rig.At(87m) : null, null, Guid.NewGuid(), TestTradingRuntime.Now), default);
        Assert.Empty(rig.Server.RequestsTo(FuturesModifyOrder));
        Assert.IsType<OrderModifyRejected>(Assert.Single(rig.Sink.AllOrderEvents));
    }

    [Fact]
    public async Task Issue4303_BatchTwo_CompactMakerCodeMatchesThePrivateStream()
    {
        await using var rig = await new Rig().ConnectAsync();
        rig.Routes.On("GET", SpotFills, RowsForRecovery());
        var fills = await rig.Client.GenerateFillReportsAsync(rig.Instrument, null, null, null, default);
        Assert.Equal(LiquiditySide.Maker, fills.Single(f => f.TradeId.Value == "trade1").LiquiditySide);
        Assert.Equal(LiquiditySide.Taker, fills.Single(f => f.TradeId.Value == "trade2").LiquiditySide);
    }

    [Fact]
    public async Task Issue4545_BatchTwo_OverlappingTradePagesRecoverEachFillExactlyOnce()
    {
        await using var rig = await new Rig().ConnectAsync();
        rig.Routes.On("GET", SpotFills, r =>
        {
            int[] ids = r.Query("idLessThan") is null ? Enumerable.Range(2, 100).Reverse().ToArray() : [2, 1];
            var rows = ids.Select(i => new { orderId = "o", tradeId = $"t{i}", symbol = "BTCUSDT", side = "buy", price = "101", size = "1", cTime = "1700000000000" });
            return StubResponse.Json(BitgetPayloads.Envelope(JsonSerializer.Serialize(rows)));
        });
        var fills = await rig.Client.GenerateFillReportsAsync(rig.Instrument, null, null, null, default);
        Assert.Equal(101, fills.Count);
        Assert.Equal(101, fills.Select(f => f.TradeId).Distinct().Count());
    }

    [Fact]
    public async Task Issue4457_BatchTwo_BalanceSnapshotReplacesAndUpdateRetains()
    {
        await using var rig = await new Rig().ConnectAsync();
        Assert.Equal("USDT", Assert.Single((await rig.Sink.NextAccountStateAsync()).Balances).Total.Currency.Code);
        await rig.Session.SendTextAsync("""
            {"action":"update","arg":{"channel":"account"},"data":[{"coin":"BTC","available":"1"}]}
            """);
        Assert.Equal(2, (await rig.Sink.NextAccountStateAsync()).Balances.Count);
        await rig.Session.SendTextAsync("""
            {"action":"snapshot","arg":{"channel":"account"},"data":[{"coin":"BTC","available":"2"}]}
            """);
        var state = await rig.Sink.NextAccountStateAsync();
        Assert.Equal("BTC", Assert.Single(state.Balances).Total.Currency.Code);
        Assert.Equal(2m, state.Balances[0].Total.Amount);
        rig.Routes.On("GET", SpotAssets, BitgetPayloads.Envelope("""[{"coin":"USDT","available":"340"}]"""));
        await OfflineVenue.Delegate<Func<CancellationToken, Task>>(rig.Client, "PublishAccountStateAsync")(default);
        var rest = Assert.Single((await rig.Sink.NextAccountStateAsync()).Balances);
        Assert.Equal(("USDT", 340m), (rest.Total.Currency.Code, rest.Total.Amount));
    }

    [Fact]
    public async Task Issue4713_BatchTwo_SixIsolatedMarketsExceedTenLeverageCalls()
    {
        await using var rig = new Rig(BitgetProductType.UsdtFutures, leverage: 3, marginMode: BitgetMarginMode.Isolated);
        for (int i = 0; i < 3; i++)
        {
            rig.TradingRuntime.TradingRuntime.Cache.AddInstrument(OtherPerpetual(i, Currencies.USDT));
        }
        await Assert.ThrowsAsync<InvalidOperationException>(rig.ConnectAsync);
        Assert.Empty(rig.Server.RequestsTo(BitgetVenue.LeveragePath));
    }

    [Fact]
    public async Task Issue4848_BatchTwo_SpotReductionCannotBecomeAnUnrestrictedSale()
    {
        await using var rig = await new Rig().ConnectAsync();
        await rig.SubmitAsync(rig.Orders.Market(rig.Instrument, OrderSide.Sell, rig.Qty(0.5m), reduceOnly: true));
        Assert.Empty(rig.Server.RequestsTo(SpotPlaceOrder));
        Assert.IsType<OrderRejected>(Assert.Single(rig.Sink.AllOrderEvents));
    }

    [Fact]
    public async Task Issue5121_BatchTwo_FailedReplacementCannotRedirectCancellation()
    {
        await using var rig = await new Rig().ConnectAsync();
        var order = await WorkingOrder(rig);
        rig.Routes.On("POST", SpotCancelReplace, BitgetPayloads.Envelope("""{"success":"fail","msg":"declined"}"""));
        await Change(rig, order);
        await Withdraw(rig, order);
        using var cancel = rig.LastBody(SpotCancelOrder);
        Assert.Single(rig.Sink.AllOrderEvents.OfType<OrderModifyRejected>());
        Assert.Equal("1", cancel.RootElement.GetProperty("orderId").GetString());
        Assert.False(cancel.RootElement.TryGetProperty("clientOid", out _));
    }

    [Fact]
    public async Task Issue3667_BatchTwo_AcknowledgedLeverageIsInTheDerivativeState()
    {
        await using var rig = new Rig(BitgetProductType.UsdtFutures, leverage: 5);
        rig.Routes.On("POST", BitgetVenue.LeveragePath, BitgetPayloads.Envelope("""{"crossMarginLeverage":"5"}"""));
        await rig.ConnectAsync();
        Assert.NotEmpty(rig.Server.RequestsTo(BitgetVenue.LeveragePath));
        Assert.Equal(5m, (await rig.Sink.NextAccountStateAsync()).DefaultLeverage);
    }

    [Fact]
    public async Task Issue3696_BatchTwo_UnconfirmedBitgetCancelCanBeRetriedAfterOpenRecovery()
    {
        await using var rig = await new Rig().ConnectAsync();
        var order = await WorkingOrder(rig);
        using var timeout = new CancellationTokenSource();
        int calls = 0;
        rig.Routes.On("POST", SpotCancelOrder, _ =>
        {
            if (++calls == 1) { timeout.Cancel(); }
            return StubResponse.Json(BitgetPayloads.Envelope("""{"orderId":"1"}"""));
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Withdraw(rig, order, timeout.Token));
        await ConfirmOpen(rig, order);
        foreach (var e in rig.Sink.AllOrderEvents.Skip(2)) { order.Apply(e); }
        Assert.Equal(OrderStatus.Accepted, order.Status);
        Assert.DoesNotContain(rig.Sink.AllOrderEvents, e => e is OrderCanceled);
        await Withdraw(rig, order);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Issue3754_BatchTwo_TimeoutDoesNotConfirmAnUnchangedSpotAmendment()
    {
        await using var rig = await new Rig().ConnectAsync();
        var order = await WorkingOrder(rig);
        using var timeout = new CancellationTokenSource();
        int calls = 0;
        rig.Routes.On("POST", SpotCancelReplace, _ =>
        {
            if (++calls == 1) { timeout.Cancel(); }
            return StubResponse.Json(BitgetPayloads.Envelope("""{"success":"success","orderId":"2"}"""));
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Change(rig, order, timeout.Token));
        await ConfirmOpen(rig, order);
        foreach (var e in rig.Sink.AllOrderEvents.Skip(2)) { order.Apply(e); }
        Assert.Equal(OrderStatus.Accepted, order.Status);
        Assert.Equal(100m, order.Price?.Value);
        await Change(rig, order);
        Assert.Equal(2, calls);
    }

    private static async Task ConfirmOpen(Rig rig, Order order)
    {
        rig.Routes.On("GET", "/api/v2/spot/trade/orderInfo", BitgetPayloads.Envelope("""
            [{"symbol":"BTCUSDT","orderId":"1","status":"live","size":"0.08","price":"100","side":"buy","orderType":"limit"}]
            """));
        var report = await rig.Client.GenerateOrderStatusReportAsync(rig.Instrument, order.ClientOrderId, order.VenueOrderId, default);
        Assert.NotNull(report);
        Assert.True(report.IsOpen);
        Assert.Equal(order.Price, report.Price);
    }
}
