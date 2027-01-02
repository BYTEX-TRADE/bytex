using System.Text.Json;
using Bytex.Adapters.Gate;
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
using Bytex.Core.Trading;
using Bytex.Core.Adapters;
using Bytex.Live.Network;
namespace Bytex.Adapters.Tests.Gate;

public sealed partial class GateRecordedExecutionTests
{
    public sealed class BatchTwo
    {
        private static string Frame(string ev, string amount = ".05", string price = "83000") =>
            JsonSerializer.Serialize(new { text = "t-O-1", id = "170000001", @event = ev, amount, price, update_time_ms = 1700000000000L });

        private static string Match(decimal size, decimal price, string id = "7") => JsonSerializer.Serialize(new
        {
            text = "t-O-1", order_id = "170000001", id, currency_pair = "BTC_USDT", amount = size, size, price,
            side = "buy", create_time = 1700000000, create_time_ms = 1700000000421L, gt_fee = ".0035"
        });

        [Fact]
        public async Task Issue3362_Spot_trade_notification_does_not_invent_an_amendment()
        {
            using Fixture f = new(GateProductType.Spot);
            await f.Instruments.LoadAllAsync(default);
            var order = f.Add("O-1");
            TrackedOrders.PartFill(order, f.Client.AccountId, f.Instruments.Find(_btc)!, .01m);
            f.Push("HandleOrderChange", Frame("update"));
            f.Push("HandleOrderChange", Frame("update", price: "83100"));
            var update = Assert.IsType<OrderUpdated>(Assert.Single(f.Sink.AllOrderEvents));
            Assert.Equal(83100m, update.Price!.Value.Value);
            Assert.Equal(.01m, order.FilledQuantity.Value);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task A_spot_partial_fill_at_the_old_terms_does_not_confirm_a_pending_amendment(bool shortPrecision)
        {
            using Fixture f = new(GateProductType.Spot);
            await f.Instruments.LoadAllAsync(default);
            // The engine accepts terms written with fewer decimals than the instrument carries.
            var order = shortPrecision
                ? f.Orders.Limit(_btc, OrderSide.Buy, new Quantity(.05m, 2), new Price(83000m, 0), clientOrderId: new ClientOrderId("O-1"))
                : f.Add("O-1");
            if (shortPrecision) { f.Runtime.TradingRuntime.Cache.AddOrder(order); }
            TrackedOrders.Accept(order, f.Client.AccountId, "170000001");
            await f.Client.ModifyOrderAsync(new ModifyOrder(order.ModuleHostId, _strategy, _btc, order.ClientOrderId, order.VenueOrderId,
                null, f.Instruments.Find(_btc)!.MakePrice(82000m), null, null, Guid.NewGuid(), _time), default);
            order.Apply(Assert.IsType<OrderPendingUpdate>(Assert.Single(f.Sink.AllOrderEvents)));

            // 0.02 of the 0.05 trades before the venue applies the new price.
            f.Push("HandleOrderChange", JsonSerializer.Serialize(new
            {
                text = "t-O-1", id = "170000001", @event = "update", amount = ".05", price = "83000", left = ".03",
                update_time_ms = 1700000000000L,
            }));

            Assert.Empty(f.Sink.AllOrderEvents.OfType<OrderUpdated>());
            Assert.Equal(OrderStatus.PendingUpdate, order.Status);

            f.Push("HandleOrderChange", JsonSerializer.Serialize(new
            {
                text = "t-O-1", id = "170000001", @event = "update", amount = ".05", price = "82000", left = ".03",
                update_time_ms = 1700000000100L,
            }));

            Assert.Equal(82000m, Assert.Single(f.Sink.AllOrderEvents.OfType<OrderUpdated>()).Price!.Value.Value);
        }

        [Fact]
        public async Task Issue3465_Futures_private_fill_prefers_the_millisecond_timestamp()
        {
            using Fixture f = new();
            await f.Instruments.LoadAllAsync(default);
            f.Add("O-1");
            f.Push("HandleUserTrade", Match(10m, 83000m));
            Assert.Equal(UnixNanos.FromMilliseconds(1700000000421), Assert.IsType<OrderFilled>(Assert.Single(f.Sink.AllOrderEvents)).EventTime);
        }

        [Fact]
        public async Task Issue3561_Spot_late_put_preserves_pending_cancel()
        {
            using Fixture f = new(GateProductType.Spot);
            await f.Instruments.LoadAllAsync(default);
            var order = f.Add("O-1");
            TrackedOrders.Accept(order, f.Client.AccountId, "170000001");
            order.Apply(new OrderPendingCancel(order.ModuleHostId, _strategy, _btc, order.ClientOrderId, order.VenueOrderId,
                f.Client.AccountId, Guid.NewGuid(), _time, _time));
            f.Push("HandleOrderChange", Frame("put"));
            Assert.Empty(f.Sink.AllOrderEvents);
            Assert.Equal(OrderStatus.PendingCancel, order.Status);
        }

        [Theory]
        [InlineData(GateProductType.Spot)]
        [InlineData(GateProductType.Futures)]
        public async Task Issue3749_All_orders_includes_both_the_open_and_finished_categories(GateProductType product)
        {
            using Fixture f = new(product);
            await f.Instruments.LoadAllAsync(default);
            string open = product == GateProductType.Spot ? GatePayloads.SpotOrder("t-working") : GatePayloads.FuturesOrder("t-working", 100, left: 100);
            string closed = product == GateProductType.Spot ? GatePayloads.SpotOrder("t-done", "closed", "0", "filled")
                : GatePayloads.FuturesOrder("t-done", 100, status: "finished", finishAs: "filled");
            closed = closed.Replace("170000001", "28888", StringComparison.Ordinal).Replace("900000001", "28888", StringComparison.Ordinal);
            f.Reply = uri => "[" + (uri.Query.Contains("status=open", StringComparison.Ordinal) ? open : closed) + "]";
            var reports = await f.Client.GenerateOrderStatusReportsAsync(_btc, null, null, false, default);
            Assert.Equal(2, reports.Select(r => r.VenueOrderId).Distinct().Count());
            Assert.Equal("28888", Assert.Single(reports, r => !r.IsOpen).VenueOrderId.Value);
            Assert.True(Assert.Single(await f.Client.GenerateOrderStatusReportsAsync(_btc, null, null, true, default)).IsOpen);
        }

        [Fact]
        public async Task Issue3754_Gate_spot_recovers_confirmed_terms_after_an_amend_timeout()
        {
            using Fixture f = new(GateProductType.Spot);
            await f.Instruments.LoadAllAsync(default);
            var order = f.Add("O-1");
            TrackedOrders.Accept(order, f.Client.AccountId, "170000001");
            int calls = 0;
            f.Reply = _ => ++calls == 1 ? throw new OperationCanceledException("Synthetic transport timeout") : GatePayloads.SpotOrder("t-O-1");
            await f.Client.ModifyOrderAsync(new ModifyOrder(order.ModuleHostId, _strategy, _btc, order.ClientOrderId, order.VenueOrderId,
                null, f.Instruments.Find(_btc)!.MakePrice(91000m), null, null, Guid.NewGuid(), _time), default);
            var restored = Assert.Single(f.Sink.AllOrderEvents.OfType<OrderUpdated>());
            Assert.NotEqual(91000m, restored.Price!.Value.Value);
            order.Apply(Assert.Single(f.Sink.AllOrderEvents.OfType<OrderPendingUpdate>()));
            order.Apply(restored);
            Assert.Equal(OrderStatus.Accepted, order.Status);
        }

        [Fact]
        public async Task Issue4112_Spot_lookup_without_either_identifier_rejects_before_HTTP()
        {
            using Fixture f = new(GateProductType.Spot);
            int calls = 0;
            f.Reply = _ => { calls++; return "{}"; };
            await Assert.ThrowsAsync<ArgumentException>(() => f.Client.GenerateOrderStatusReportAsync(_btc, null, null, default));
            Assert.Equal(0, calls);
        }

        [Fact]
        public async Task Issue4291_Futures_terminal_removal_is_idempotent()
        {
            using Fixture f = new();
            await f.Instruments.LoadAllAsync(default);
            var order = f.Add("O-1");
            TrackedOrders.Accept(order, f.Client.AccountId, "900000001");
            string terminal = GatePayloads.FuturesOrder("t-O-1", 500, status: "finished", left: 500, finishAs: "cancelled");
            f.Push("HandleOrderChange", terminal);
            order.Apply(Assert.IsType<OrderCanceled>(Assert.Single(f.Sink.AllOrderEvents)));
            f.Push("HandleOrderChange", terminal);
            Assert.Single(f.Sink.AllOrderEvents);
            Assert.Equal(OrderStatus.Canceled, order.Status);
        }

        [Theory]
        [InlineData(GateProductType.Spot)]
        [InlineData(GateProductType.Futures)]
        public async Task Issue4878_Only_a_valid_corrected_private_match_reserves_its_trade_id(GateProductType product)
        {
            using Fixture f = new(product);
            await f.Instruments.LoadAllAsync(default);
            f.Add("O-1");
            f.Push("HandleUserTrade", Match(0, 0));
            f.Push("HandleUserTrade", Match(10, 83000));
            f.Push("HandleUserTrade", Match(10, 83000));
            var filled = Assert.IsType<OrderFilled>(Assert.Single(f.Sink.AllOrderEvents));
            Assert.Equal("7", filled.TradeId.Value);
            Assert.Equal(83000m, filled.LastPx.Value);
            Assert.True(filled.LastQty.Value > 0m);
        }

        [Fact]
        public async Task Issue5446_Spot_commission_agrees_between_GT_stream_and_history()
        {
            using Fixture f = new(GateProductType.Spot);
            await f.Instruments.LoadAllAsync(default);
            f.Add("O-1");
            string trade = Match(.01m, 83000);
            f.Push("HandleUserTrade", trade);
            f.Reply = _ => "[" + trade + "]";
            var streamed = Assert.IsType<OrderFilled>(Assert.Single(f.Sink.AllOrderEvents)).Commission;
            var historical = Assert.Single(await f.Client.GenerateFillReportsAsync(_btc, null, null, null, default)).Commission;
            Assert.Equal(.0035m, streamed.Amount);
            Assert.Equal("GT", streamed.Currency.Code);
            Assert.Equal(streamed, historical);
        }

        [Fact]
        public async Task Issue5457_Unknown_close_amount_is_excluded_without_losing_other_orders()
        {
            using Fixture f = new();
            await f.Instruments.LoadAllAsync(default);
            string zero = GatePayloads.FuturesOrder("t-close", 0, left: 0);
            string sized = GatePayloads.FuturesOrder("t-normal", 500, left: 500).Replace("900000001", "13", StringComparison.Ordinal);
            f.Reply = _ => $"[{zero},{sized}]";
            var report = Assert.Single(await f.Client.GenerateOrderStatusReportsAsync(_btc, null, null, true, default));
            Assert.Equal("13", report.VenueOrderId.Value);
            Assert.True(report.Quantity.Value > 0);
        }

        [Fact]
        public async Task Issue5513_Unscoped_history_includes_pairs_with_only_closed_orders()
        {
            using Fixture f = new(GateProductType.Spot);
            await f.Instruments.LoadAllAsync(default);
            var order = f.Add("O-1");
            TrackedOrders.Accept(order, f.Client.AccountId, "170000001");
            order.Apply(new OrderCanceled(order.ModuleHostId, _strategy, _btc, order.ClientOrderId, order.VenueOrderId,
                f.Client.AccountId, Guid.NewGuid(), _time, _time));
            f.Reply = uri => uri.AbsolutePath.EndsWith("my_trades", StringComparison.Ordinal) ? "[" + Match(.01m, 83000m) + "]"
                : uri.Query.Contains("status=finished", StringComparison.Ordinal) ? "[" + GatePayloads.SpotOrder("t-O-1", "closed", "0", "filled") + "]" : "[]";
            Assert.Single(await f.Client.GenerateOrderStatusReportsAsync(null, null, null, false, default));
            Assert.Single(await f.Client.GenerateFillReportsAsync(null, null, null, null, default));
        }
    }
}
