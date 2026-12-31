using System.Text.Json;
using Bytex.Adapters.Kucoin;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Model.Reports;
using Bytex.Live.Network;

namespace Bytex.Adapters.Tests.Kucoin;

public sealed partial class KucoinExecutionClientTests
{
    public sealed class BatchTwo
    {
        private static Order Working(Rig rig, bool stop = false)
        {
            Order order = stop ? rig.Orders.StopLimit(rig.Instrument.Id, OrderSide.Sell, rig.Qty(1m), rig.Px(87m), rig.Px(90m))
                : rig.Orders.Limit(rig.Instrument.Id, OrderSide.Sell, rig.Qty(1m), rig.Px(95m));
            TrackedOrders.Accept(order, rig.Client.AccountId, "9");
            return rig.Track(order);
        }

        private static void Frame(Rig rig, Order order, string type, bool conditional = false, int price = 93) =>
            OfflineVenue.Delegate<Action<JsonElement>>(rig.Client, conditional ? "HandleStopOrder" : "HandleOrderChange")
                (JsonSerializer.SerializeToElement(new
                {
                    type, price, symbol = "BTC-USDT", clientOid = order.ClientOrderId.Value, orderId = order.VenueOrderId!.Value.Value,
                }));

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Issue4323_Terminal_order_ignores_repeated_update_and_cancel(bool stop)
        {
            await using Rig rig = await new Rig().ConnectAsync();
            var order = Working(rig, stop);
            Frame(rig, order, "canceled", stop);
            order.Apply(Assert.IsType<OrderCanceled>(Assert.Single(rig.Sink.AllOrderEvents)));
            Frame(rig, order, "canceled", stop);
            Frame(rig, order, "update");
            if (stop) { Frame(rig, order, "triggered", true); }
            Assert.Single(rig.Sink.AllOrderEvents);
            Assert.Equal(OrderStatus.Canceled, order.Status);
        }

        [Fact]
        public async Task Issue4323_Trigger_is_observed_only_once()
        {
            await using Rig rig = await new Rig().ConnectAsync();
            var order = Working(rig, true);
            Frame(rig, order, "triggered", true);
            order.Apply(Assert.IsType<OrderTriggered>(Assert.Single(rig.Sink.AllOrderEvents)));
            Frame(rig, order, "triggered", true);
            Assert.Single(rig.Sink.AllOrderEvents);
        }

        [Fact]
        public async Task Issue5286_One_price_amendment_preserves_part_filled_size_and_omitted_terms()
        {
            await using Rig rig = await new Rig().ConnectAsync();
            var order = rig.Orders.StopLimit(rig.Instrument.Id, OrderSide.Sell, rig.Qty(1m), rig.Px(87m), rig.Px(90m));
            TrackedOrders.PartFill(order, rig.Client.AccountId, rig.Instrument, .1m);
            rig.Track(order);
            Frame(rig, order, "update", price: 85);
            var revised = Assert.IsType<OrderUpdated>(Assert.Single(rig.Sink.AllOrderEvents));
            Assert.Equal((rig.Qty(1m), (Price?)rig.Px(85m), (Price?)rig.Px(90m)), (revised.Quantity, revised.Price, revised.TriggerPrice));
            order.Apply(revised);
            Assert.Equal(rig.Px(85m), order.Price);
            Assert.Equal(rig.Qty(.9m), order.LeavesQuantity);
            Frame(rig, order, "update", price: 85);
            Assert.Single(rig.Sink.AllOrderEvents);
        }

        private static void MatchFrame(Rig rig, Order order, int qty, int price, string id, string feeType, string liquidity)
        {
            OfflineVenue.Delegate<Action<JsonElement>>(rig.Client, "HandleOrderChange")(JsonSerializer.SerializeToElement(new
            {
                type = "match", clientOid = order.ClientOrderId.Value, orderId = "9", matchSize = qty, matchPrice = price,
                tradeId = id, feeType, liquidity, symbol = "BTC-USDT", side = "sell",
            }));
        }

