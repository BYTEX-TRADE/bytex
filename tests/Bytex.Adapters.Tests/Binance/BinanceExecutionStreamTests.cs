using Bytex.Adapters.Binance;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;

namespace Bytex.Adapters.Tests.Binance;

// Why: fills and cancels arrive only on the user data stream. If an execution report is mapped to the wrong
// order, side, price or commission, the engine's positions and balances drift away from the venue's.
// Payloads follow the documented executionReport / ORDER_TRADE_UPDATE / account update shapes.
public sealed class BinanceExecutionStreamTests
{
    private const string SpotAccount = """
        {"makerCommission":15,"takerCommission":15,"canTrade":true,"updateTime":123456789,"accountType":"SPOT",
         "balances":[{"asset":"BTC","free":"1.50000000","locked":"0.50000000"},{"asset":"USDT","free":"1000.00000000","locked":"0.00000000"},{"asset":"LTC","free":"0.00000000","locked":"0.00000000"}]}
        """;

    private const string FuturesBalance = """
        [{"accountAlias":"SgsR","asset":"USDT","balance":"122607.35137903","crossWalletBalance":"23.72469206","crossUnPnl":"0.00000000","availableBalance":"120000.35137903","maxWithdrawAmount":"23.72469206","marginAvailable":true,"updateTime":1617939110373}]
        """;

    private static string ExecutionReport(string clientId, string originalClientId, string execType, string status, string lastQty = "0.00000000", string lastPx = "0.00000000", string reject = "NONE") => $$"""
        {"e":"executionReport","E":1499405658658,"s":"BTCUSDT","c":"{{clientId}}","S":"BUY","o":"LIMIT","f":"GTC","q":"1.00000000","p":"25000.10","P":"0.00000000","F":"0.00000000","g":-1,"C":"{{originalClientId}}","x":"{{execType}}","X":"{{status}}","r":"{{reject}}","i":4293153,"l":"{{lastQty}}","z":"{{lastQty}}","L":"{{lastPx}}","n":"0.00012500","N":"BNB","T":1499405658657,"t":77,"I":8641984,"w":true,"m":true,"M":false,"O":1499405658657,"Z":"0.00000000","Y":"0.00000000","Q":"0.00000000"}
        """;

    [Fact]
    public async Task Connecting_publishes_the_rest_account_snapshot_and_opens_a_signed_spot_subscription()
    {
        await using BinanceExecRig rig = new(BinanceAccountType.Spot);

        WsSession session = await rig.ConnectAsync(SpotAccount, "listen-key-1");

        AccountState state = await rig.Sink.NextAccountStateAsync();
        Assert.Equal("/ws-api/v3", session.Path);
        Assert.Equal(new AccountId("BINANCE-SPOT"), state.AccountId);
        Assert.True(state.Reported);
        Assert.Equal(["BTC", "USDT", "LTC"], state.Balances.Select(b => b.Currency.Code));
        Assert.Equal(0m, state.Balances[2].Total.Amount);
        AccountBalance btc = state.Balances[0];
        Assert.Equal(2.0m, btc.Total.Amount);
        Assert.Equal(0.5m, btc.Locked.Amount);
        Assert.Equal(1.5m, btc.Free.Amount);
        BinanceExecRig.AssertSigned(Assert.Single(rig.Server.RequestsTo("/api/v3/account")));
        Assert.Empty(rig.Server.RequestsTo("/api/v3/userDataStream"));
        Assert.True(rig.Client.IsConnected);
    }

    [Fact]
    public async Task Futures_connect_uses_the_fapi_balance_and_listen_key_endpoints()
    {
        await using BinanceExecRig rig = new(BinanceAccountType.UsdMFutures);

        WsSession session = await rig.ConnectAsync(FuturesBalance, "futures-key");

        AccountState state = await rig.Sink.NextAccountStateAsync();
        Assert.Equal("/private/ws/futures-key", session.Path);
        AccountBalance usdt = Assert.Single(state.Balances);
        Assert.Equal(122_607.35137903m, usdt.Total.Amount);
        Assert.Equal(120_000.35137903m, usdt.Free.Amount);
        Assert.Single(rig.Server.RequestsTo("/fapi/v2/balance"));
        Assert.Single(rig.Server.RequestsTo("/fapi/v1/listenKey"));
    }

