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

public sealed partial class KucoinFuturesExecutionClientTests
{
    public sealed class BatchTwo
    {
        private static Order Working(Rig rig, bool stop = false)
        {
            Order order = stop ? rig.Orders.StopLimit(rig.Contract.Id, OrderSide.Sell, rig.Qty(1m), rig.Px(87m), rig.Px(90m))
                : rig.Orders.Limit(rig.Contract.Id, OrderSide.Sell, rig.Qty(1m), rig.Px(95m));
            TrackedOrders.Accept(order, rig.Client.AccountId, "9");
            return rig.Track(order);
        }

        private static void Frame(Rig rig, Order order, string type, bool conditional = false, int price = 93) =>
            OfflineVenue.Delegate<Action<JsonElement>>(rig.Client, conditional ? "HandleStopOrder" : "HandleOrderChange")
                (JsonSerializer.SerializeToElement(new
                {
                    type, price, symbol = "XBTUSDTM", clientOid = order.ClientOrderId.Value, orderId = order.VenueOrderId!.Value.Value,
                }));

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Issue4293_Terminal_order_ignores_repeated_update_and_cancel(bool stop)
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
        public async Task Issue5286_One_price_amendment_preserves_part_filled_size_and_omitted_terms()
        {
            await using Rig rig = await new Rig().ConnectAsync();
            var order = rig.Orders.StopLimit(rig.Contract.Id, OrderSide.Sell, rig.Qty(1m), rig.Px(87m), rig.Px(90m));
            TrackedOrders.PartFill(order, rig.Client.AccountId, rig.Contract, .1m);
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
                tradeId = id, feeType, liquidity, symbol = "XBTUSDTM", side = "sell",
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
            Assert.Equal(("same", 102m, .001m), (fill.TradeId.Value, fill.LastPx.Value, fill.LastQty.Value));
        }

        [Fact]
        public async Task Issue5101_Conflicting_fee_type_has_the_same_precedence_in_stream_and_recovery()
        {
            await using Rig rig = await new Rig().ConnectAsync();
            var order = Working(rig);
            MatchFrame(rig, order, 1, 111, "x", "makerFee", "taker");
            MatchFrame(rig, order, 1, 112, "y", "takerFee", "maker");
            rig.Routes.On("GET", "/api/v1/fills", KucoinPayloads.Envelope("""
                {"items":[{"symbol":"XBTUSDTM","orderId":"9","tradeId":"x","size":1,"price":111,"side":"sell","feeType":"makerFee","liquidity":"taker"},
                          {"symbol":"XBTUSDTM","orderId":"9","tradeId":"y","size":1,"price":112,"side":"sell","feeType":"takerFee","liquidity":"maker"}]}
                """));
            var recovered = await rig.Client.GenerateFillReportsAsync(order.MarketKey, null, null, null, default);
            var stream = rig.Sink.AllOrderEvents.OfType<OrderFilled>().Select(x => x.LiquiditySide);
            Assert.Equal([LiquiditySide.Maker, LiquiditySide.Taker], stream);
            Assert.Equal(stream, recovered.Select(x => x.LiquiditySide));
        }

        [Fact]
        public async Task Issue3542_Inclusive_fill_window_is_applied_after_wire_time_conversion()
        {
            await using Rig rig = await new Rig().ConnectAsync();
            var items = new long[] { 1000001, 1000002, 1000003, 1000004, 1000005 }.Select((ns, i) => new
            {
                symbol = "XBTUSDTM", orderId = "9", tradeId = $"f{i}", price = 101, size = 1, side = "sell",
                createdAt = ns / 1_000_000, tradeTime = ns,
            });
            rig.Routes.On("GET", "/api/v1/fills", KucoinPayloads.Envelope(JsonSerializer.Serialize(new { items })));
            var fills = await rig.Client.GenerateFillReportsAsync(rig.Contract.Id, null, new(1000002), new(1000004), default);
            Assert.Equal(["f1", "f2", "f3"], fills.Select(x => x.TradeId.Value));
        }