        [Theory]
        [InlineData(0, 100)]
        [InlineData(1, 0)]
        public async Task Issue4876_Corrected_match_can_reuse_a_malformed_trade_id(int quantity, int price)
        {
            await using Rig rig = await new Rig().ConnectAsync();
            var order = Working(rig);
            MatchFrame(rig, order, quantity, price, "same", "takerFee", "taker");
            Assert.Empty(rig.Sink.AllOrderEvents);
            MatchFrame(rig, order, 1, 102, "same", "takerFee", "taker");
            MatchFrame(rig, order, 1, 102, "same", "takerFee", "taker");
            var fill = Assert.IsType<OrderFilled>(Assert.Single(rig.Sink.AllOrderEvents));
            Assert.Equal(("same", 102m, 1m), (fill.TradeId.Value, fill.LastPx.Value, fill.LastQty.Value));
        }

        [Fact]
        public async Task Issue5101_Conflicting_fee_type_has_the_same_precedence_in_stream_and_recovery()
        {
            await using Rig rig = await new Rig().ConnectAsync();
            var order = Working(rig);
            MatchFrame(rig, order, 1, 111, "x", "makerFee", "taker");
            MatchFrame(rig, order, 1, 112, "y", "takerFee", "maker");
            rig.Routes.On("GET", "/api/v1/hf/fills", KucoinPayloads.Envelope("""
                {"items":[{"symbol":"BTC-USDT","orderId":"9","tradeId":"x","size":1,"price":111,"side":"sell","feeType":"makerFee","liquidity":"taker"},
                          {"symbol":"BTC-USDT","orderId":"9","tradeId":"y","size":1,"price":112,"side":"sell","feeType":"takerFee","liquidity":"maker"}]}
                """));
            var recovered = await rig.Client.GenerateFillReportsAsync(order.MarketKey, null, null, null, default);
            var stream = rig.Sink.AllOrderEvents.OfType<OrderFilled>().Select(x => x.LiquiditySide);
            Assert.Equal([LiquiditySide.Maker, LiquiditySide.Taker], stream);
            Assert.Equal(stream, recovered.Select(x => x.LiquiditySide));
        }

        [Fact]
        public async Task Issue3645_Inclusive_fill_window_is_applied_after_wire_time_conversion()
        {
            await using Rig rig = await new Rig().ConnectAsync();
            var items = new long[] { 0, 1000000, 2000000, 3000000, 4000000 }.Select((ns, i) => new
            {
                symbol = "BTC-USDT", orderId = "9", tradeId = $"f{i}", price = 101, size = 1, side = "sell",
                createdAt = ns / 1_000_000,
            });
            rig.Routes.On("GET", "/api/v1/hf/fills", KucoinPayloads.Envelope(JsonSerializer.Serialize(new { items })));
            var fills = await rig.Client.GenerateFillReportsAsync(rig.Instrument.Id, null, new(999999), new(3000000), default);
            Assert.Equal(["f1", "f2", "f3"], fills.Select(x => x.TradeId.Value));
        }

