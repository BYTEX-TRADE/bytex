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

// Why: none of this could be measured. Every private endpoint on this venue checks the key before anything else -
// sending only an ACCESS-KEY header turns the refusal from 40006 "Invalid ACCESS_KEY" into 40037 "Apikey does not
// exist", and nothing gets past that without a real key - so what a signed request looks like, and what the venue
// sends back, is the venue's published interface and not something this adapter has seen work.
//
// What CAN be held to is the request this client builds. These tests are that: the body of an order on each of the
// three families, which of them carries a product type and a margin coin, what a spot amend does that a derivative
// amend does not, and the two shapes the leverage takes because the venue holds it per SIDE in isolated margin. A
// wrong field name here would be refused by the venue with a message; a wrong SHAPE - a leverage set on one side
// only, a spot market buy sized in the wrong currency - would be accepted and be a different order from the one the
// strategy asked for, which is what these are here to prevent.
//
// The routes were confirmed to exist against the live venue: every path below answers 40006 without a key and a path
// that does not exist answers 40404 "Request URL NOT FOUND", so none of them is a guess.
public sealed partial class BitgetExecutionClientTests
{
    private const string Key = "bg-test-key";
    private const string Secret = "bg-test-secret";
    private const string Passphrase = "bg-test-passphrase";
    private const string Broker = "bytex-channel";

    private const string SpotPlaceOrder = "/api/v2/spot/trade/place-order";
    private const string SpotCancelOrder = "/api/v2/spot/trade/cancel-order";
    private const string SpotCancelReplace = "/api/v2/spot/trade/cancel-replace-order";
    private const string SpotCancelSymbol = "/api/v2/spot/trade/cancel-symbol-order";
    private const string SpotAssets = "/api/v2/spot/account/assets";
    private const string SpotFills = "/api/v2/spot/trade/fills";
    private const string SpotOpenOrders = "/api/v2/spot/trade/unfilled-orders";

    private const string FuturesPlaceOrder = "/api/v2/mix/order/place-order";
    private const string FuturesModifyOrder = "/api/v2/mix/order/modify-order";
    private const string FuturesCancelOrder = "/api/v2/mix/order/cancel-order";
    private const string FuturesBatchCancel = "/api/v2/mix/order/batch-cancel-orders";
    private const string FuturesAccounts = "/api/v2/mix/account/accounts";
    private const string FuturesPositions = "/api/v2/mix/position/all-position";
    private const string FuturesFills = "/api/v2/mix/order/fills";

    private static readonly StrategyId _strategy = new("Probe-001");

    [Theory]
    [InlineData(TimeInForce.Day)]
    [InlineData(TimeInForce.AtTheOpen)]
    [InlineData(TimeInForce.AtTheClose)]
    public async Task Unsupported_session_durations_are_rejected_before_submission(TimeInForce duration)
    {
        await using Rig rig = await new Rig().ConnectAsync();
        await rig.SubmitAsync(rig.Orders.Limit(rig.Instrument, OrderSide.Buy, rig.Qty(1m), rig.At(90m), timeInForce: duration));
        Assert.IsType<OrderRejected>(await rig.Sink.NextOrderEventAsync());
        Assert.Empty(rig.Server.RequestsTo(SpotPlaceOrder));
    }

    [Theory]
    [InlineData("filled", OrderStatus.Filled)]
    [InlineData("partially_filled", OrderStatus.PartiallyFilled)]
    [InlineData("cancelled", OrderStatus.Canceled)]
    public async Task Futures_detail_reads_state(string state, OrderStatus expected)
    {
        await using Rig rig = await new Rig(BitgetProductType.UsdtFutures).ConnectAsync();
        rig.Routes.On("GET", "/api/v2/mix/order/detail", BitgetPayloads.Envelope($$"""
            {"symbol":"BTCUSDT","orderId":"4","size":"2","orderType":"limit","state":"{{state}}"}
            """));
        var report = await rig.Client.GenerateOrderStatusReportAsync(rig.Instrument, null, new VenueOrderId("4"), CancellationToken.None);
        Assert.Equal(expected, report!.OrderStatus);
    }

    [Fact]
    public async Task Completed_spot_buy_uses_base_quantity()
    {
        await using Rig rig = await new Rig().ConnectAsync();
        rig.Routes.On("GET", "/api/v2/spot/trade/orderInfo", BitgetPayloads.Envelope("""
            [{"symbol":"BTCUSDT","orderId":"5","size":"63","orderType":"market","side":"buy","status":"filled","baseVolume":"0.003"}]
            """));
        var report = await rig.Client.GenerateOrderStatusReportAsync(rig.Instrument, null, new VenueOrderId("5"), CancellationToken.None);
        Assert.Equal(0.003m, report!.Quantity.Value);
        Assert.Equal(report.Quantity, report.FilledQuantity);
    }

    [Fact]
    public async Task Open_spot_order_separates_limit_and_average()
    {
        await using Rig rig = await new Rig().ConnectAsync();
        rig.Routes.On("GET", SpotOpenOrders, BitgetPayloads.Envelope("""
            [{"symbol":"BTCUSDT","orderId":"6","orderType":"limit","side":"buy","size":"1","status":"partially_filled",
              "priceAvg":"3000","basePrice":"2900","baseVolume":"0.1"}]
            """));
        var report = Assert.Single(await rig.Client.GenerateOrderStatusReportsAsync(null, null, null, true, CancellationToken.None));
        Assert.Equal(3000m, report.Price!.Value.Value);
        Assert.Equal(2900m, report.AvgPx);
    }

    private static StubResponse Page(RecordedRequest request, bool futures, bool fills)
    {
        string? cursor = request.Query("idLessThan");
        int count = cursor is null ? 100 : 3;
        var rows = Enumerable.Range(0, count).Select(i => new
        {
            orderId = fills ? "34" : (count - i + (cursor is null ? 3 : 0)).ToString(System.Globalization.CultureInfo.InvariantCulture),
            tradeId = (count - i + (cursor is null ? 3 : 0)).ToString(System.Globalization.CultureInfo.InvariantCulture),
            symbol = "BTCUSDT",
            orderType = "limit",
            status = "live",
            size = "1",
            price = "33",
            side = "buy",
            cTime = "1700000000000",
        }).ToArray();
        string payload = JsonSerializer.Serialize(rows);
        if (futures)
        {
            payload = "{\"" + (fills ? "fillList" : "entrustedList") + "\":" + payload + ",\"endId\":\"4\"}";
        }

        return StubResponse.Json(BitgetPayloads.Envelope(payload));
    }

    [Theory]
    [InlineData(BitgetProductType.UsdtFutures)]
    [InlineData(BitgetProductType.Spot)]
    public async Task Fills_page_by_trade_id_with_order_filter(BitgetProductType product)
    {
        await using Rig rig = await new Rig(product).ConnectAsync();
        bool futures = product == BitgetProductType.UsdtFutures;
        string path = futures ? FuturesFills : SpotFills;
        rig.Routes.On("GET", path, r => Page(r, futures, true));
        var fills = await rig.Client.GenerateFillReportsAsync(null, new VenueOrderId("34"), null, null, CancellationToken.None);
        Assert.Equal(103, fills.Count);
        var second = rig.Server.RequestsTo(path)[1];
        Assert.Equal("4", second.Query("idLessThan"));
        Assert.Equal("34", second.Query("orderId"));
    }

    [Theory]
    [InlineData(BitgetProductType.UsdtFutures, true)]
    [InlineData(BitgetProductType.Spot, true)]
    [InlineData(BitgetProductType.UsdtFutures, false)]
    [InlineData(BitgetProductType.Spot, false)]
    public async Task Order_pages_preserve_history_bounds_only(BitgetProductType product, bool open)
    {
        await using Rig rig = await new Rig(product).ConnectAsync();
        bool futures = product == BitgetProductType.UsdtFutures;
        string path = futures
            ? open ? "/api/v2/mix/order/orders-pending" : "/api/v2/mix/order/orders-history"
            : open ? SpotOpenOrders : "/api/v2/spot/trade/history-orders";
        rig.Routes.On("GET", path, r => Page(r, futures, false));
        if (!open)
        {
            rig.Routes.On("GET", futures ? "/api/v2/mix/order/orders-pending" : SpotOpenOrders, BitgetPayloads.Envelope("[]"));
        }
        var orders = await rig.Client.GenerateOrderStatusReportsAsync(rig.Instrument,
            UnixNanos.FromMilliseconds(1699999999999), UnixNanos.FromMilliseconds(1700000000001), open, CancellationToken.None);
        var requests = rig.Server.RequestsTo(path);
        Assert.All(requests, r =>
        {
            Assert.Equal(open ? null : "1699999999999", r.Query("startTime"));
            Assert.Equal(open ? null : "1700000000001", r.Query("endTime"));
            Assert.Equal("BTCUSDT", r.Query("symbol"));
        });
        Assert.Equal(103, orders.Count);
        Assert.Equal("4", requests[1].Query("idLessThan"));
    }

    private static async Task<LimitOrder> WorkingOrder(Rig rig)
    {
        var order = rig.Orders.Limit(rig.Instrument, OrderSide.Buy, rig.Qty(0.08m), rig.At(100m));
        await rig.SubmitAsync(order);
        order.Apply(await rig.Sink.NextOrderEventAsync<OrderSubmitted>());
        await rig.Session.SendTextAsync(OrderUpdate(order.ClientOrderId.Value, "1", "live"));
        order.Apply(await rig.Sink.NextOrderEventAsync<OrderAccepted>());
        rig.TradingRuntime.TradingRuntime.Cache.UpdateOrder(order);
        return order;
    }