    [Fact]
    public async Task A_NEW_execution_report_accepts_the_cached_order_under_its_own_strategy_with_the_venue_order_id()
    {
        await using BinanceExecRig rig = new(BinanceAccountType.Spot);
        WsSession session = await rig.ConnectAsync(SpotAccount);
        LimitOrder order = rig.Orders.Limit(rig.Instrument.Id, OrderSide.Buy, rig.Qty(1m), rig.Px(25_000.10m));
        rig.TradingRuntime.TradingRuntime.Cache.AddOrder(order);

        string frame = ExecutionReport(order.ClientOrderId.Value, string.Empty, "NEW", "NEW");
        await session.SendTextAsync("{\"subscriptionId\":0,\"event\":" + frame + "}");

        OrderAccepted accepted = await rig.Sink.NextOrderEventAsync<OrderAccepted>();
        Assert.Equal(order.ClientOrderId, accepted.ClientOrderId);
        Assert.Equal(new VenueOrderId("4293153"), accepted.VenueOrderId);
        Assert.Equal(BinanceExecRig.Strategy, accepted.StrategyId);
        Assert.Equal(rig.Instrument.Id, accepted.MarketKey);
        Assert.Equal(1_499_405_658_658_000_000L, accepted.EventTime.Value);
        Assert.Equal(TestTradingRuntime.Now, accepted.CreatedTime);
    }

    /// <summary>
    /// An execution for an order this node never placed is ignored.
    ///
    /// <para>
    /// This used to be reported under a made-up "EXTERNAL" strategy, which the engine drops with a warning about an
    /// order it has never seen - so all the attribution ever produced was a log line about somebody else's order,
    /// and a claiming strategy never got it either, because a stream handler bypasses the external order claims
    /// that reconciliation honours.
    /// </para>
    ///
    /// <para>
    /// Proved by the order of two messages on ONE socket rather than by waiting for nothing to happen: the stray is
    /// sent first, so an acceptance that names our order can only mean the stray was dropped rather than that it
    /// was merely slower.
    /// </para>
    /// </summary>
    [Fact]
    public async Task An_execution_for_an_order_this_node_never_placed_is_ignored()
    {
        await using BinanceExecRig rig = new(BinanceAccountType.Spot);
        WsSession session = await rig.ConnectAsync(SpotAccount);
        LimitOrder ours = rig.Placed("O-1");

        // Somebody else's order on the same account: placed by hand at the venue, or by another node on the key.
        await session.SendTextAsync(ExecutionReport("web_order_1", string.Empty, "NEW", "NEW"));
        await session.SendTextAsync(ExecutionReport(ours.ClientOrderId.Value, string.Empty, "NEW", "NEW"));

        OrderAccepted accepted = await rig.Sink.NextOrderEventAsync<OrderAccepted>();
        Assert.Equal(ours.ClientOrderId, accepted.ClientOrderId);
        Assert.Equal(BinanceExecRig.Strategy, accepted.StrategyId);
        Assert.DoesNotContain(rig.Sink.AllOrderEvents, e => e.ClientOrderId == new ClientOrderId("web_order_1"));
        Assert.All(rig.Sink.AllOrderEvents, e => Assert.NotEqual(StrategyId.External, e.StrategyId));
    }

    [Fact]
    public async Task A_TRADE_execution_report_becomes_a_fill_with_last_quantity_price_commission_and_liquidity()
    {
        await using BinanceExecRig rig = new(BinanceAccountType.Spot);
        WsSession session = await rig.ConnectAsync(SpotAccount);
        rig.Placed("O-1");

        await session.SendTextAsync(ExecutionReport("O-1", string.Empty, "TRADE", "PARTIALLY_FILLED", "0.40000000", "25000.05"));

        OrderFilled fill = await rig.Sink.NextOrderEventAsync<OrderFilled>();
        Assert.Equal(new ClientOrderId("O-1"), fill.ClientOrderId);
        Assert.Equal(new VenueOrderId("4293153"), fill.VenueOrderId);
        Assert.Equal(new TradeId("77"), fill.TradeId);
        Assert.Equal(OrderSide.Buy, fill.OrderSide);
        Assert.Equal(OrderType.Limit, fill.OrderType);
        Assert.Equal(new Quantity(0.4m, 5), fill.LastQty);
        Assert.Equal(new Price(25_000.05m, 2), fill.LastPx);
        Assert.Equal("USDT", fill.Currency.Code);
        Assert.Equal(0.000125m, fill.Commission.Amount);
        Assert.Equal("BNB", fill.Commission.Currency.Code);
        Assert.Equal(LiquiditySide.Maker, fill.LiquiditySide);
        Assert.Equal(1_499_405_658_657_000_000L, fill.EventTime.Value); // transaction time "T"
    }