        [Fact]
        public async Task Issue3696_Timeout_unwinds_pending_cancel_and_allows_retry_after_open_confirmation()
        {
            await using Rig rig = await new Rig().ConnectAsync();
            var order = Working(rig);
            var client = new KucoinExecutionClient(new ClientId("KUCOIN"), new KucoinExecutionClientConfig
            {
                ProductType = KucoinProductType.Spot,
                ApiKey = ApiKey, ApiSecret = ApiSecret, ApiPassphrase = Passphrase, BaseUrlHttp = OfflineVenue.Origin,
            }, rig.TradingRuntime.Services);
            try
            {
                var sink = new RecordingExecutionSink();
                client.AttachSink(sink);
                var venue = OfflineVenue.Attach(OfflineVenue.Read<HttpClientWrapper>(OfflineVenue.Read<KucoinHttp>(client, "_http"), "_http"));
                int attempts = 0;
                venue.Reply = request =>
                {
                    if (request.Method == HttpMethod.Get)
                    {
                        return KucoinPayloads.Envelope("""{"symbol":"BTC-USDT","id":"9","type":"limit","size":1,"price":95,"active":true,"isActive":true}""");
                    }

                    Assert.Equal(HttpMethod.Delete, request.Method);
                    if (++attempts == 1) { throw new OperationCanceledException("synthetic transport timeout"); }
                    return KucoinPayloads.Envelope("{}");
                };
                var cancel = new CancelOrder(order.ModuleHostId, Rig.Strategy, order.MarketKey, order.ClientOrderId,
                    order.VenueOrderId, null, Guid.NewGuid(), TestTradingRuntime.Now);
                await client.CancelOrderAsync(cancel, default);
                order.Apply(await sink.NextOrderEventAsync<OrderPendingCancel>());
                order.Apply(await sink.NextOrderEventAsync<OrderCancelRejected>());
                var snapshot = await client.GenerateOrderStatusReportAsync(order.MarketKey, order.ClientOrderId, order.VenueOrderId, default);
                Assert.True(snapshot?.IsOpen);
                Assert.Equal(OrderStatus.Accepted, order.Status);
                await client.CancelOrderAsync(cancel, default);
                order.Apply(await sink.NextOrderEventAsync<OrderPendingCancel>());
                Assert.Equal(OrderStatus.PendingCancel, order.Status);
                Assert.Equal(2, attempts);
                Assert.Empty(sink.AllOrderEvents.OfType<OrderCanceled>());
            }
            finally { client.Dispose(); }
        }

        private static ModifyOrder Amend(Rig rig, Order order, Price? price = null) =>
            new(rig.TradingRuntime.Services.ModuleHostId, Rig.Strategy, order.MarketKey,
                order.ClientOrderId, order.VenueOrderId, null, price, null, null, Guid.NewGuid(), TestTradingRuntime.Now);

        [Theory]
        [InlineData(TimeInForce.Day)]
        [InlineData(TimeInForce.AtTheOpen)]
        [InlineData(TimeInForce.AtTheClose)]
        public async Task Issue3361_Unsupported_lifetime_never_places_a_persistent_order(TimeInForce lifetime)
        {
            await using Rig rig = await new Rig().ConnectAsync();
            await rig.SubmitAsync(rig.Track(rig.Orders.Limit(rig.Instrument.Id, OrderSide.Buy, rig.Qty(1m), rig.Px(100m), lifetime)));
            Assert.IsType<OrderRejected>(Assert.Single(rig.Sink.AllOrderEvents));
            Assert.Empty(rig.Server.RequestsTo("/api/v1/hf/orders"));
        }

        [Fact]
        public async Task Issue4687_Expired_order_is_not_renewed_for_one_second()
        {
            await using Rig rig = await new Rig().ConnectAsync();
            var expiry = TestTradingRuntime.Now.AddNanos(UnixNanos.NanosPerSecond);
            var order = rig.Track(rig.Orders.Limit(rig.Instrument.Id, OrderSide.Buy, rig.Qty(1m), rig.Px(100m), TimeInForce.Gtd, expiry));
            rig.TradingRuntime.Clock.SetTime(expiry.AddNanos(1));
            await rig.SubmitAsync(order);
            Assert.IsType<OrderRejected>(Assert.Single(rig.Sink.AllOrderEvents));
            Assert.Empty(rig.Server.RequestsTo("/api/v1/hf/orders"));
        }