    private static string OrderUpdate(string id, string venue, string status) => $$"""
        {"action":"update","arg":{"instType":"SPOT","channel":"orders","instId":"default"},
         "data":[{"instId":"BTCUSDT","orderId":"{{venue}}","clientOid":"{{id}}","price":"95","size":"0.09",
         "side":"buy","orderType":"limit","baseVolume":"0","status":"{{status}}","uTime":"1790358274900"}]}
        """;

    private static async Task Amend(Rig rig, Order order, Quantity? size, Price? price)
    {
        await rig.Client.ModifyOrderAsync(new ModifyOrder(rig.TradingRuntime.Services.ModuleHostId, _strategy,
            rig.Instrument, order.ClientOrderId, order.VenueOrderId, size, price, null, null, Guid.NewGuid(), TestTradingRuntime.Now), CancellationToken.None);
        order.Apply(await rig.Sink.NextOrderEventAsync<OrderPendingUpdate>());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Spot_replacement_supplies_both_fields(bool priceOnly)
    {
        await using Rig rig = await new Rig().ConnectAsync();
        var order = await WorkingOrder(rig);
        await Amend(rig, order, priceOnly ? null : rig.Qty(0.09m), priceOnly ? rig.At(95m) : null);
        using var request = rig.LastBody(SpotCancelReplace);
        Assert.Equal(priceOnly ? "0.080000" : "0.090000", request.RootElement.GetProperty("size").GetString());
        Assert.Equal(priceOnly ? "95.00" : "100.00", request.RootElement.GetProperty("price").GetString());
    }

    [Fact]
    public async Task Successive_spot_reprices_keep_a_valid_unique_id_and_route_the_final_cancel()
    {
        await using Rig rig = await new Rig().ConnectAsync();
        var original = new ClientOrderId("dc5f681a-e882-4d44-b4a4-990502a77707");
        var order = rig.Orders.Limit(rig.Instrument, OrderSide.Buy, rig.Qty(0.01m), rig.At(50000m),
            clientOrderId: original);
        TrackedOrders.Accept(order, rig.Client.AccountId, "121211212120");
        rig.TradingRuntime.TradingRuntime.Cache.AddOrder(order);
        var ids = new HashSet<string>(StringComparer.Ordinal) { original.Value };
        string current = original.Value;
        for (int i = 1; i <= 10; i++)
        {
            string venueId = (121211212120L + i).ToString(System.Globalization.CultureInfo.InvariantCulture);
            rig.Routes.On("POST", SpotCancelReplace, r =>
            {
                using var edit = JsonDocument.Parse(r.Body);
                var next = edit.RootElement.GetProperty("newClientOid").GetString();
                return StubResponse.Json(BitgetPayloads.Envelope(JsonSerializer.Serialize(new
                {
                    orderId = venueId, clientOid = next, success = "success",
                })));
            });
            await Amend(rig, order, null, rig.At(50000m - i));
            using var request = rig.LastBody(SpotCancelReplace);
            if (i > 1) { Assert.Equal(current, request.RootElement.GetProperty("clientOid").GetString()); }
            current = request.RootElement.GetProperty("newClientOid").GetString()!;
            Assert.InRange(current.Length, 1, 49);
            Assert.True(ids.Add(current));

            await rig.Session.SendTextAsync($$"""
                {"action":"update","arg":{"instType":"SPOT","channel":"orders","instId":"default"},
                 "data":[{"instId":"BTCUSDT","orderId":"{{venueId}}","clientOid":"{{current}}","price":"{{50000 - i}}",
                   "size":"0.01","side":"buy","orderType":"limit","status":"live","uTime":"{{1790358274900L + i * 1000}}"}]}
                """);
            var updated = await rig.Sink.NextOrderEventAsync<OrderUpdated>();
            Assert.Equal(original, updated.ClientOrderId);
            order.Apply(updated);
            rig.TradingRuntime.TradingRuntime.Cache.UpdateOrder(order);
        }

        const string info = "/api/v2/spot/trade/orderInfo";
        rig.Routes.On("GET", info, BitgetPayloads.Envelope($$"""
            [{"symbol":"BTCUSDT","orderId":"121211212130","clientOid":"{{current}}","price":"49990","size":"0.01",
              "side":"buy","orderType":"limit","status":"live","cTime":"1790358284900","uTime":"1790358284900"}]
            """));
        var report = await rig.Client.GenerateOrderStatusReportAsync(rig.Instrument, original, null, CancellationToken.None);
        Assert.Equal(current, Assert.Single(rig.Server.RequestsTo(info)).Query("clientOid"));
        Assert.Equal(original, report!.ClientOrderId);

        await rig.Client.CancelOrderAsync(new CancelOrder(order.ModuleHostId, _strategy, rig.Instrument,
            original, order.VenueOrderId, null, Guid.NewGuid(), TestTradingRuntime.Now), CancellationToken.None);
        using var cancel = rig.LastBody(SpotCancelOrder);
        Assert.Equal(current, cancel.RootElement.GetProperty("clientOid").GetString());
    }

    [Fact]
    public async Task Spot_replacement_ids_that_cannot_fit_are_refused_before_cancel_replace()
    {
        await using Rig rig = await new Rig().ConnectAsync();
        var order = rig.Orders.Limit(rig.Instrument, OrderSide.Buy, rig.Qty(0.01m), rig.At(50000m),
            clientOrderId: new ClientOrderId("maker-bid-01-dc5f681a-e882-4d44-b4a4-990502a77707"));
        TrackedOrders.Accept(order, rig.Client.AccountId, "121211212120");
        rig.TradingRuntime.TradingRuntime.Cache.AddOrder(order);

        await rig.Client.ModifyOrderAsync(new ModifyOrder(order.ModuleHostId, _strategy, rig.Instrument,
            order.ClientOrderId, order.VenueOrderId, null, rig.At(49999m), null, null, Guid.NewGuid(), TestTradingRuntime.Now),
            CancellationToken.None);

        Assert.Empty(rig.Server.RequestsTo(SpotCancelReplace));
        Assert.IsType<OrderModifyRejected>(Assert.Single(rig.Sink.AllOrderEvents));
    }

    [Fact]
    public async Task Cold_client_recovers_numbered_spot_alias_for_status_edit_and_cancel_without_capturing_native_id()
    {
        await using Rig rig = await new Rig().ConnectAsync();
        ClientOrderId original = new("O-RESTART");
        Order order = rig.Orders.Limit(rig.Instrument, OrderSide.Buy, rig.Qty(0.01m), rig.At(49900m),
            clientOrderId: original);
        TrackedOrders.Accept(order, rig.Client.AccountId, "121211212122");
        rig.TradingRuntime.TradingRuntime.Cache.AddOrder(order);

        // Native order whose literal ID matches a numbered alias pattern must not be captured.
        ClientOrderId nativeAlias = new("O-NATIVE-R2");
        Order nativeRoot = rig.Orders.Limit(rig.Instrument, OrderSide.Buy, rig.Qty(0.01m), rig.At(49800m),
            clientOrderId: new ClientOrderId("O-NATIVE"));
        Order nativeOrder = rig.Orders.Limit(rig.Instrument, OrderSide.Buy, rig.Qty(0.01m), rig.At(49850m),
            clientOrderId: nativeAlias);
        TrackedOrders.Accept(nativeRoot, rig.Client.AccountId, "121211212150");
        TrackedOrders.Accept(nativeOrder, rig.Client.AccountId, "121211212151");
        rig.TradingRuntime.TradingRuntime.Cache.AddOrder(nativeRoot);
        rig.TradingRuntime.TradingRuntime.Cache.AddOrder(nativeOrder);

        const string info = "/api/v2/spot/trade/orderInfo";
        rig.Routes.On("GET", info, r => r.Query("orderId") switch
        {
            "121211212122" => StubResponse.Json(BitgetPayloads.Envelope("""
                [{"symbol":"BTCUSDT","orderId":"121211212122","clientOid":"O-RESTART-R2","price":"49900","size":"0.01",
                  "side":"buy","orderType":"limit","status":"live","cTime":"1790358284900","uTime":"1790358284900"}]
                """)),
            "121211212151" => StubResponse.Json(BitgetPayloads.Envelope("""
                [{"symbol":"BTCUSDT","orderId":"121211212151","clientOid":"O-NATIVE-R2","price":"49850","size":"0.01",
                  "side":"buy","orderType":"limit","status":"live","cTime":"1790358284900","uTime":"1790358284900"}]
                """)),
            _ => StubResponse.Json(BitgetPayloads.Envelope("[]")),
        }).On("POST", SpotCancelReplace, r =>
        {
            using var edit = JsonDocument.Parse(r.Body);
            string next = edit.RootElement.GetProperty("newClientOid").GetString()!;
            return StubResponse.Json(BitgetPayloads.Envelope(JsonSerializer.Serialize(new
            {
                orderId = "121211212123", clientOid = next, success = "success",
            })));
        });

        // 1. Cold status read recovers O-RESTART-R2 -> O-RESTART and preserves native O-NATIVE-R2.
        OrderStatusReport? recovered = await rig.Client.GenerateOrderStatusReportAsync(
            rig.Instrument, original, order.VenueOrderId, CancellationToken.None);
        Assert.NotNull(recovered);
        Assert.Equal(original, recovered.ClientOrderId);

        OrderStatusReport? nativeReport = await rig.Client.GenerateOrderStatusReportAsync(
            rig.Instrument, nativeAlias, nativeOrder.VenueOrderId, CancellationToken.None);
        Assert.NotNull(nativeReport);
        Assert.Equal(nativeAlias, nativeReport.ClientOrderId);

        // 2. Another edit after restart sends clientOid=O-RESTART-R2 and advances to O-RESTART-R3.
        await Amend(rig, order, null, rig.At(49880m));
        using var amendBody = rig.LastBody(SpotCancelReplace);
        Assert.Equal("O-RESTART-R2", amendBody.RootElement.GetProperty("clientOid").GetString());
        Assert.Equal("O-RESTART-R3", amendBody.RootElement.GetProperty("newClientOid").GetString());

        await rig.Session.SendTextAsync("""
            {"action":"update","arg":{"instType":"SPOT","channel":"orders","instId":"default"},
             "data":[{"instId":"BTCUSDT","orderId":"121211212123","clientOid":"O-RESTART-R3","price":"49880",
               "size":"0.01","side":"buy","orderType":"limit","status":"live","uTime":"1790358285900"}]}
            """);
        OrderUpdated updated = await rig.Sink.NextOrderEventAsync<OrderUpdated>();
        Assert.Equal(original, updated.ClientOrderId);
        order.Apply(updated);

        // 3. Cancellation targets the recovered and advanced O-RESTART-R3 leg.
        await rig.Client.CancelOrderAsync(new CancelOrder(order.ModuleHostId, _strategy, rig.Instrument,
            original, order.VenueOrderId, null, Guid.NewGuid(), TestTradingRuntime.Now), CancellationToken.None);
        using var cancelBody = rig.LastBody(SpotCancelOrder);
        Assert.Equal("O-RESTART-R3", cancelBody.RootElement.GetProperty("clientOid").GetString());
    }

    [Fact]
    public async Task Spot_replacement_uses_current_id_for_status_and_cancel()
    {
        await using Rig rig = await new Rig().ConnectAsync();
        var order = await WorkingOrder(rig);
        await Amend(rig, order, rig.Qty(0.09m), rig.At(95m));
        const string path = "/api/v2/spot/trade/orderInfo";
        rig.Routes.On("GET", path, BitgetPayloads.Envelope("[]"));
        await rig.Client.GenerateOrderStatusReportAsync(rig.Instrument, order.ClientOrderId, null, CancellationToken.None);
        await rig.Client.CancelOrderAsync(new CancelOrder(rig.TradingRuntime.Services.ModuleHostId, _strategy, rig.Instrument,
            order.ClientOrderId, order.VenueOrderId, null, Guid.NewGuid(), TestTradingRuntime.Now), CancellationToken.None);
        string current = order.ClientOrderId.Value + "-R";
        using var cancel = rig.LastBody(SpotCancelOrder);
        Assert.Equal(current, cancel.RootElement.GetProperty("clientOid").GetString());
        Assert.Equal(current, Assert.Single(rig.Server.RequestsTo(path)).Query("clientOid"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Old_spot_cancel_cannot_close_a_replacement(bool originalFirst)
    {
        await using Rig rig = await new Rig().ConnectAsync();
        var order = await WorkingOrder(rig);
        await Amend(rig, order, rig.Qty(0.09m), rig.At(95m));
        string id = order.ClientOrderId.Value;
        if (originalFirst)
        {
            await rig.Session.SendTextAsync(OrderUpdate(id, "1", "cancelled"));
        }

        await rig.Session.SendTextAsync(OrderUpdate(id + "-R", "2", "live"));
        await rig.Session.SendTextAsync(OrderUpdate(id, "1", "cancelled"));
        await rig.Session.SendTextAsync(OrderUpdate(id + "-R", "2", "canceled"));
        var update = await rig.Sink.NextOrderEventAsync<OrderUpdated>();
        Assert.Equal(order.ClientOrderId, update.ClientOrderId);
        Assert.Equal("2", update.VenueOrderId!.Value.Value);
        Assert.Equal(0.09m, update.Quantity.Value);
        order.Apply(update);
        var canceled = await rig.Sink.NextOrderEventAsync<OrderCanceled>();
        Assert.Equal("2", canceled.VenueOrderId!.Value.Value);
    }

    [Theory]
    [InlineData("partially_filled")]
    [InlineData("new")]
    public async Task Derivative_amend_confirms_with_or_without_a_fill(string status)
    {
        await using Rig rig = await new Rig(BitgetProductType.UsdtFutures).ConnectAsync();
        var order = await WorkingOrder(rig);
        await Amend(rig, order, rig.Qty(0.09m), rig.At(95m));
        using var request = rig.LastBody(FuturesModifyOrder);
        Assert.Equal("USDT", request.RootElement.GetProperty("marginCoin").GetString());
        await rig.Session.SendTextAsync(OrderUpdate(order.ClientOrderId.Value, "1", status));
        var changed = await rig.Sink.NextOrderEventAsync<OrderUpdated>();
        order.Apply(changed);
        Assert.Equal(OrderStatus.Accepted, order.Status);
        Assert.Equal(95m, order.Price!.Value.Value);
        Assert.Equal(0.09m, order.Quantity.Value);
    }

    [Fact]
    public async Task Private_maker_fill_uses_execution_time()
    {
        await using Rig rig = await new Rig().ConnectAsync();
        var order = await WorkingOrder(rig);
        await rig.Session.SendTextAsync(Fill(order.ClientOrderId.Value, "tx", "0.01")
            .Replace("maker", "M", StringComparison.Ordinal)
            .Replace("\"uTime\"", "\"fillTime\":\"1790358274876\",\"uTime\"", StringComparison.Ordinal));
        var fill = await rig.Sink.NextOrderEventAsync<OrderFilled>();
        Assert.Equal(UnixNanos.FromMilliseconds(1_790_358_274_876), fill.EventTime);
        Assert.Equal(LiquiditySide.Maker, fill.LiquiditySide);
    }

    [Fact]
    public async Task Venue_identity_and_empty_increment_preserve_the_real_fill()
    {
        await using Rig rig = await new Rig().ConnectAsync();
        var order = await WorkingOrder(rig);
        await rig.Session.SendTextAsync(Fill(order.ClientOrderId.Value, "first", "0"));
        await rig.Session.SendTextAsync(Fill("", "first", "0.01"));
        await rig.Session.SendTextAsync(Fill(order.ClientOrderId.Value, "next", "0.02"));
        Assert.Equal("first", (await rig.Sink.NextOrderEventAsync<OrderFilled>()).TradeId.Value);
        Assert.Equal("next", (await rig.Sink.NextOrderEventAsync<OrderFilled>()).TradeId.Value);
    }

    private static Instrument OtherPerpetual(int index, Currency settlement)
    {
        string symbol = "ALT" + index.ToString(System.Globalization.CultureInfo.InvariantCulture) + settlement.Code;
        return new CryptoPerpetual(new InstrumentSpec
        {
            Id = MarketKey.Parse("bx-market:v2/BITGET/" + symbol + "-PERP"),
            RawSymbol = new Symbol(symbol),
            AssetClass = AssetClass.Crypto,
            InstrumentClass = InstrumentClass.Swap,
            QuoteCurrency = settlement,
            SettlementCurrency = settlement,
            BaseCurrency = Currencies.BTC,
            PricePrecision = 2,
            PriceIncrement = new Price(0.01m, 2),
            SizePrecision = 1,
            SizeIncrement = new Quantity(0.1m, 1),
        });
    }

    [Fact]
    public async Task Cached_foreign_family_cannot_receive_orders_or_leverage()
    {
        await using Rig rig = new(BitgetProductType.UsdtFutures, leverage: 2);
        var other = OtherPerpetual(7, Currency.FromCode("USDC", 8));
        rig.TradingRuntime.TradingRuntime.Cache.AddInstrument(other);
        await rig.ConnectAsync();
        Assert.DoesNotContain(rig.Server.RequestsTo(BitgetVenue.LeveragePath), r => r.Body.Contains("USDC", StringComparison.Ordinal));
        await rig.SubmitAsync(rig.Orders.Limit(other.Id, OrderSide.Buy, other.MakeQuantity(1), other.MakePrice(10)));
        Assert.IsType<OrderRejected>(await rig.Sink.NextOrderEventAsync());
        Assert.Empty(rig.Server.RequestsTo(FuturesPlaceOrder));
    }

    [Fact]
    public async Task Excessive_leverage_fanout_uses_invariant_decimal_text()
    {
        using var culture = new CommaDecimalCulture();
        await using Rig rig = new(BitgetProductType.UsdtFutures, leverage: 2.5m);
        for (int i = 0; i <= BitgetVenue.RequestsPerWindow; i++)
        {
            rig.TradingRuntime.TradingRuntime.Cache.AddInstrument(OtherPerpetual(i, Currencies.USDT));
        }

        var error = await Assert.ThrowsAsync<InvalidOperationException>(rig.ConnectAsync);
        Assert.Contains("2.5", error.Message, StringComparison.Ordinal);
        Assert.Empty(rig.Server.RequestsTo(BitgetVenue.LeveragePath));
    }

    private sealed class Rig : IAsyncDisposable
    {
        private WsSession? _session;

        public Rig(
            BitgetProductType type = BitgetProductType.Spot,
            decimal? leverage = null,
            BitgetMarginMode marginMode = BitgetMarginMode.Crossed,
            string? brokerId = null)
        {
            Routes = new Routes()
                .On("GET", BitgetInstrumentProvider.SpotSymbolsPath, BitgetPayloads.SpotSymbols)
                .On("GET", BitgetInstrumentProvider.ContractsPath, BitgetPayloads.UsdtContracts)
                .On("GET", BitgetInstrumentProvider.PositionTiersPath, r => StubResponse.Json(r.Query("symbol") == "BTCUSDT"
                    ? BitgetPayloads.BtcUsdtPositionTiers
                    : BitgetPayloads.Error("40034", "Parameter does not exist")))
                .On("GET", SpotAssets, BitgetPayloads.Envelope("""
                    [{"coin":"USDT","available":"1000","frozen":"10","locked":"0","limitAvailable":"0","uTime":"1790358274804"}]
                    """))
                .On("GET", FuturesAccounts, BitgetPayloads.Envelope("""
                    [{"marginCoin":"USDT","available":"900","frozen":"0","locked":"0","accountEquity":"1000","usdtEquity":"1000","unrealizedPL":"0"}]
                    """))
                .On("POST", SpotPlaceOrder, BitgetPayloads.Envelope("""{"orderId":"1","clientOid":"c-1"}"""))
                .On("POST", SpotCancelOrder, BitgetPayloads.Envelope("""{"orderId":"1","clientOid":"c-1"}"""))
                .On("POST", SpotCancelReplace, BitgetPayloads.Envelope("""{"orderId":"2","clientOid":"c-1-R","success":"success"}"""))
                .On("POST", SpotCancelSymbol, BitgetPayloads.Envelope("""{"symbol":"BTCUSDT"}"""))
                .On("POST", FuturesPlaceOrder, BitgetPayloads.Envelope("""{"orderId":"1","clientOid":"c-1"}"""))
                .On("POST", FuturesModifyOrder, BitgetPayloads.Envelope("""{"orderId":"1","clientOid":"c-1"}"""))
                .On("POST", FuturesCancelOrder, BitgetPayloads.Envelope("""{"orderId":"1","clientOid":"c-1"}"""))
                .On("POST", FuturesBatchCancel, BitgetPayloads.Envelope("""{"successList":[],"failureList":[]}"""))
                .On("POST", BitgetVenue.LeveragePath, BitgetPayloads.Envelope("""{"symbol":"BTCUSDT","marginCoin":"USDT","longLeverage":"3","shortLeverage":"3","crossMarginLeverage":"3","marginMode":"crossed"}"""));

            Server = new LoopbackServer(r => Routes.Handle(r));
            TradingRuntime = new TestTradingRuntime();
            Client = new BitgetExecutionClient(new ClientId("BITGET"), new BitgetExecutionClientConfig
            {
                ProductType = type,
                MarginMode = marginMode,
                Leverage = leverage,
                BrokerId = brokerId,
                ApiKey = Key,
                ApiSecret = Secret,
                ApiPassphrase = Passphrase,
                BaseUrlHttp = Server.HttpBase,
                BaseUrlWs = Server.WsBase,
                InstrumentProvider = new InstrumentProviderConfig { LoadAll = true },
            }, TradingRuntime.Services);

            Client.AttachSink(Sink);
            Instrument = type == BitgetProductType.Spot
                ? MarketKey.Parse("bx-market:v2/BITGET/BTCUSDT")
                : MarketKey.Parse("bx-market:v2/BITGET/BTCUSDT-PERP");
        }

        public Routes Routes { get; }

        public LoopbackServer Server { get; }

        public TestTradingRuntime TradingRuntime { get; }

        public BitgetExecutionClient Client { get; }

        public RecordingExecutionSink Sink { get; } = new();

        public MarketKey Instrument { get; }

        public OrderFactory Orders { get; private set; } = null!;

        public WsSession Session => _session ?? throw new InvalidOperationException("not connected");

        public async Task<Rig> ConnectAsync()
        {
            await Client.ConnectAsync(CancellationToken.None).WaitAsync(Wait.Timeout);
            _session = await Server.NextSessionAsync();
            Orders = new OrderFactory(TradingRuntime.Services.ModuleHostId, _strategy, TradingRuntime.Clock);
            return this;
        }

        public Instrument Definition => Client.Instruments.Find(Instrument)!;

        public Quantity Qty(decimal value) => Definition.MakeQuantity(value);

        public Price At(decimal value) => Definition.MakePrice(value);

        public async Task SubmitAsync(Order order)
        {
            TradingRuntime.TradingRuntime.Cache.AddOrder(order);
            await Client.SubmitOrderAsync(
                new SubmitOrder(TradingRuntime.Services.ModuleHostId, _strategy, order, null, null, null, Guid.NewGuid(), TestTradingRuntime.Now),
                CancellationToken.None).WaitAsync(Wait.Timeout);
        }

        public JsonDocument LastBody(string path) => JsonDocument.Parse(Server.RequestsTo(path).Last().Body);

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            TradingRuntime.Dispose();
            await Server.DisposeAsync();
        }
    }

    // ----- signing, which is the same on every request -----

    [Fact]
    public async Task Every_signed_request_carries_the_four_headers_the_venue_names()
    {
        // Only ACCESS-KEY could be confirmed against the live venue, by watching the refusal change when it was sent.
        // The other three and the string that is signed are the venue's published interface, so what this asserts is
        // that they are all present and that the passphrase travels as itself - this venue does not want it signed
        // with the secret the way KuCoin does.
        await using Rig rig = await new Rig().ConnectAsync();

        RecordedRequest signed = rig.Server.RequestsTo(SpotAssets).Last();

        Assert.Equal(Key, signed.Header("ACCESS-KEY"));
        Assert.Equal(Passphrase, signed.Header("ACCESS-PASSPHRASE"));
        Assert.NotNull(signed.Header("ACCESS-SIGN"));
        Assert.NotNull(signed.Header("ACCESS-TIMESTAMP"));

        // And the language its own error messages come back in, because those reach a person through a report.
        Assert.Equal("en-US", signed.Header("locale"));
    }

    [Fact]
    public void A_client_without_a_passphrase_fails_naming_the_variable_to_set()
    {
        // A Bitget key is three parts. Two of them plus a right key and secret is a configuration that looks complete
        // and cannot sign anything, so it is refused when the client is built rather than at the first request.
        using TestTradingRuntime tradingRuntime = new();

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => new BitgetExecutionClient(
            new ClientId("BITGET"),
            new BitgetExecutionClientConfig { ApiKey = Key, ApiSecret = Secret, BaseUrlHttp = "http://127.0.0.1:9" },
            tradingRuntime.Services));

        Assert.Contains(BitgetVenue.EnvApiPassphrase, refused.Message, StringComparison.Ordinal);
    }

    // ----- orders -----

    [Fact]
    public async Task A_spot_limit_order_carries_the_venues_own_words_and_nothing_a_derivative_needs()
    {
        await using Rig rig = await new Rig().ConnectAsync();
        LimitOrder order = rig.Orders.Limit(rig.Instrument, OrderSide.Buy, rig.Qty(0.01m), rig.At(50000m));

        await rig.SubmitAsync(order);

        using JsonDocument body = rig.LastBody(SpotPlaceOrder);
        Assert.Equal("BTCUSDT", body.RootElement.GetProperty("symbol").GetString());
        Assert.Equal("buy", body.RootElement.GetProperty("side").GetString());
        Assert.Equal("limit", body.RootElement.GetProperty("orderType").GetString());
        Assert.Equal("gtc", body.RootElement.GetProperty("force").GetString());
        Assert.Equal("0.010000", body.RootElement.GetProperty("size").GetString());
        Assert.Equal("50000.00", body.RootElement.GetProperty("price").GetString());
        Assert.Equal(order.ClientOrderId.Value, body.RootElement.GetProperty("clientOid").GetString());

        // Spot has no product type, no margin mode and no margin coin, and the spot endpoints refuse a parameter they
        // do not know rather than ignoring it.
        Assert.False(body.RootElement.TryGetProperty("productType", out _));
        Assert.False(body.RootElement.TryGetProperty("marginMode", out _));
        Assert.False(body.RootElement.TryGetProperty("marginCoin", out _));

        Assert.IsType<OrderSubmitted>(await rig.Sink.NextOrderEventAsync());
    }

    [Fact]
    public async Task A_derivative_order_carries_the_product_type_the_margin_mode_and_the_margin_coin()
    {
        // All three are required by the endpoint. The margin coin is the contract's own settlement currency, which
        // the venue publishes as a list on the contract rather than as a field.
        await using Rig rig = await new Rig(BitgetProductType.UsdtFutures).ConnectAsync();
        LimitOrder order = rig.Orders.Limit(rig.Instrument, OrderSide.Sell, rig.Qty(0.01m), rig.At(50000m));

        await rig.SubmitAsync(order);

        using JsonDocument body = rig.LastBody(FuturesPlaceOrder);
        Assert.Equal("USDT-FUTURES", body.RootElement.GetProperty("productType").GetString());
        Assert.Equal("crossed", body.RootElement.GetProperty("marginMode").GetString());
        Assert.Equal("USDT", body.RootElement.GetProperty("marginCoin").GetString());
        Assert.Equal("sell", body.RootElement.GetProperty("side").GetString());
    }

    [Fact]
    public async Task An_isolated_order_says_so_because_the_venue_takes_the_mode_per_order()
    {
        await using Rig rig = await new Rig(BitgetProductType.UsdtFutures, marginMode: BitgetMarginMode.Isolated).ConnectAsync();

        await rig.SubmitAsync(rig.Orders.Limit(rig.Instrument, OrderSide.Buy, rig.Qty(0.01m), rig.At(50000m)));

        using JsonDocument body = rig.LastBody(FuturesPlaceOrder);
        Assert.Equal("isolated", body.RootElement.GetProperty("marginMode").GetString());
    }

    [Fact]
    public async Task A_reduce_only_order_says_so_only_where_the_venue_has_positions()
    {
        await using Rig rig = await new Rig(BitgetProductType.UsdtFutures).ConnectAsync();
        MarketOrder order = rig.Orders.Market(rig.Instrument, OrderSide.Sell, rig.Qty(0.01m), reduceOnly: true);

        await rig.SubmitAsync(order);

        using JsonDocument body = rig.LastBody(FuturesPlaceOrder);
        Assert.Equal("YES", body.RootElement.GetProperty("reduceOnly").GetString());
    }

    [Theory]
    [InlineData(TimeInForce.Gtc, false, "gtc")]
    [InlineData(TimeInForce.Ioc, false, "ioc")]
    [InlineData(TimeInForce.Fok, false, "fok")]
    [InlineData(TimeInForce.Gtc, true, "post_only")]
    public async Task Post_only_is_one_of_the_venues_time_in_force_values_rather_than_a_flag_beside_them(TimeInForce tif, bool postOnly, string expected)
    {
        await using Rig rig = await new Rig().ConnectAsync();
        LimitOrder order = rig.Orders.Limit(rig.Instrument, OrderSide.Buy, rig.Qty(0.01m), rig.At(50000m), timeInForce: tif, postOnly: postOnly);

        await rig.SubmitAsync(order);

        using JsonDocument body = rig.LastBody(SpotPlaceOrder);
        Assert.Equal(expected, body.RootElement.GetProperty("force").GetString());
    }

    [Fact]
    public async Task A_spot_market_buy_is_refused_unless_it_carries_a_quote_quantity()
    {
        // The venue sizes a spot market BUY in the QUOTE currency - the same shape Binance has - and offers no field
        // that would take a base amount instead. Converting one would need a price this client does not have and
        // would fill a different size than was asked for, so it is refused and named.
        await using Rig rig = await new Rig().ConnectAsync();

        await rig.SubmitAsync(rig.Orders.Market(rig.Instrument, OrderSide.Buy, rig.Qty(0.01m)));

        OrderRejected rejected = Assert.IsType<OrderRejected>(await rig.Sink.NextOrderEventAsync());
        Assert.Contains("quote quantity", rejected.Reason, StringComparison.Ordinal);
        Assert.Empty(rig.Server.RequestsTo(SpotPlaceOrder));
    }

    [Fact]
    public async Task A_spot_market_sell_is_sized_in_base_currency_as_everywhere_else()
    {
        await using Rig rig = await new Rig().ConnectAsync();

        await rig.SubmitAsync(rig.Orders.Market(rig.Instrument, OrderSide.Sell, rig.Qty(0.01m)));

        using JsonDocument body = rig.LastBody(SpotPlaceOrder);
        Assert.Equal("market", body.RootElement.GetProperty("orderType").GetString());
        Assert.Equal("0.010000", body.RootElement.GetProperty("size").GetString());
    }

    [Fact]
    public async Task A_quote_quantity_is_refused_where_the_venue_would_ignore_it()
    {
        // A quote quantity means something on exactly one order on this venue. Anywhere else the venue would read the
        // number as base currency and fill an order tens of thousands of times the intended size.
        await using Rig rig = await new Rig(BitgetProductType.UsdtFutures).ConnectAsync();

        await rig.SubmitAsync(rig.Orders.Market(rig.Instrument, OrderSide.Buy, rig.Qty(100m), quoteQuantity: true));

        OrderRejected rejected = Assert.IsType<OrderRejected>(await rig.Sink.NextOrderEventAsync());
        Assert.Contains("quote quantity", rejected.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_trigger_order_is_refused_and_says_what_this_client_does_send()
    {
        // The venue takes a trigger order through a separate family of endpoints - its plan orders - with their own
        // cancel, their own amend and their own stream channel. None of that could be checked against a real account,
        // and a stop that is placed and cannot be cancelled is worse than one that was never accepted.
        await using Rig rig = await new Rig(BitgetProductType.UsdtFutures).ConnectAsync();

        await rig.SubmitAsync(rig.Orders.StopMarket(rig.Instrument, OrderSide.Sell, rig.Qty(0.01m), rig.At(45000m)));

        OrderRejected rejected = Assert.IsType<OrderRejected>(await rig.Sink.NextOrderEventAsync());
        Assert.Contains("market and limit orders", rejected.Reason, StringComparison.Ordinal);
        Assert.Empty(rig.Server.RequestsTo(FuturesPlaceOrder));
    }

    [Fact]
    public async Task An_instrument_this_client_does_not_hold_is_refused_before_anything_is_sent()
    {
        await using Rig rig = await new Rig().ConnectAsync();
        Instrument other = rig.Definition;
        MarketOrder order = rig.Orders.Market(MarketKey.Parse("bx-market:v2/BITGET/NOTACOINUSDT"), OrderSide.Sell, other.MakeQuantity(1m));

        await rig.SubmitAsync(order);

        OrderRejected rejected = Assert.IsType<OrderRejected>(await rig.Sink.NextOrderEventAsync());
        Assert.Contains("unknown to the Bitget", rejected.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_refusal_from_the_venue_becomes_the_rejection_a_strategy_reads()
    {
        await using Rig rig = await new Rig().ConnectAsync();
        rig.Routes.On("POST", SpotPlaceOrder, _ => new StubResponse(400, BitgetPayloads.Error("43012", "Insufficient balance")));

        await rig.SubmitAsync(rig.Orders.Limit(rig.Instrument, OrderSide.Buy, rig.Qty(0.01m), rig.At(50000m)));

        Assert.IsType<OrderSubmitted>(await rig.Sink.NextOrderEventAsync());
        OrderRejected rejected = Assert.IsType<OrderRejected>(await rig.Sink.NextOrderEventAsync());

        // The venue's own words, because the venue is the only thing that knows why.
        Assert.Equal("Insufficient balance", rejected.Reason);
    }

    // ----- amending, which the two markets do differently -----

    [Fact]
    public async Task A_derivative_order_is_amended_in_place()
    {
        await using Rig rig = await new Rig(BitgetProductType.UsdtFutures).ConnectAsync();
        LimitOrder order = rig.Orders.Limit(rig.Instrument, OrderSide.Buy, rig.Qty(0.01m), rig.At(50000m));
        await rig.SubmitAsync(order);
        Assert.IsType<OrderSubmitted>(await rig.Sink.NextOrderEventAsync());

        await rig.Client.ModifyOrderAsync(
            new ModifyOrder(rig.TradingRuntime.Services.ModuleHostId, _strategy, rig.Instrument, order.ClientOrderId, null, rig.Qty(0.02m), rig.At(49000m), null, null, Guid.NewGuid(), TestTradingRuntime.Now),
            CancellationToken.None).WaitAsync(Wait.Timeout);

        using JsonDocument body = rig.LastBody(FuturesModifyOrder);
        Assert.Equal("USDT-FUTURES", body.RootElement.GetProperty("productType").GetString());
        Assert.Equal("0.0200", body.RootElement.GetProperty("newSize").GetString());
        Assert.Equal("49000.0", body.RootElement.GetProperty("newPrice").GetString());

        // The order keeps its identity: the id it was placed under is the id it is amended under.
        Assert.Equal(order.ClientOrderId.Value, body.RootElement.GetProperty("clientOid").GetString());
        Assert.Equal(order.ClientOrderId.Value, body.RootElement.GetProperty("newClientOid").GetString());
    }

    [Fact]
    public async Task A_spot_order_is_amended_by_the_venues_own_cancel_and_replace()
    {
        // Spot has no amend. The venue's cancel-replace takes the cancellation and the replacement together, so there
        // is no window in which neither order exists - which is what a strategy resizing a protective order needs.
        await using Rig rig = await new Rig().ConnectAsync();
        LimitOrder order = rig.Orders.Limit(rig.Instrument, OrderSide.Buy, rig.Qty(0.01m), rig.At(50000m));
        await rig.SubmitAsync(order);
        Assert.IsType<OrderSubmitted>(await rig.Sink.NextOrderEventAsync());

        await rig.Client.ModifyOrderAsync(
            new ModifyOrder(rig.TradingRuntime.Services.ModuleHostId, _strategy, rig.Instrument, order.ClientOrderId, null, rig.Qty(0.02m), rig.At(49000m), null, null, Guid.NewGuid(), TestTradingRuntime.Now),
            CancellationToken.None).WaitAsync(Wait.Timeout);

        using JsonDocument body = rig.LastBody(SpotCancelReplace);
        Assert.Equal(order.ClientOrderId.Value, body.RootElement.GetProperty("clientOid").GetString());

        // The replacement is a new order at the venue and the venue refuses one that reuses the id being cancelled,
        // so the engine's id carries a marker and everything that later names the order translates it back.
        Assert.Equal(order.ClientOrderId.Value + BitgetExecutionClient.ReplacementSuffix, body.RootElement.GetProperty("newClientOid").GetString());
        Assert.Equal("0.020000", body.RootElement.GetProperty("size").GetString());
        Assert.Equal("49000.00", body.RootElement.GetProperty("price").GetString());
    }

    [Fact]
    public async Task An_amend_the_venue_refuses_is_reported_as_a_modify_rejection()
    {
        await using Rig rig = await new Rig(BitgetProductType.UsdtFutures).ConnectAsync();
        rig.Routes.On("POST", FuturesModifyOrder, _ => new StubResponse(400, BitgetPayloads.Error("43025", "Plan order does not exist")));
        LimitOrder order = rig.Orders.Limit(rig.Instrument, OrderSide.Buy, rig.Qty(0.01m), rig.At(50000m));
        await rig.SubmitAsync(order);
        Assert.IsType<OrderSubmitted>(await rig.Sink.NextOrderEventAsync());

        await rig.Client.ModifyOrderAsync(
            new ModifyOrder(rig.TradingRuntime.Services.ModuleHostId, _strategy, rig.Instrument, order.ClientOrderId, null, rig.Qty(0.02m), null, null, null, Guid.NewGuid(), TestTradingRuntime.Now),
            CancellationToken.None).WaitAsync(Wait.Timeout);

        Assert.IsType<OrderPendingUpdate>(await rig.Sink.NextOrderEventAsync());
        OrderModifyRejected rejected = Assert.IsType<OrderModifyRejected>(await rig.Sink.NextOrderEventAsync());
        Assert.Equal("Plan order does not exist", rejected.Reason);
    }

    // ----- cancelling -----

    [Fact]
    public async Task A_cancel_names_the_order_by_the_id_the_engine_gave_it()
    {
        await using Rig rig = await new Rig().ConnectAsync();
        LimitOrder order = rig.Orders.Limit(rig.Instrument, OrderSide.Buy, rig.Qty(0.01m), rig.At(50000m));
        await rig.SubmitAsync(order);
        Assert.IsType<OrderSubmitted>(await rig.Sink.NextOrderEventAsync());

        await rig.Client.CancelOrderAsync(
            new CancelOrder(rig.TradingRuntime.Services.ModuleHostId, _strategy, rig.Instrument, order.ClientOrderId, null, null, Guid.NewGuid(), TestTradingRuntime.Now),
            CancellationToken.None).WaitAsync(Wait.Timeout);

        using JsonDocument body = rig.LastBody(SpotCancelOrder);
        Assert.Equal(order.ClientOrderId.Value, body.RootElement.GetProperty("clientOid").GetString());
        Assert.Equal("BTCUSDT", body.RootElement.GetProperty("symbol").GetString());
        Assert.IsType<OrderPendingCancel>(await rig.Sink.NextOrderEventAsync());
    }

    [Fact]
    public async Task A_derivative_cancel_carries_the_product_type_and_the_margin_coin()
    {
        await using Rig rig = await new Rig(BitgetProductType.UsdtFutures).ConnectAsync();

        await rig.Client.CancelOrderAsync(
            new CancelOrder(rig.TradingRuntime.Services.ModuleHostId, _strategy, rig.Instrument, new ClientOrderId("O-1"), null, null, Guid.NewGuid(), TestTradingRuntime.Now),
            CancellationToken.None).WaitAsync(Wait.Timeout);

        using JsonDocument body = rig.LastBody(FuturesCancelOrder);
        Assert.Equal("USDT-FUTURES", body.RootElement.GetProperty("productType").GetString());
        Assert.Equal("USDT", body.RootElement.GetProperty("marginCoin").GetString());
    }

    [Fact]
    public async Task An_empty_strategy_does_not_cancel_Bitget_spot_or_futures_orders()
    {
        await using Rig spot = await new Rig().ConnectAsync();
        await spot.Client.CancelAllOrdersAsync(
            new CancelAllOrders(spot.TradingRuntime.Services.ModuleHostId, _strategy, spot.Instrument, null, null, Guid.NewGuid(), TestTradingRuntime.Now),
            CancellationToken.None).WaitAsync(Wait.Timeout);

        Assert.Empty(spot.Server.RequestsTo(SpotCancelSymbol));

        await using Rig futures = await new Rig(BitgetProductType.UsdtFutures).ConnectAsync();
        await futures.Client.CancelAllOrdersAsync(
            new CancelAllOrders(futures.TradingRuntime.Services.ModuleHostId, _strategy, futures.Instrument, null, null, Guid.NewGuid(), TestTradingRuntime.Now),
            CancellationToken.None).WaitAsync(Wait.Timeout);

        Assert.Empty(futures.Server.RequestsTo("/api/v2/mix/order/cancel-all-orders"));
        Assert.Empty(futures.Server.RequestsTo(FuturesBatchCancel));
    }

    // ----- leverage, which this venue holds per side -----

    [Fact]
    public async Task Nothing_is_set_when_no_leverage_is_configured()
    {
        // Null is what every configuration written before the field existed means, and it has to keep meaning it: a
        // field nobody set must not start changing accounts.
        await using Rig rig = await new Rig(BitgetProductType.UsdtFutures).ConnectAsync();

        Assert.Empty(rig.Server.RequestsTo(BitgetVenue.LeveragePath));
    }

    [Fact]
    public async Task Crossed_margin_takes_one_figure_for_a_contract_and_no_side()
    {
        // Crossed margin holds one leverage per contract, so the side is left out - and that is the mode in which the
        // single figure this configuration carries means exactly one thing.
        await using Rig rig = await new Rig(BitgetProductType.UsdtFutures, leverage: 3).ConnectAsync();

        List<RecordedRequest> set = [.. rig.Server.RequestsTo(BitgetVenue.LeveragePath)];
        Assert.Equal(3, set.Count);

        foreach (RecordedRequest request in set)
        {
            using JsonDocument body = JsonDocument.Parse(request.Body);
            Assert.Equal("3", body.RootElement.GetProperty("leverage").GetString());
            Assert.Equal("USDT-FUTURES", body.RootElement.GetProperty("productType").GetString());
            Assert.Equal("USDT", body.RootElement.GetProperty("marginCoin").GetString());
            Assert.False(body.RootElement.TryGetProperty("holdSide", out _));
        }
    }

    [Fact]
    public async Task Isolated_margin_is_set_on_both_sides_because_it_holds_one_figure_per_side()
    {
        // The venue's set-leverage takes a holdSide, and isolated margin holds a figure per side. The engine's
        // configuration carries ONE figure, so both sides are set to it - which means asymmetric leverage cannot be
        // expressed here at all, and saying so is better than a second field nothing else in the engine has.
        await using Rig rig = await new Rig(BitgetProductType.UsdtFutures, leverage: 5, marginMode: BitgetMarginMode.Isolated).ConnectAsync();

        List<RecordedRequest> set = [.. rig.Server.RequestsTo(BitgetVenue.LeveragePath)];
        Assert.Equal(6, set.Count);

        string[] sides = [.. set.Select(r => JsonDocument.Parse(r.Body).RootElement.GetProperty("holdSide").GetString()!)];
        Assert.Equal(3, sides.Count(s => s == "long"));
        Assert.Equal(3, sides.Count(s => s == "short"));
    }

    [Fact]
    public async Task Spot_has_no_leverage_to_set()
    {
        await using Rig rig = await new Rig(leverage: 3).ConnectAsync();

        Assert.Empty(rig.Server.RequestsTo(BitgetVenue.LeveragePath));
    }

    [Fact]
    public async Task A_fractional_leverage_is_sent_as_written()
    {
        // A strategy document carries leverage as a decimal, so 2.5 is reachable. The venue is entitled to accept or
        // refuse it and says so for itself; what must not happen is the number being rounded on the way here, because
        // that silently changes the size of every position from the one that was backtested.
        await using Rig rig = await new Rig(BitgetProductType.UsdtFutures, leverage: 2.5m).ConnectAsync();

        using JsonDocument body = JsonDocument.Parse(rig.Server.RequestsTo(BitgetVenue.LeveragePath)[0].Body);
        Assert.Equal("2.5", body.RootElement.GetProperty("leverage").GetString());
    }

    [Fact]
    public async Task A_venue_refusing_the_leverage_does_not_stop_the_node()
    {
        // Usually the venue saying the account is not entitled to the figure asked for, which a node cannot fix.
        //
        // WITHIN the ceiling this venue publishes on the contract, on purpose: a figure above that is refused before
        // anything is sent, since the venue has already said it will not grant it. This case is the venue refusing a
        // figure it publishes as available, for reasons only it knows.
        await using Rig rig = new(BitgetProductType.UsdtFutures, leverage: 20);
        rig.Routes.On("POST", BitgetVenue.LeveragePath, _ => new StubResponse(400, BitgetPayloads.Error("40808", "Parameter verification exception leverage")));

        await rig.ConnectAsync();

        Assert.True(rig.Client.IsConnected, "a refused leverage must not stop the node from starting");
        Assert.NotEmpty(rig.Server.RequestsTo(BitgetVenue.LeveragePath));
    }

    // ----- the broker id -----

    [Fact]
    public async Task A_broker_id_travels_in_a_header_and_leaves_the_order_alone()
    {
        await using Rig rig = await new Rig(brokerId: Broker).ConnectAsync();
        LimitOrder order = rig.Orders.Limit(rig.Instrument, OrderSide.Buy, rig.Qty(0.01m), rig.At(50000m));

        await rig.SubmitAsync(order);

        RecordedRequest sent = rig.Server.RequestsTo(SpotPlaceOrder).Last();
        Assert.Equal(Broker, sent.Header(BitgetVenue.BrokerIdHeader));

        // Nowhere in the order, so nothing about the order's identity changed - which is why this venue's mechanism
        // needs no reconciliation test where a prefix on the client order id would.
        Assert.DoesNotContain(Broker, sent.Body, StringComparison.Ordinal);

        using JsonDocument body = JsonDocument.Parse(sent.Body);
        Assert.Equal(order.ClientOrderId.Value, body.RootElement.GetProperty("clientOid").GetString());
    }

    [Fact]
    public async Task No_such_header_is_sent_when_no_broker_id_is_configured()
    {
        // Untagged must stay byte-for-byte what the venue received before the field existed, because almost nobody
        // will configure one.
        await using Rig rig = await new Rig().ConnectAsync();

        await rig.SubmitAsync(rig.Orders.Limit(rig.Instrument, OrderSide.Buy, rig.Qty(0.01m), rig.At(50000m)));

        Assert.Null(rig.Server.RequestsTo(SpotPlaceOrder).Last().Header(BitgetVenue.BrokerIdHeader));
    }

    // ----- the private stream -----

    [Fact]
    public async Task The_stream_is_logged_in_to_before_anything_is_subscribed()
    {
        // Measured: the private socket accepts a connection without credentials and refuses every subscription on it
        // with code 30004 "User not logged in". So the login goes first, and the channels are only asked for once the
        // venue has answered it.
        await using Rig rig = await new Rig().ConnectAsync();

        using JsonDocument login = JsonDocument.Parse(await rig.Session.ReceiveTextAsync());
        Assert.Equal("login", login.RootElement.GetProperty("op").GetString());

        JsonElement argument = login.RootElement.GetProperty("args")[0];
        Assert.Equal(Key, argument.GetProperty("apiKey").GetString());
        Assert.Equal(Passphrase, argument.GetProperty("passphrase").GetString());
        Assert.NotNull(argument.GetProperty("sign").GetString());

        // In SECONDS here, where every REST request signs a timestamp in milliseconds. The venue's own inconsistency.
        Assert.True(long.Parse(argument.GetProperty("timestamp").GetString()!, System.Globalization.CultureInfo.InvariantCulture) < 100_000_000_000L);
    }

    [Fact]
    public async Task The_channels_are_subscribed_once_the_login_is_answered()
    {
        await using Rig rig = await new Rig(BitgetProductType.UsdtFutures).ConnectAsync();
        await rig.Session.ReceiveTextAsync();

        await rig.Session.SendTextAsync("""{"event":"login","code":"0","msg":"login success"}""");

        using JsonDocument subscribe = JsonDocument.Parse(await rig.Session.ReceiveTextAsync());
        Assert.Equal("subscribe", subscribe.RootElement.GetProperty("op").GetString());

        string[] channels = [.. subscribe.RootElement.GetProperty("args").EnumerateArray().Select(a => a.GetProperty("channel").GetString()!).Order(StringComparer.Ordinal)];

        // Positions only on the derivative families, because a spot account holds balances and nothing else.
        Assert.Equal(["account", "orders", "positions"], channels);
        Assert.All(
            subscribe.RootElement.GetProperty("args").EnumerateArray(),
            a => Assert.Equal("USDT-FUTURES", a.GetProperty("instType").GetString()));
    }

    [Fact]
    public async Task A_spot_account_subscribes_to_no_positions()
    {
        await using Rig rig = await new Rig().ConnectAsync();
        await rig.Session.ReceiveTextAsync();

        await rig.Session.SendTextAsync("""{"event":"login","code":"0","msg":"login success"}""");

        using JsonDocument subscribe = JsonDocument.Parse(await rig.Session.ReceiveTextAsync());
        string[] channels = [.. subscribe.RootElement.GetProperty("args").EnumerateArray().Select(a => a.GetProperty("channel").GetString()!).Order(StringComparer.Ordinal)];

        Assert.Equal(["account", "orders"], channels);
    }

    [Fact]
    public async Task An_order_the_venue_has_accepted_becomes_an_acceptance()
    {
        await using Rig rig = await new Rig().ConnectAsync();
        LimitOrder order = rig.Orders.Limit(rig.Instrument, OrderSide.Buy, rig.Qty(0.01m), rig.At(50000m));
        await rig.SubmitAsync(order);
        Assert.IsType<OrderSubmitted>(await rig.Sink.NextOrderEventAsync());

        await rig.Session.SendTextAsync($$"""
            {"action":"snapshot","arg":{"instType":"SPOT","channel":"orders","instId":"default"},
             "data":[{"instId":"BTCUSDT","orderId":"1","clientOid":"{{order.ClientOrderId.Value}}","price":"50000",
                      "size":"0.01","orderType":"limit","force":"gtc","side":"buy","status":"live",
                      "cTime":"1790358274804","uTime":"1790358274900"}],"ts":1790358274900}
            """);

        OrderAccepted accepted = await rig.Sink.NextOrderEventAsync<OrderAccepted>();
        Assert.Equal(order.ClientOrderId, accepted.ClientOrderId);
        Assert.Equal("1", accepted.VenueOrderId!.Value.Value);
    }

    [Fact]
    public async Task A_fill_arrives_on_the_orders_channel_with_the_venues_own_fee()
    {
        // Fills are taken from the orders channel rather than the venue's separate fill channel: one channel carrying
        // the whole of an order's life cannot be missing while orders arrive at all, where a second channel that
        // quietly delivered nothing would lose every fill and open no position.
        await using Rig rig = await new Rig().ConnectAsync();
        LimitOrder order = rig.Orders.Limit(rig.Instrument, OrderSide.Buy, rig.Qty(0.01m), rig.At(50000m));
        await rig.SubmitAsync(order);
        Assert.IsType<OrderSubmitted>(await rig.Sink.NextOrderEventAsync());

        await rig.Session.SendTextAsync(Fill(order.ClientOrderId.Value, "t-1", "0.004"));

        OrderFilled filled = await rig.Sink.NextOrderEventAsync<OrderFilled>();
        Assert.Equal(0.004m, filled.LastQty.Value);
        Assert.Equal(50000m, filled.LastPx.Value);
        Assert.Equal(LiquiditySide.Maker, filled.LiquiditySide);

        // The fee the venue reported, turned positive: a commission is a cost everywhere above the adapter and the
        // venue states it as a negative number.
        Assert.Equal(0.02m, filled.Commission.Amount);
    }

    [Fact]
    public async Task The_same_fill_twice_is_booked_once()
    {
        // The venue repeats an order's state on a reconnection and on a subscription, so without the trade id a
        // resubscribe would double every position.
        await using Rig rig = await new Rig().ConnectAsync();
        LimitOrder order = rig.Orders.Limit(rig.Instrument, OrderSide.Buy, rig.Qty(0.01m), rig.At(50000m));
        await rig.SubmitAsync(order);
        Assert.IsType<OrderSubmitted>(await rig.Sink.NextOrderEventAsync());

        await rig.Session.SendTextAsync(Fill(order.ClientOrderId.Value, "t-1", "0.004"));
        await rig.Sink.NextOrderEventAsync<OrderFilled>();

        await rig.Session.SendTextAsync(Fill(order.ClientOrderId.Value, "t-1", "0.004"));
        await rig.Session.SendTextAsync(Fill(order.ClientOrderId.Value, "t-2", "0.006"));

        OrderFilled second = await rig.Sink.NextOrderEventAsync<OrderFilled>();
        Assert.Equal(0.006m, second.LastQty.Value);
        Assert.Equal(2, rig.Sink.AllOrderEvents.Count(e => e is OrderFilled));
    }

    [Theory]
    [InlineData("cancelled")]
    [InlineData("canceled")]
    public async Task A_cancellation_is_read_whichever_way_the_venue_spells_it(string status)
    {
        // The venue spells this with one L on one market and two on the other. Reading only one of the two would
        // leave a cancelled order live in the engine for ever.
        await using Rig rig = await new Rig().ConnectAsync();
        LimitOrder order = rig.Orders.Limit(rig.Instrument, OrderSide.Buy, rig.Qty(0.01m), rig.At(50000m));
        await rig.SubmitAsync(order);
        Assert.IsType<OrderSubmitted>(await rig.Sink.NextOrderEventAsync());

        await rig.Session.SendTextAsync($$"""
            {"action":"snapshot","arg":{"instType":"SPOT","channel":"orders","instId":"default"},
             "data":[{"instId":"BTCUSDT","orderId":"1","clientOid":"{{order.ClientOrderId.Value}}","price":"50000",
                      "size":"0.01","orderType":"limit","force":"gtc","side":"buy","status":"{{status}}",
                      "cTime":"1790358274804","uTime":"1790358274900"}],"ts":1790358274900}
            """);

        await rig.Sink.NextOrderEventAsync<OrderCanceled>();
    }

    private static string Fill(string clientOid, string tradeId, string size) => $$"""
        {"action":"snapshot","arg":{"instType":"SPOT","channel":"orders","instId":"default"},
         "data":[{"instId":"BTCUSDT","orderId":"1","clientOid":"{{clientOid}}","price":"50000","size":"0.01",
                  "orderType":"limit","force":"gtc","side":"buy","status":"partially_filled","fillPrice":"50000",
                  "tradeId":"{{tradeId}}","baseVolume":"{{size}}","fillFee":"-0.02","fillFeeCoin":"USDT",
                  "tradeScope":"maker","cTime":"1790358274804","uTime":"1790358274900"}],"ts":1790358274900}
        """;

    [Fact]
    public async Task A_state_change_carrying_no_increment_is_not_booked_as_a_fill()
    {
        // The venue closes an order that filled in an earlier push by sending it again with the final status and no
        // fill beside it. Booking that would move the position twice.
        await using Rig rig = await new Rig().ConnectAsync();
        LimitOrder order = rig.Orders.Limit(rig.Instrument, OrderSide.Buy, rig.Qty(0.01m), rig.At(50000m));
        await rig.SubmitAsync(order);
        Assert.IsType<OrderSubmitted>(await rig.Sink.NextOrderEventAsync());

        await rig.Session.SendTextAsync($$"""
            {"action":"snapshot","arg":{"instType":"SPOT","channel":"orders","instId":"default"},
             "data":[{"instId":"BTCUSDT","orderId":"1","clientOid":"{{order.ClientOrderId.Value}}","price":"50000",
                      "size":"0.01","orderType":"limit","force":"gtc","side":"buy","status":"filled",
                      "cTime":"1790358274804","uTime":"1790358274900"}],"ts":1790358274900}
            """);

        await rig.Session.SendTextAsync(Fill(order.ClientOrderId.Value, "t-9", "0.01"));

        // The only fill is the one that carried a trade.
        OrderFilled filled = await rig.Sink.NextOrderEventAsync<OrderFilled>();
        Assert.Equal("t-9", filled.TradeId.Value);
    }

    // ----- balances and reports -----

    [Fact]
    public async Task A_spot_balance_is_what_is_free_plus_what_is_held()
    {
        await using Rig rig = await new Rig().ConnectAsync();

        AccountState state = await rig.Sink.NextAccountStateAsync();
        AccountBalance balance = Assert.Single(state.Balances);

        Assert.Equal(1010m, balance.Total.Amount);
        Assert.Equal(1000m, balance.Free.Amount);
        Assert.Equal(10m, balance.Locked.Amount);
    }

    [Fact]
    public async Task A_derivative_balance_is_the_equity_the_venue_reports()
    {
        // The derivative account reports an equity that already includes what is locked behind positions, where the
        // spot account reports what is free and what is frozen separately. Adding the derivative fields together
        // would count the collateral twice.
        await using Rig rig = await new Rig(BitgetProductType.UsdtFutures).ConnectAsync();

        AccountState state = await rig.Sink.NextAccountStateAsync();
        AccountBalance balance = Assert.Single(state.Balances);

        Assert.Equal(1000m, balance.Total.Amount);
        Assert.Equal(900m, balance.Free.Amount);
    }

    [Fact]
    public async Task Open_orders_come_back_as_reports_from_the_bare_array_spot_answers_with()
    {
        await using Rig rig = await new Rig().ConnectAsync();
        rig.Routes.On("GET", SpotOpenOrders, BitgetPayloads.Envelope("""
            [{"symbol":"BTCUSDT","orderId":"1","clientOid":"c-1","price":"50000","size":"0.01","orderType":"limit",
              "side":"buy","status":"live","priceAvg":"0","baseVolume":"0","force":"post_only",
              "cTime":"1790358274804","uTime":"1790358274900"}]
            """));

        OrderStatusReport report = Assert.Single(await rig.Client.GenerateOrderStatusReportsAsync(null, null, null, openOnly: true, CancellationToken.None));

        Assert.Equal(MarketKey.Parse("bx-market:v2/BITGET/BTCUSDT"), report.MarketKey);
        Assert.Equal("c-1", report.ClientOrderId!.Value.Value);
        Assert.Equal(OrderStatus.Accepted, report.OrderStatus);
        Assert.Equal(OrderType.Limit, report.OrderType);
        Assert.True(report.PostOnly);
    }

    [Fact]
    public async Task A_replaced_spot_order_is_reported_under_the_engines_own_id()
    {
        // The venue knows it by the id this client gave the replacement; the engine knows it by its own. Without
        // translating it back, reconciliation would see an order nothing in the engine owns.
        await using Rig rig = await new Rig().ConnectAsync();
        rig.Routes.On("GET", SpotOpenOrders, BitgetPayloads.Envelope($$"""
            [{"symbol":"BTCUSDT","orderId":"2","clientOid":"c-1{{BitgetExecutionClient.ReplacementSuffix}}","price":"49000",
              "size":"0.02","orderType":"limit","side":"buy","status":"live","priceAvg":"0","baseVolume":"0",
              "force":"gtc","cTime":"1790358274804","uTime":"1790358274900"}]
            """));

        OrderStatusReport report = Assert.Single(await rig.Client.GenerateOrderStatusReportsAsync(null, null, null, openOnly: true, CancellationToken.None));

        Assert.Equal("c-1", report.ClientOrderId!.Value.Value);
    }

    [Fact]
    public async Task Fills_are_read_from_both_shapes_the_venue_puts_a_fee_in()
    {
        // Spot puts the fee in a feeDetail OBJECT and the derivatives in a feeDetail ARRAY, and both report it as a
        // negative number. One reader for both, and a commission that is a cost rather than a credit.
        await using Rig spot = await new Rig().ConnectAsync();
        spot.Routes.On("GET", SpotFills, BitgetPayloads.Envelope("""
            [{"symbol":"BTCUSDT","orderId":"1","tradeId":"t-1","orderType":"limit","side":"buy","priceAvg":"50000",
              "size":"0.01","amount":"500","tradeScope":"maker","cTime":"1790358274804","uTime":"1790358274900",
              "feeDetail":{"deduction":"no","feeCoin":"USDT","totalDeductionFee":"0","totalFee":"-1.00"}}]
            """));

        FillReport fromSpot = Assert.Single(await spot.Client.GenerateFillReportsAsync(null, null, null, null, CancellationToken.None));
        Assert.Equal(1.00m, fromSpot.Commission.Amount);
        Assert.Equal(LiquiditySide.Maker, fromSpot.LiquiditySide);
        Assert.Equal(0.01m, fromSpot.LastQty.Value);

        await using Rig futures = await new Rig(BitgetProductType.UsdtFutures).ConnectAsync();
        futures.Routes.On("GET", FuturesFills, BitgetPayloads.Envelope("""
            {"fillList":[{"tradeId":"t-2","symbol":"BTCUSDT","orderId":"1","price":"50000","baseVolume":"0.01",
              "side":"sell","quoteVolume":"500","tradeScope":"taker","cTime":"1790358274804",
              "feeDetail":[{"feeCoin":"USDT","fee":"-0.30"}]}],"endId":"1"}
            """));

        FillReport fromFutures = Assert.Single(await futures.Client.GenerateFillReportsAsync(null, null, null, null, CancellationToken.None));
        Assert.Equal(0.30m, fromFutures.Commission.Amount);
        Assert.Equal(LiquiditySide.Taker, fromFutures.LiquiditySide);
    }

    [Fact]
    public async Task Positions_come_back_with_the_side_the_venue_names_rather_than_a_sign()
    {
        await using Rig rig = await new Rig(BitgetProductType.UsdtFutures).ConnectAsync();
        rig.Routes.On("GET", FuturesPositions, BitgetPayloads.Envelope("""
            [{"symbol":"BTCUSDT","marginCoin":"USDT","holdSide":"short","total":"0.05","available":"0.05",
              "openPriceAvg":"50000","marginMode":"crossed","uTime":"1790358274900"},
             {"symbol":"ETHUSDT","marginCoin":"USDT","holdSide":"long","total":"0","available":"0",
              "openPriceAvg":"0","marginMode":"crossed","uTime":"1790358274900"}]
            """));

        IReadOnlyList<PositionStatusReport> reports = await rig.Client.GeneratePositionStatusReportsAsync(null, null, null, CancellationToken.None);

        Assert.Equal(2, reports.Count);
        Assert.Equal(PositionSide.Short, reports[0].PositionSide);
        Assert.Equal(0.05m, reports[0].Quantity.Value);
        Assert.Equal(50000m, reports[0].AvgPxOpen);

        // Flat is still a position the venue lists, and reporting it keeps reconciliation able to close one this node
        // thinks is open.
        Assert.Equal(PositionSide.Flat, reports[1].PositionSide);
    }

    [Fact]
    public async Task A_spot_account_reports_no_positions_because_it_holds_none()
    {
        await using Rig rig = await new Rig().ConnectAsync();

        Assert.Empty(await rig.Client.GeneratePositionStatusReportsAsync(null, null, null, CancellationToken.None));
        Assert.Empty(rig.Server.RequestsTo(FuturesPositions));
    }

    [Fact]
    public async Task A_derivative_report_is_asked_for_with_the_product_type()
    {
        await using Rig rig = await new Rig(BitgetProductType.UsdtFutures).ConnectAsync();
        rig.Routes.On("GET", FuturesPositions, BitgetPayloads.Envelope("[]"));

        await rig.Client.GeneratePositionStatusReportsAsync(null, null, null, CancellationToken.None);

        Assert.Equal("USDT-FUTURES", Assert.Single(rig.Server.RequestsTo(FuturesPositions)).Query("productType"));
    }
}