    [Fact]
    public async Task A_REJECTED_execution_report_carries_the_venue_reject_reason()
    {
        await using BinanceExecRig rig = new(BinanceAccountType.Spot);
        WsSession session = await rig.ConnectAsync(SpotAccount);
        rig.Placed("O-1");

        await session.SendTextAsync(ExecutionReport("O-1", string.Empty, "REJECTED", "REJECTED", reject: "INSUFFICIENT_BALANCE"));

        OrderRejected rejected = await rig.Sink.NextOrderEventAsync<OrderRejected>();
        Assert.Equal("INSUFFICIENT_BALANCE", rejected.Reason);
    }

    [Fact]
    public async Task An_EXPIRED_report_for_a_resting_order_becomes_OrderExpired()
    {
        await using BinanceExecRig rig = new(BinanceAccountType.Spot);
        WsSession session = await rig.ConnectAsync(SpotAccount);
        rig.Placed("O-1");

        await session.SendTextAsync(ExecutionReport("O-1", string.Empty, "EXPIRED", "EXPIRED"));

        OrderExpired expired = await rig.Sink.NextOrderEventAsync<OrderExpired>();
        Assert.Equal(new ClientOrderId("O-1"), expired.ClientOrderId);
    }

    [Fact]
    public async Task A_spot_cancel_confirmation_is_applied_to_the_original_order_named_in_field_C()
    {
        await using BinanceExecRig rig = new(BinanceAccountType.Spot);
        WsSession session = await rig.ConnectAsync(SpotAccount);
        LimitOrder order = rig.Orders.Limit(rig.Instrument.Id, OrderSide.Buy, rig.Qty(1m), rig.Px(25_000.10m));
        rig.TradingRuntime.TradingRuntime.Cache.AddOrder(order);

        await session.SendTextAsync(ExecutionReport("cancel_request_abc", order.ClientOrderId.Value, "CANCELED", "CANCELED"));

        OrderCanceled canceled = await rig.Sink.NextOrderEventAsync<OrderCanceled>();
        Assert.Equal(order.ClientOrderId, canceled.ClientOrderId);
        Assert.Equal(BinanceExecRig.Strategy, canceled.StrategyId);
    }

