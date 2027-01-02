using System.Text.Json;
using Bytex.Adapters.Kraken;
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
using Bytex.Core.Model.Data;
using Bytex.Core.Adapters;
using Bytex.Live.Network;
namespace Bytex.Adapters.Tests.Kraken;

public sealed partial class KrakenRecordedTests
{
    public sealed partial class BatchTwo
    {
        private static UnixNanos Now => TestTradingRuntime.Now;
        private static Price Px(decimal value) => new(value,1);
        private static Quantity Qty(decimal value) => new(value,4);
        private static string Execution(Order o, string type, object? fields = null)
        {
            var row = new Dictionary<string,object?> { ["cl_ord_id"] = o.ClientOrderId.Value, ["order_id"] = o.VenueOrderId?.Value ?? "901", ["exec_type"] = type };
            if (fields is not null) { foreach (var property in JsonSerializer.SerializeToElement(fields).EnumerateObject()) { row[property.Name] = property.Value; } }
            return SpotFrame("executions",row);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Issue3359_Spot_rest_and_stream_jointly_acknowledge_one_order(bool socketFirst)
        {
            using Fixture f = new();
            await f.Instruments.LoadAllAsync(default);
            var o = f.Orders.Limit(_btc, OrderSide.Buy, Qty(.1m), Px(50000));
            f.Runtime.TradingRuntime.Cache.AddOrder(o);
            string frame = Execution(o,"new");
            f.Reply = (_,_) =>
            {
                if (socketFirst) { f.Account(frame).GetAwaiter().GetResult(); }
                return KrakenPayloads.Envelope("""{"txid":["901"]}""");
            };
            await f.Submit(o);
            if (!socketFirst) { await f.Account(frame); }
            Assert.Equal("901", Assert.Single(f.Sink.AllOrderEvents.OfType<OrderAccepted>()).VenueOrderId!.Value.Value);
        }

        [Fact]
        public async Task Issue3360_Iceberg_report_retains_the_visible_slice()
        {
            using Fixture f = new();
            await f.Instruments.LoadAllAsync(default);
            f.Reply = (_,_) => KrakenPayloads.Envelope("""{"901":{"descr":{"pair":"BTC/USD","type":"buy","ordertype":"iceberg","price":"50000"},"status":"open","vol":"10","displayvol":"2"}}""");
            var row = await f.Client.GenerateOrderStatusReportAsync(_btc,null,new VenueOrderId("901"),default);
            Assert.NotNull(row);
            Assert.Equal((10m,2m),(row.Quantity.Value,row.DisplayQuantity!.Value.Value));
        }

        [Fact]
        public async Task Issue3423_Futures_open_order_and_late_placement_reply_cannot_both_accept()
        {
            using Fixture f = new(true);
            await f.Instruments.LoadAllAsync(default);
            var o = f.Orders.Limit(_perp, OrderSide.Buy, Qty(.1m), Px(50000));
            f.Runtime.TradingRuntime.Cache.AddOrder(o);
            f.Reply = (_,_) =>
            {
                f.Account(JsonSerializer.Serialize(new {feed="open_orders",order=new { order_id="901",cli_ord_id=o.ClientOrderId.Value,qty=.1m }})).GetAwaiter().GetResult();
                return """{"result":"success","sendStatus":{"status":"placed","order_id":"901"}}""";
            };
            await f.Submit(o);
            Assert.Single(f.Sink.AllOrderEvents.OfType<OrderAccepted>());
        }

        [Fact]
        public async Task Issue3715_Triggered_futures_order_receives_changed_terms()
        {
            using Fixture f = new(true);
            await f.Instruments.LoadAllAsync(default);
            var o=f.Orders.StopLimit(_perp,OrderSide.Buy,Qty(.5m),Px(50000),Px(49000));
            TrackedOrders.Accept(o,f.Client.AccountId,"901");
            o.Apply(new OrderTriggered(o.ModuleHostId,_strategy,_perp,o.ClientOrderId,o.VenueOrderId,f.Client.AccountId,Guid.NewGuid(),Now,Now));
            f.Runtime.TradingRuntime.Cache.AddOrder(o);
            await f.Account("""{"feed":"open_orders","order":{"order_id":"901","qty":0.4,"limit_price":50100,"stop_price":49000}}""");
            var update=Assert.IsType<OrderUpdated>(Assert.Single(f.Sink.AllOrderEvents));
            Assert.Equal((.4m,50100m),(update.Quantity.Value,update.Price!.Value.Value));
            o.Apply(update);
            Assert.Equal(OrderStatus.Triggered,o.Status);
        }

        [Theory]
        [InlineData(TimeInForce.Day)]
        [InlineData(TimeInForce.AtTheOpen)]
        [InlineData(TimeInForce.AtTheClose)]
        public async Task Issue3752_Spot_unsupported_lifetime_is_never_translated_to_Gtc(TimeInForce tif)
        {
            using Fixture f = new();
            await f.Instruments.LoadAllAsync(default);
            f.Reply=(_,_)=>KrakenPayloads.AddOrder;
            await f.Submit(f.Orders.Limit(_btc,OrderSide.Buy,Qty(.1m),Px(50000),tif));
            Assert.Empty(f.Calls);
            Assert.IsType<OrderRejected>(Assert.Single(f.Sink.AllOrderEvents));
        }

        [Theory]
        [InlineData("partial_fill", false)]
        [InlineData("edited_by_user", true)]
        public async Task Only_an_edit_message_confirms_unchanged_terms_while_a_futures_amend_is_unanswered(string reason, bool confirms)
        {
            using Fixture f = new(true);
            await f.Instruments.LoadAllAsync(default);
            var o = f.Orders.Limit(_perp, OrderSide.Buy, Qty(.3m), Px(50000));
            TrackedOrders.Accept(o, f.Client.AccountId, "901");
            f.Runtime.TradingRuntime.Cache.AddOrder(o);
            f.Reply = (_, _) =>
            {
                // Arrives before editorder answers: size left and price are still the old ones.
                o.Apply(Assert.IsType<OrderPendingUpdate>(Assert.Single(f.Sink.AllOrderEvents)));
                f.Account($$$"""{"feed":"open_orders","is_cancel":false,"reason":"{{{reason}}}","order":{"order_id":"901","qty":0.2,"filled":0.1,"limit_price":50000}}""").GetAwaiter().GetResult();
                return """{"result":"success","editStatus":{"status":"orderForEditNotFound"}}""";
            };

            await f.Client.ModifyOrderAsync(new ModifyOrder(o.ModuleHostId, _strategy, _perp, o.ClientOrderId, o.VenueOrderId,
                null, new Price(49500m, 0), null, null, Guid.NewGuid(), Now), default);

            Assert.Equal(confirms, f.Sink.AllOrderEvents.OfType<OrderUpdated>().Any());
            Assert.Single(f.Sink.AllOrderEvents.OfType<OrderModifyRejected>());
        }

        [Fact]
        public async Task Issue3754_Kraken_spot_timeout_recovers_the_existing_venue_terms()
        {
            using Fixture f = new();
            await f.Instruments.LoadAllAsync(default);
            var o = f.Add("901");
            f.Reply = (uri,_) => uri.AbsolutePath.EndsWith("AmendOrder",StringComparison.Ordinal)
                ? throw new OperationCanceledException("Synthetic transport timeout")
                : KrakenPayloads.Envelope($"{{\"901\":{SpotOrder("limit","open")}}}");
            await f.Client.ModifyOrderAsync(new ModifyOrder(o.ModuleHostId,_strategy,_btc,o.ClientOrderId,o.VenueOrderId,
                null,Px(91000),null,null,Guid.NewGuid(),Now),default);
            var update=Assert.Single(f.Sink.AllOrderEvents.OfType<OrderUpdated>());
            Assert.Equal(49000m,update.Price!.Value.Value);
            o.Apply(Assert.Single(f.Sink.AllOrderEvents.OfType<OrderPendingUpdate>()));
            o.Apply(update);
            Assert.Equal(OrderStatus.Accepted,o.Status);
        }

        [Fact]
        public async Task Issue3860_Futures_report_requires_both_supplied_ids()
        {
            using Fixture f = new(true);
            await f.Instruments.LoadAllAsync(default);
            f.Reply=(_,_)=>KrakenPayloads.OpenOrders("client-A");
            var valid=Assert.Single(await f.Client.GenerateOrderStatusReportsAsync(_perp,null,null,true,default));
            Assert.Null(await f.Client.GenerateOrderStatusReportAsync(_perp,new ClientOrderId("client-B"),valid.VenueOrderId,default));
            Assert.NotNull(await f.Client.GenerateOrderStatusReportAsync(_perp,valid.ClientOrderId,valid.VenueOrderId,default));
        }

        [Theory]
        [InlineData(TriggerType.LastPrice,"last")]
        [InlineData(TriggerType.IndexPrice,"index")]
        public async Task Issue4065_Spot_stop_selects_the_requested_trigger_reference(TriggerType trigger,string expected)
        {
            using Fixture f = new();
            await f.Instruments.LoadAllAsync(default);
            f.Reply=(_,_)=>KrakenPayloads.AddOrder;
            await f.Submit(f.Orders.StopMarket(_btc,OrderSide.Sell,Qty(.1m),Px(50000),trigger));
            Assert.Contains("trigger="+expected,Assert.Single(f.Calls).Body,StringComparison.Ordinal);
        }

        [Fact]
        public async Task Issue4269_Flat_update_cancels_only_with_the_explicit_removal_flag()
        {
            using Fixture f = new(true);
            await f.Instruments.LoadAllAsync(default);
            f.Add("901");
            await f.Account("""{"feed":"open_orders","order_id":"901","is_cancel":false}""");
            await f.Account("""{"feed":"open_orders","order_id":"901"}""");
            Assert.Empty(f.Sink.AllOrderEvents);
            await f.Account("""{"feed":"open_orders","order_id":"901","is_cancel":true,"reason":"cancelled_by_user"}""");
            Assert.IsType<OrderCanceled>(Assert.Single(f.Sink.AllOrderEvents));
        }

        [Theory]
        [InlineData("canceled")]
        [InlineData("expired")]
        [InlineData("triggered")]
        [InlineData("amended")]
        [InlineData("rejected")]
        public async Task Issue4329_Replayed_terminal_spot_order_does_not_transition_again(string type)
        {
            using Fixture f = new();
            await f.Instruments.LoadAllAsync(default);
            var o=f.Add("901");
            o.Apply(new OrderCanceled(o.ModuleHostId,_strategy,_btc,o.ClientOrderId,o.VenueOrderId,f.Client.AccountId,Guid.NewGuid(),Now,Now));
            await f.Account(Execution(o,type,new {order_qty=.5,limit_price=50000}));
            Assert.Empty(f.Sink.AllOrderEvents);
        }

        [Fact]
        public async Task Issue4386_Futures_full_balance_replaces_omitted_assets_and_normalizes_the_alias()
        {
            using Fixture f = new(true);
            await f.Account("""{"feed":"balances_snapshot","flex_futures":{"currencies":{"ETH":{"quantity":2,"available":1},"BTC":{"quantity":3,"available":3}}}}""");
            await f.Sink.NextAccountStateAsync();
            await f.Account("""{"feed":"balances_snapshot","flex_futures":{"currencies":{"xbt":{"quantity":4,"available":3}}}}""");
            var balance=Assert.Single((await f.Sink.NextAccountStateAsync()).Balances);
            Assert.Equal(("BTC",4m),(balance.Total.Currency.Code,balance.Total.Amount));
        }

        [Fact]
        public async Task Issue4455_Spot_full_balance_replaces_an_omitted_held_currency()
        {
            using Fixture f = new();
            f.Reply=(_,_)=>KrakenPayloads.Envelope("""{"BTC":{"balance":3,"hold_trade":2},"USD":{"balance":20,"hold_trade":5}}""");
            var refresh=OfflineVenue.Delegate<Func<CancellationToken,Task>>(f.Client,"PublishAccountStateAsync");
            await refresh(default);
            Assert.Equal(2,(await f.Sink.NextAccountStateAsync()).Balances.Count);
            f.Reply=(_,_)=>KrakenPayloads.Envelope("""{"USD":{"balance":22,"hold_trade":4}}""");
            await refresh(default);
            var balance=Assert.Single((await f.Sink.NextAccountStateAsync()).Balances);
            Assert.Equal(("USD",18m),(balance.Total.Currency.Code,balance.Free.Amount));
        }

        [Theory]
        [InlineData(TimeInForce.Ioc)]
        [InlineData(TimeInForce.Fok)]
        public async Task Issue4503_Spot_post_only_immediate_limit_is_refused_before_transport(TimeInForce lifetime)
        {
            using Fixture f = new();
            await f.Instruments.LoadAllAsync(default);
            f.Reply=(_,_)=>KrakenPayloads.AddOrder;
            await f.Submit(f.Orders.Limit(_btc,OrderSide.Buy,Qty(.1m),Px(50000),lifetime,postOnly:true));
            Assert.Empty(f.Calls);
            Assert.IsType<OrderRejected>(Assert.Single(f.Sink.AllOrderEvents));
        }

        [Fact]
        public Task Issue4523_Uncached_futures_edit_stays_with_its_requesting_strategy() => AssertEditOwner(true);

        [Fact]
        public Task Issue4317_Uncached_spot_edit_stays_with_its_requesting_strategy() => AssertEditOwner(false);

        private static async Task AssertEditOwner(bool futures)
        {
            using Fixture f = new(futures);
            await f.Instruments.LoadAllAsync(default);
            StrategyId requester = new("request-owner");
            f.Reply=(_,_)=>futures ? KrakenPayloads.EditOrder("notFound") : KrakenPayloads.Error("EOrder:Unknown order");
            await f.Client.ModifyOrderAsync(new ModifyOrder(f.Runtime.Services.ModuleHostId,requester,f.Key,new ClientOrderId("unknown"),
                new VenueOrderId("901"),null,Px(50000),null,null,Guid.NewGuid(),Now),default);
            Assert.Contains(f.Sink.AllOrderEvents,e=>e is OrderPendingUpdate);
            Assert.Contains(f.Sink.AllOrderEvents,e=>e is OrderModifyRejected);
            Assert.All(f.Sink.AllOrderEvents,e=>Assert.Equal(requester,e.StrategyId));
        }

        [Fact]
        public async Task Issue4597_Sparse_spot_amend_keeps_size_and_limit_after_a_partial_fill()
        {
            using Fixture f = new();
            await f.Instruments.LoadAllAsync(default);
            var o=f.Orders.StopLimit(_btc,OrderSide.Buy,Qty(.5m),Px(50000),Px(49000));
            TrackedOrders.PartFill(o,f.Client.AccountId,f.Instruments.Find(_btc)!,.1m);
            f.Runtime.TradingRuntime.Cache.AddOrder(o);
            await f.Account(Execution(o,"amended",new {triggers=new {price=49500}}));
            var update=Assert.IsType<OrderUpdated>(Assert.Single(f.Sink.AllOrderEvents));
            Assert.Equal((.5m,50000m,49500m),(update.Quantity.Value,update.Price!.Value.Value,update.TriggerPrice!.Value.Value));
            o.Apply(update);
            Assert.Equal(.1m,o.FilledQuantity.Value);
        }

        [Fact]
        public async Task Issue4610_Triggered_limit_cannot_expose_an_iceberg_slice()
        {
            using Fixture f = new();
            await f.Instruments.LoadAllAsync(default);
            f.Reply=(_,_)=>KrakenPayloads.AddOrder;
            await f.Submit(f.Orders.StopLimit(_btc,OrderSide.Sell,Qty(10),Px(50000),Px(50100),displayQuantity:Qty(2)));
            Assert.Empty(f.Calls);
            Assert.IsType<OrderRejected>(Assert.Single(f.Sink.AllOrderEvents));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Issue4857_Invalid_fill_does_not_consume_the_id_of_its_correction(bool futures)
        {
            using Fixture f = new(futures);
            await f.Instruments.LoadAllAsync(default);
            var o=f.Add("901");
            foreach(var (qty,px) in new[]{(0m,200m),(.2m,0m),(.2m,200m),(.2m,200m)})
            {
                await f.Account(futures ? JsonSerializer.Serialize(new {feed="fills",fills=new[]{new {order_id="901",fill_id="reported-7",qty,price=px,buy=true}}})
                    : Execution(o,"trade",new {last_qty=qty,last_price=px,exec_id="reported-7",side="buy"}));
            }
            var filled=Assert.IsType<OrderFilled>(Assert.Single(f.Sink.AllOrderEvents));
            Assert.Equal((.2m,200m,"reported-7"),(filled.LastQty.Value,filled.LastPx.Value,filled.TradeId.Value));
        }

        [Fact]
        public async Task Issue5370_A_stop_removal_followed_by_a_fill_does_not_emit_cancellation()
        {
            using Fixture f = new(true);
            await f.Instruments.LoadAllAsync(default);
            f.Add("901");
            await f.Account("""{"feed":"open_orders","order_id":"901","is_cancel":true,"reason":"stop_order_triggered"}""");
            await f.Account("""{"feed":"fills","fills":[{"order_id":"901","fill_id":"F1","qty":0.1,"price":50200,"buy":true}]}""");
            Assert.IsType<OrderFilled>(Assert.Single(f.Sink.AllOrderEvents));
        }

        [Theory]
        [InlineData(4,OrderStatus.PartiallyFilled)]
        [InlineData(0,OrderStatus.Accepted)]
        public async Task Issue5515_Recovered_spot_open_status_reflects_executed_volume(int executed,OrderStatus expected)
        {
            using Fixture f = new();
            await f.Instruments.LoadAllAsync(default);
            string row=SpotOrder("limit","open")[..^1]+$",\"vol_exec\":{executed}}}";
            f.Reply=(_,_)=>KrakenPayloads.Envelope("{\"901\":"+row+"}");
            var status=await f.Client.GenerateOrderStatusReportAsync(_btc,null,new VenueOrderId("901"),default);
            Assert.Equal(expected,status!.OrderStatus);
            Assert.Equal(executed,status.FilledQuantity.Value);
        }

        [Fact]
        public async Task Issue5626_Client_only_lookup_resolves_the_cached_transaction_id()
        {
            using Fixture f = new();
            await f.Instruments.LoadAllAsync(default);
            var o=f.Add("venue-901");
            f.Reply=(_,body)=>body.Contains("txid=venue-901",StringComparison.Ordinal)
                ? KrakenPayloads.Envelope("{\"venue-901\":"+SpotOrder("limit","open")+"}") : KrakenPayloads.Error("EOrder:Unknown order");
            var row=await f.Client.GenerateOrderStatusReportAsync(_btc,o.ClientOrderId,null,default);
            Assert.Contains("txid=venue-901", Assert.Single(f.Calls).Body, StringComparison.Ordinal);
            Assert.NotNull(row);
            Assert.Equal("venue-901", row.VenueOrderId.Value);
        }

        [Fact]
        public async Task Issue3667_Confirmed_Kraken_futures_contract_leverage_reaches_account_state()
        {
            using Fixture f=new(true,leverage:5);
            await f.Instruments.LoadAllAsync(default);
            f.Reply=(_,_)=>"""{"result":"success"}""";
            await OfflineVenue.Delegate<Func<CancellationToken,Task>>(f.Client,"ApplyLeverageAsync")(default);
            await f.Account("""{"feed":"balances_snapshot","flex_futures":{"currencies":{"USD":{"quantity":10,"available":10}}}}""");
            var state = await f.Sink.NextAccountStateAsync();
            Assert.NotNull(state.Leverages);
            Assert.Equal(5m, state.Leverages[_perp]);
        }
    }
}