        [Fact]
        public async Task Issue4854_Spot_rejects_reduce_only_before_sending_unrestricted_size()
        {
            await using Rig rig = await new Rig().ConnectAsync();
            var order = rig.Track(rig.Orders.Limit(rig.Instrument.Id, OrderSide.Sell, rig.Qty(1m), rig.Px(100m), reduceOnly: true));
            await rig.SubmitAsync(order);
            Assert.IsType<OrderRejected>(Assert.Single(rig.Sink.AllOrderEvents));
            Assert.Empty(rig.Server.RequestsTo("/api/v1/hf/orders"));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Issue4146_Missing_amendment_never_alters_or_cancels_the_working_order(bool stop)
        {
            await using Rig rig = await new Rig().ConnectAsync();
            Order order = stop ? rig.Orders.StopLimit(rig.Instrument.Id, OrderSide.Sell, rig.Qty(1m), rig.Px(85m), rig.Px(88m))
                : rig.Orders.Limit(rig.Instrument.Id, OrderSide.Sell, rig.Qty(1m), rig.Px(100m));
            TrackedOrders.Accept(order, rig.Client.AccountId, "9");
            rig.Track(order);
            await rig.Client.ModifyOrderAsync(Amend(rig, order), default);
            Assert.IsType<OrderModifyRejected>(Assert.Single(rig.Sink.AllOrderEvents));
            Assert.Empty(rig.Server.RequestsTo("/api/v1/hf/orders/alter"));
            Assert.Empty(rig.Server.RequestsTo("/api/v1/stop-order/cancelOrderByClientOid"));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Issue4697_Market_trigger_refuses_a_limit_price_without_withdrawing_the_stop(bool touched)
        {
            await using Rig rig = await new Rig().ConnectAsync();
            Order order = touched ? rig.Orders.MarketIfTouched(rig.Instrument.Id, OrderSide.Sell, rig.Qty(1m), rig.Px(110m))
                : rig.Orders.StopMarket(rig.Instrument.Id, OrderSide.Sell, rig.Qty(1m), rig.Px(85m));
            TrackedOrders.Accept(order, rig.Client.AccountId, "9");
            rig.Track(order);
            await rig.Client.ModifyOrderAsync(Amend(rig, order, rig.Px(100m)), default);
            Assert.IsType<OrderModifyRejected>(Assert.Single(rig.Sink.AllOrderEvents));
            Assert.Empty(rig.Server.RequestsTo("/api/v1/stop-order/cancelOrderByClientOid"));
            Assert.Empty(rig.Server.RequestsTo("/api/v1/stop-order"));
        }

        [Fact]
        public async Task Issue4449_Adopted_order_management_uses_its_exchange_id()
        {
            await using Rig rig = await new Rig().ConnectAsync();
            var order = rig.Orders.Limit(rig.Instrument.Id, OrderSide.Sell, rig.Qty(1m), rig.Px(100m), clientOrderId: new ClientOrderId("local-only"));
            TrackedOrders.Accept(order, rig.Client.AccountId, "recognized");
            rig.Track(order);
            const string path = "/api/v1/hf/orders/recognized";
            const string alter = "/api/v1/hf/orders/alter";
            rig.Routes.On("GET", path, KucoinPayloads.Envelope("""{"symbol":"BTC-USDT","id":"recognized","type":"limit","side":"sell","price":"100","size":"1","active":true}"""))
                .On("POST", alter, KucoinPayloads.Envelope("{}")).On("DELETE", path, KucoinPayloads.Envelope("{}"));
            var report = await rig.Client.GenerateOrderStatusReportAsync(order.MarketKey, order.ClientOrderId, order.VenueOrderId, default);
            Assert.Equal(order.VenueOrderId, report?.VenueOrderId);
            await rig.Client.ModifyOrderAsync(Amend(rig, order, rig.Px(105m)), default);
            var body = rig.Body(alter);
            Assert.Equal("recognized", body.GetProperty("orderId").GetString());
            Assert.False(body.TryGetProperty("clientOid", out _));
            await rig.Client.CancelOrderAsync(new CancelOrder(order.ModuleHostId, Rig.Strategy, order.MarketKey,
                order.ClientOrderId, order.VenueOrderId, null, Guid.NewGuid(), TestTradingRuntime.Now), default);
            Assert.Equal(2, rig.Server.RequestsTo(path).Count);
            Assert.Empty(rig.Server.RequestsTo("/api/v1/hf/orders/client-order/local-only"));
        }

        [Fact]
        public async Task Issue4634_Negative_holds_do_not_inflate_cash()
        {
            await using Rig rig = new();
            rig.Routes.On("GET", "/api/v1/accounts", KucoinPayloads.Envelope("""[{"currency":"USDT","balance":"100","holds":"-4"}]"""));
            await rig.ConnectAsync();
            var rest = await rig.Sink.NextAccountStateAsync();
            OfflineVenue.Delegate<Action<JsonElement>>(rig.Client, "HandleBalance")(
                JsonSerializer.Deserialize<JsonElement>("""{"relationEvent":"trade.hold","currency":"USDT","total":"110","hold":"-2"}"""));
            var stream = await rig.Sink.NextAccountStateAsync();
            Assert.Equal([100m, 110m], new[] {rest, stream}.Select(s => Assert.Single(s.Balances).Free.Amount));
            Assert.All(new[] {rest, stream}, s => Assert.Equal(0m, Assert.Single(s.Balances).Locked.Amount));
        }

        [Fact]
        public async Task Issue3574_Stop_order_page_two_is_reconciled_without_duplicates()
        {
            await using Rig rig = await new Rig().ConnectAsync();
            rig.Routes.On("GET", "/api/v1/hf/orders/active", KucoinPayloads.Envelope("[]"));
            rig.Routes.On("GET", "/api/v1/stop-order", r =>
            {
                int page = r.Query("currentPage") == "2" ? 2 : 1;
                var items = Enumerable.Range(page == 1 ? 1 : 501, page == 1 ? 500 : 1)
                    .Select(n => new { id = $"s{n}", symbol = "BTC-USDT", type = "market", side = "sell", size = 1, stopPrice = 80 });
                return StubResponse.Json(KucoinPayloads.Envelope(JsonSerializer.Serialize(new { items, currentPage = page, totalPage = 2 })));
            });
            var reports = await rig.Client.GenerateOrderStatusReportsAsync(rig.Instrument.Id, null, null, true, default);
            Assert.Equal(501, reports.Select(r => r.VenueOrderId).Distinct().Count());
            Assert.Equal("s501", reports[^1].VenueOrderId.Value);
        }

        [Fact]
        public async Task Issue4254_Closed_and_active_reports_share_the_exact_time_window()
        {
            await using Rig rig = await new Rig().ConnectAsync();
            rig.Routes.On("GET", "/api/v1/hf/orders/active", KucoinPayloads.Envelope("""
                [{"symbol":"BTC-USDT","id":"recent","active":true,"type":"limit","size":1,"price":81,"createdAt":101},
                 {"symbol":"BTC-USDT","id":"old","active":true,"type":"limit","size":1,"price":81,"createdAt":100}]
                """));
            rig.Routes.On("GET", "/api/v1/hf/orders/done", KucoinPayloads.Envelope("""
                {"items":[{"symbol":"BTC-USDT","id":"finished","active":false,"type":"limit","size":1,"dealSize":1,"price":81,"createdAt":102},
                          {"symbol":"BTC-USDT","id":"future","active":false,"type":"limit","size":1,"price":81,"createdAt":103}]}
                """));
            rig.Routes.On("GET", "/api/v1/stop-order", KucoinPayloads.Envelope("""{"items":[]}"""));
            var reports = await rig.Client.GenerateOrderStatusReportsAsync(rig.Instrument.Id,
                UnixNanos.FromMilliseconds(100).AddNanos(1), UnixNanos.FromMilliseconds(102), false, default);
            Assert.Equal(["finished", "recent"], reports.Select(x => x.VenueOrderId.Value).Order(StringComparer.Ordinal));
            Assert.Equal(OrderStatus.Filled, reports.Single(x => x.VenueOrderId.Value == "finished").OrderStatus);
        }
    }
}