    [Fact]
    public async Task A_spot_balance_update_reports_total_as_free_plus_locked_at_the_venue_event_time()
    {
        await using BinanceExecRig rig = new(BinanceAccountType.Spot);
        WsSession session = await rig.ConnectAsync(SpotAccount);
        await rig.Sink.NextAccountStateAsync(); // REST snapshot

        await session.SendTextAsync("""{"e":"outboundAccountPosition","E":1564034571105,"u":1564034571073,"B":[{"a":"ETH","f":"10000.000000","l":"250.500000"}]}""");

        AccountState state = await rig.Sink.NextAccountStateAsync();
        AccountBalance eth = Assert.Single(state.Balances);
        Assert.Equal("ETH", eth.Currency.Code);
        Assert.Equal(10_250.5m, eth.Total.Amount);
        Assert.Equal(250.5m, eth.Locked.Amount);
        Assert.Equal(10_000m, eth.Free.Amount);
        Assert.Equal(1_564_034_571_105_000_000L, state.EventTime.Value);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_futures_amendment_is_deduplicated_by_modifyId_in_either_arrival_order(bool restFirst)
    {
        await using BinanceExecRig rig = new(BinanceAccountType.UsdMFutures);
        var session = await rig.ConnectAsync(FuturesBalance);
        var order = rig.Orders.Limit(rig.Instrument.Id, OrderSide.Buy, rig.Qty(0.25m), rig.Px(25000m),
            clientOrderId: new ClientOrderId("O-7"));
        TrackedOrders.Accept(order, rig.Client.AccountId, "8886774");
        rig.TradingRuntime.TradingRuntime.Cache.AddOrder(order);

        TaskCompletionSource<string> seenModifyId = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ManualResetEventSlim releasePut = new(initialState: restFirst);
        rig.Routes.On("PUT", "/fapi/v1/order", r =>
        {
            string? id = r.Query("modifyId");
            Assert.False(string.IsNullOrEmpty(id));
            seenModifyId.TrySetResult(id!);
            if (!releasePut.Wait(Wait.Timeout)) { throw new TimeoutException(); }
            return StubResponse.Json("""
                {"symbol":"BTCUSDT","orderId":8886774,"clientOrderId":"O-7","status":"NEW","side":"BUY",
                 "type":"LIMIT","origQty":"0.250","price":"24900","executedQty":"0","updateTime":1700000001000}
                """);
        }).On("DELETE", "/fapi/v1/order", """
            {"symbol":"BTCUSDT","orderId":8886774,"clientOrderId":"O-7","status":"CANCELED","updateTime":1700000001100}
            """);

        Task modify = rig.Client.ModifyOrderAsync(new ModifyOrder(order.ModuleHostId, order.StrategyId, order.MarketKey,
            order.ClientOrderId, order.VenueOrderId, null, rig.Px(24900m), null, null, Guid.NewGuid(), TestTradingRuntime.Now),
            CancellationToken.None);

        string modifyId = await seenModifyId.Task.WaitAsync(Wait.Timeout);
        order.Apply(await rig.Sink.NextOrderEventAsync<OrderPendingUpdate>());

        string amendmentFrame = $$"""
            {"e":"ORDER_TRADE_UPDATE","E":1700000001003,"T":1700000001000,"o":{
              "s":"BTCUSDT","c":"O-7","i":8886774,"S":"BUY","o":"LIMIT","q":"0.250","p":"24900",
              "x":"AMENDMENT","X":"NEW","T":1700000001000,"M":"{{modifyId}}"} }
            """;

        if (restFirst)
        {
            await modify.WaitAsync(Wait.Timeout);
            order.Apply(await rig.Sink.NextOrderEventAsync<OrderUpdated>());

            await rig.Client.CancelOrderAsync(new CancelOrder(order.ModuleHostId, order.StrategyId, order.MarketKey,
                order.ClientOrderId, order.VenueOrderId, null, Guid.NewGuid(), TestTradingRuntime.Now), CancellationToken.None);
            order.Apply(await rig.Sink.NextOrderEventAsync<OrderPendingCancel>());

            await session.SendTextAsync(amendmentFrame);
        }
        else
        {
            try
            {
                await session.SendTextAsync(amendmentFrame);
                order.Apply(await rig.Sink.NextOrderEventAsync<OrderUpdated>());
            }
            finally
            {
                releasePut.Set();
            }

            await modify.WaitAsync(Wait.Timeout);
            await rig.Client.CancelOrderAsync(new CancelOrder(order.ModuleHostId, order.StrategyId, order.MarketKey,
                order.ClientOrderId, order.VenueOrderId, null, Guid.NewGuid(), TestTradingRuntime.Now), CancellationToken.None);
            order.Apply(await rig.Sink.NextOrderEventAsync<OrderPendingCancel>());
        }

        await session.SendTextAsync("""
            {"e":"ORDER_TRADE_UPDATE","E":1700000001102,"T":1700000001100,"o":{
              "s":"BTCUSDT","c":"O-7","i":8886774,"S":"BUY","o":"LIMIT","q":"0.250","p":"24900",
              "x":"CANCELED","X":"CANCELED","T":1700000001100}}
            """);

        order.Apply(Assert.IsType<OrderCanceled>(await rig.Sink.NextOrderEventAsync()));
        Assert.Equal(OrderStatus.Canceled, order.Status);
        Assert.Single(rig.Sink.AllOrderEvents.OfType<OrderUpdated>());
    }

    [Fact]
    public async Task Distinct_futures_amendments_with_matching_terms_and_timestamp_are_both_published()
    {
        await using BinanceExecRig rig = new(BinanceAccountType.UsdMFutures);
        var session = await rig.ConnectAsync(FuturesBalance);
        var order = rig.Orders.Limit(rig.Instrument.Id, OrderSide.Buy, rig.Qty(0.25m), rig.Px(25000m),
            clientOrderId: new ClientOrderId("O-8"));
        TrackedOrders.Accept(order, rig.Client.AccountId, "8886775");
        rig.TradingRuntime.TradingRuntime.Cache.AddOrder(order);

        List<string> sentIds = [];
        rig.Routes.On("PUT", "/fapi/v1/order", r =>
        {
            sentIds.Add(r.Query("modifyId")!);
            return StubResponse.Json("""
                {"symbol":"BTCUSDT","orderId":8886775,"clientOrderId":"O-8","status":"NEW","side":"BUY",
                 "type":"LIMIT","origQty":"0.250","price":"24900","executedQty":"0","updateTime":1700000001000}
                """);
        });

        await rig.Client.ModifyOrderAsync(new ModifyOrder(order.ModuleHostId, order.StrategyId, order.MarketKey,
            order.ClientOrderId, order.VenueOrderId, null, rig.Px(24900m), null, null, Guid.NewGuid(), TestTradingRuntime.Now),
            CancellationToken.None);
        order.Apply(await rig.Sink.NextOrderEventAsync<OrderPendingUpdate>());
        order.Apply(await rig.Sink.NextOrderEventAsync<OrderUpdated>());

        await rig.Client.ModifyOrderAsync(new ModifyOrder(order.ModuleHostId, order.StrategyId, order.MarketKey,
            order.ClientOrderId, order.VenueOrderId, null, rig.Px(24900m), null, null, Guid.NewGuid(), TestTradingRuntime.Now),
            CancellationToken.None);
        order.Apply(await rig.Sink.NextOrderEventAsync<OrderPendingUpdate>());
        order.Apply(await rig.Sink.NextOrderEventAsync<OrderUpdated>());

        Assert.Equal(2, sentIds.Count);
        Assert.NotEqual(sentIds[0], sentIds[1]);

        // Echoes for both local edits are suppressed, while an external edit without our modifyId still publishes.
        await session.SendTextAsync($$"""
            {"e":"ORDER_TRADE_UPDATE","E":1700000001001,"T":1700000001000,"o":{
              "s":"BTCUSDT","c":"O-8","i":8886775,"S":"BUY","o":"LIMIT","q":"0.250","p":"24900",
              "x":"AMENDMENT","X":"NEW","T":1700000001000,"M":"{{sentIds[0]}}"} }
            """);
        await session.SendTextAsync($$"""
            {"e":"ORDER_TRADE_UPDATE","E":1700000001002,"T":1700000001000,"o":{
              "s":"BTCUSDT","c":"O-8","i":8886775,"S":"BUY","o":"LIMIT","q":"0.250","p":"24900",
              "x":"AMENDMENT","X":"NEW","T":1700000001000,"M":"{{sentIds[1]}}"} }
            """);
        await session.SendTextAsync("""
            {"e":"ORDER_TRADE_UPDATE","E":1700000001003,"T":1700000001000,"o":{
              "s":"BTCUSDT","c":"O-8","i":8886775,"S":"BUY","o":"LIMIT","q":"0.250","p":"24900",
              "x":"AMENDMENT","X":"NEW","T":1700000001000}}
            """);

        order.Apply(await rig.Sink.NextOrderEventAsync<OrderUpdated>());
        Assert.Equal(3, rig.Sink.AllOrderEvents.OfType<OrderUpdated>().Count());
    }

    [Fact]
    public async Task A_futures_ORDER_TRADE_UPDATE_fill_is_read_from_the_nested_order_object()
    {
        await using BinanceExecRig rig = new(BinanceAccountType.UsdMFutures);
        WsSession session = await rig.ConnectAsync(FuturesBalance);
        rig.Placed("O-7");

        await session.SendTextAsync("""
            {"e":"ORDER_TRADE_UPDATE","E":1568879465651,"T":1568879465650,"o":{"s":"BTCUSDT","c":"O-7","S":"SELL","o":"MARKET","f":"GTC","q":"0.250","p":"0","ap":"25000.5","sp":"0","x":"TRADE","X":"FILLED","i":8886774,"l":"0.250","z":"0.250","L":"25000.5","N":"USDT","n":"3.12506","T":1568879465650,"t":5541,"b":"0","a":"0","m":false,"R":true,"wt":"CONTRACT_PRICE","ot":"MARKET","ps":"BOTH","cp":false,"rp":"12.5"}}
            """);

        OrderFilled fill = await rig.Sink.NextOrderEventAsync<OrderFilled>();
        Assert.Equal(MarketKey.Parse("bx-market:v2/BINANCE/BTCUSDT-PERP"), fill.MarketKey);
        Assert.Equal(new ClientOrderId("O-7"), fill.ClientOrderId);
        Assert.Equal(new VenueOrderId("8886774"), fill.VenueOrderId);
        Assert.Equal(OrderSide.Sell, fill.OrderSide);
        Assert.Equal(OrderType.Market, fill.OrderType);
        Assert.Equal(new Quantity(0.25m, 3), fill.LastQty);
        Assert.Equal(new Price(25_000.5m, 1), fill.LastPx);
        Assert.Equal(new Money(3.12506m, Currencies.USDT), fill.Commission);
        Assert.Equal(LiquiditySide.Taker, fill.LiquiditySide);
        Assert.Equal(new AccountId("BINANCE-USDMFUTURES"), fill.AccountId);
        Assert.Equal(1_568_879_465_650_000_000L, fill.EventTime.Value);
    }

    [Fact]
    public async Task A_futures_TAKE_PROFIT_fill_is_reported_as_LimitIfTouched()
    {
        await using BinanceExecRig rig = new(BinanceAccountType.UsdMFutures);
        WsSession session = await rig.ConnectAsync(FuturesBalance);
        rig.Placed("O-8");

        await session.SendTextAsync("""
            {"e":"ORDER_TRADE_UPDATE","E":1568879465651,"T":1568879465650,"o":{"s":"BTCUSDT","c":"O-8","S":"SELL","o":"TAKE_PROFIT","f":"GTC","q":"0.250","p":"26000.0","ap":"26000.0","sp":"25990.0","x":"TRADE","X":"FILLED","i":8886775,"l":"0.250","z":"0.250","L":"26000.0","N":"USDT","n":"1.30000","T":1568879465650,"t":5542,"b":"0","a":"0","m":true,"R":true,"wt":"CONTRACT_PRICE","ot":"TAKE_PROFIT","ps":"BOTH","cp":false,"rp":"0"}}
            """);

        OrderFilled fill = await rig.Sink.NextOrderEventAsync<OrderFilled>();
        Assert.Equal(new ClientOrderId("O-8"), fill.ClientOrderId);
        Assert.Equal(OrderType.LimitIfTouched, fill.OrderType);
        Assert.Equal(LiquiditySide.Maker, fill.LiquiditySide);
    }

    [Fact]
    public async Task A_futures_ACCOUNT_UPDATE_reports_the_wallet_balance()
    {
        await using BinanceExecRig rig = new(BinanceAccountType.UsdMFutures);
        WsSession session = await rig.ConnectAsync(FuturesBalance);
        await rig.Sink.NextAccountStateAsync(); // REST snapshot

        await session.SendTextAsync("""
            {"e":"ACCOUNT_UPDATE","E":1564745798939,"T":1564745798938,"a":{"m":"ORDER","B":[{"a":"USDT","wb":"122624.12345678","cw":"100.12345678","bc":"50.12345678"}],"P":[]}}
            """);

        AccountState state = await rig.Sink.NextAccountStateAsync();
        AccountBalance usdt = Assert.Single(state.Balances);
        Assert.Equal(122_624.12345678m, usdt.Total.Amount);
        Assert.Equal(1_564_745_798_939_000_000L, state.EventTime.Value);
    }

    [Fact]
    public async Task An_expired_futures_listen_key_is_replaced_and_the_stream_is_reopened_on_the_new_key()
    {
        await using BinanceExecRig rig = new(BinanceAccountType.UsdMFutures);
        WsSession first = await rig.ConnectAsync(FuturesBalance, "listen-key-1", "listen-key-2");
        await first.SendTextAsync("""{"e":"listenKeyExpired","E":1576653824250,"listenKey":"listen-key-1"}""");
        WsSession second = await rig.Server.NextSessionAsync();

        Assert.Equal("/private/ws/listen-key-1", first.Path);
        Assert.Equal("/private/ws/listen-key-2", second.Path);
    }

    [Theory]
    [InlineData(BinanceAccountType.Spot)]
    [InlineData(BinanceAccountType.UsdMFutures)]
    public async Task Disconnect_closes_only_a_futures_listen_key(BinanceAccountType type)
    {
        await using BinanceExecRig rig = new(type);
        await rig.ConnectAsync(type == BinanceAccountType.Spot ? SpotAccount : FuturesBalance);
        await rig.Client.DisconnectAsync(CancellationToken.None).WaitAsync(Wait.Timeout);
        Assert.Empty(rig.Server.RequestsTo("/api/v3/userDataStream"));
        if (type != BinanceAccountType.Spot)
        {
            Assert.Single(rig.Server.RequestsTo("/fapi/v1/listenKey"), r => r.Method == "DELETE");
        }
        Assert.False(rig.Client.IsConnected);
    }
}