        [Fact]
        public async Task Issue3696_Timeout_unwinds_pending_cancel_and_allows_retry_after_open_confirmation()
        {
            await using Rig rig = await new Rig().ConnectAsync();
            var order = Working(rig);
            var client = new KucoinFuturesExecutionClient(new ClientId("KUCOIN"), new KucoinExecutionClientConfig
            {
                ProductType = KucoinProductType.Futures,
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
                        return KucoinPayloads.Envelope("""{"symbol":"XBTUSDTM","id":"9","type":"limit","size":1,"price":95,"active":true,"isActive":true}""");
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

        [Fact]
        public async Task Issue3667_Validated_leverage_is_the_same_in_account_snapshots_and_submissions()
        {
            await using Rig rig = await new Rig(leverage: 5).ConnectAsync();
            var initial = await rig.Sink.NextAccountStateAsync();
            await rig.SubmitAsync(rig.Track(rig.Orders.Market(rig.Contract.Id, OrderSide.Buy, rig.Qty(.01m))));
            var order = rig.Body("/api/v1/orders");
            Assert.Equal(5m, order.GetProperty("leverage").GetDecimal());
            Assert.NotNull(initial.Leverages);
            Assert.Equal(5m, initial.Leverages[rig.Contract.Id]);
            OfflineVenue.Delegate<Action<string, JsonElement>>(rig.Client, "HandleWallet")("wallet",
                JsonSerializer.Deserialize<JsonElement>("""{"currency":"USDT","walletBalance":125,"availableBalance":100}"""));
            var update = await rig.Sink.NextAccountStateAsync();
            Assert.NotNull(update.Leverages);
            Assert.Equal(5m, update.Leverages[rig.Contract.Id]);
        }

        [Fact]
        public async Task Issue3751_Open_order_history_checks_time_status_and_symbol_after_decoding()
        {
            await using Rig rig = await new Rig().ConnectAsync();
            rig.Routes.On("GET", "/api/v1/orders", KucoinPayloads.Envelope("""
                {"items":[{"symbol":"XBTUSDTM","id":"1","isActive":true,"updatedAt":300,"size":1},
                          {"symbol":"XBTUSDTM","id":"2","isActive":false,"updatedAt":301,"size":1},
                          {"symbol":"XBTUSDTM","id":"3","isActive":true,"updatedAt":301,"size":1},
                          {"symbol":"ETHUSDTM","id":"4","isActive":true,"updatedAt":301,"size":1}]}
                """));
            var orders = await rig.Client.GenerateOrderStatusReportsAsync(rig.Contract.Id,
                UnixNanos.FromMilliseconds(300).AddNanos(1), UnixNanos.FromMilliseconds(301), true, default);
            Assert.Equal("3", Assert.Single(orders).VenueOrderId.Value);
        }

        [Fact]
        public async Task Issue5388_Split_completed_history_without_limiting_live_order_or_stop_queries()
        {
            await using Rig rig = await new Rig().ConnectAsync();
            const long day = 86_400_000;
            rig.Routes.On("GET", "/api/v1/orders", r =>
            {
                if (r.Query("status") == "active")
                {
                    return StubResponse.Json(KucoinPayloads.Envelope("""{"items":[{"symbol":"XBTUSDTM","id":"live","isActive":true,"size":2,"createdAt":1500}]}"""));
                }

                long from = long.Parse(r.Query("startAt")!, System.Globalization.CultureInfo.InvariantCulture);
                long to = long.Parse(r.Query("endAt")!, System.Globalization.CultureInfo.InvariantCulture);
                if (to < from || to - from >= day) { return StubResponse.Error(400, KucoinPayloads.Error("400100", "interval too broad")); }
                return StubResponse.Json(KucoinPayloads.Envelope(JsonSerializer.Serialize(new
                {
                    items = new[] {new {symbol = "XBTUSDTM", id = $"end-{from}", size = 1, createdAt = from, isActive = false}},
                })));
            });
            rig.Routes.On("GET", "/api/v1/stopOrders", KucoinPayloads.Envelope("""
                {"items":[{"symbol":"XBTUSDTM","id":"stop","isActive":true,"size":2,"stopPrice":70,"createdAt":1501}]}
                """));
            var from = UnixNanos.FromMilliseconds(1000);
            var to = UnixNanos.FromMilliseconds(1000 + day * 2);
            var rows = await rig.Client.GenerateOrderStatusReportsAsync(rig.Contract.Id, from, to, false, default);
            Assert.Equal(5, rows.Count);
            var requests = rig.Server.RequestsTo("/api/v1/orders");
            Assert.Equal(4, requests.Count);
            var active = Assert.Single(requests, r => r.Query("status") == "active");
            Assert.Null(active.Query("startAt"));
            Assert.Null(Assert.Single(rig.Server.RequestsTo("/api/v1/stopOrders")).Query("endAt"));
            Assert.Empty(await rig.Client.GenerateOrderStatusReportsAsync(rig.Contract.Id, to, from, false, default));
            Assert.Equal(4, rig.Server.RequestsTo("/api/v1/orders").Count);
            Assert.Single(rig.Server.RequestsTo("/api/v1/stopOrders"));
        }
    }
}
