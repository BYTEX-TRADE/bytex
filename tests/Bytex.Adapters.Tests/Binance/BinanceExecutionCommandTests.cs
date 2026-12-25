using Bytex.Adapters.Binance;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;

namespace Bytex.Adapters.Tests.Binance;

// Why: this is where an engine order becomes a venue order. Each order type must reach the right endpoint
// with the parameters the Binance API documents (and docs/integrations/binance.md promises), correctly signed,
// and every venue refusal must come back as a rejection event carrying the venue's own message.
public sealed class BinanceExecutionCommandTests
{
    private const string AckJson = """{"symbol":"BTCUSDT","orderId":28,"orderListId":-1,"clientOrderId":"x","transactTime":1507725176595}""";

    private static Order Build(BinanceExecRig rig, string kind)
    {
        MarketKey id = rig.Instrument.Id;
        return kind switch
        {
            "market-buy" => rig.Orders.Market(id, OrderSide.Buy, rig.Qty(0.5m)),
            "market-sell" => rig.Orders.Market(id, OrderSide.Sell, rig.Qty(0.5m)),
            "market-buy-quote-quantity" => rig.Orders.Market(id, OrderSide.Buy, new Quantity(100m, 2), quoteQuantity: true),
            "market-reduce-only" => rig.Orders.Market(id, OrderSide.Sell, rig.Qty(0.5m), reduceOnly: true),
            "limit-gtc" => rig.Orders.Limit(id, OrderSide.Buy, rig.Qty(0.5m), rig.Px(25_000.1m)),
            "limit-ioc" => rig.Orders.Limit(id, OrderSide.Buy, rig.Qty(0.5m), rig.Px(25_000.1m), TimeInForce.Ioc),
            "limit-fok" => rig.Orders.Limit(id, OrderSide.Sell, rig.Qty(0.5m), rig.Px(25_000.1m), TimeInForce.Fok),
            "limit-gtd" => rig.Orders.Limit(id, OrderSide.Buy, rig.Qty(0.5m), rig.Px(25_000.1m), TimeInForce.Gtd, UnixNanos.FromMilliseconds(1_700_003_600_000)),
            "limit-post-only" => rig.Orders.Limit(id, OrderSide.Buy, rig.Qty(0.5m), rig.Px(25_000.1m), postOnly: true),
            "limit-iceberg" => rig.Orders.Limit(id, OrderSide.Buy, rig.Qty(0.5m), rig.Px(25_000.1m), displayQuantity: rig.Qty(0.1m)),
            "stop-market" => rig.Orders.StopMarket(id, OrderSide.Sell, rig.Qty(0.5m), rig.Px(24_000m)),
            "stop-market-mark" => rig.Orders.StopMarket(id, OrderSide.Sell, rig.Qty(0.5m), rig.Px(24_000m), TriggerType.MarkPrice),
            "stop-limit" => rig.Orders.StopLimit(id, OrderSide.Sell, rig.Qty(0.5m), rig.Px(23_990m), rig.Px(24_000m)),
            "market-if-touched" => rig.Orders.MarketIfTouched(id, OrderSide.Sell, rig.Qty(0.5m), rig.Px(26_000m)),
            "limit-if-touched" => rig.Orders.LimitIfTouched(id, OrderSide.Sell, rig.Qty(0.5m), rig.Px(26_010m), rig.Px(26_000m)),
            "trailing-stop" => rig.Orders.TrailingStopMarket(id, OrderSide.Sell, rig.Qty(0.5m), 150m, TrailingOffsetType.BasisPoints, activationPrice: rig.Px(26_000m)),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
        };
    }

    [Theory]
    [InlineData("market-buy", "symbol=BTCUSDT;side=BUY;type=MARKET;quantity=0.5;newOrderRespType=ACK", "price;timeInForce;stopPrice;quoteOrderQty;reduceOnly;workingType")]
    [InlineData("market-sell", "side=SELL;type=MARKET;quantity=0.5", "price;timeInForce")]
    [InlineData("market-buy-quote-quantity", "side=BUY;type=MARKET;quoteOrderQty=100", "quantity;price")]
    [InlineData("limit-gtc", "side=BUY;type=LIMIT;timeInForce=GTC;quantity=0.5;price=25000.1", "stopPrice;icebergQty")]
    [InlineData("limit-ioc", "type=LIMIT;timeInForce=IOC;price=25000.1", "stopPrice")]
    [InlineData("limit-fok", "side=SELL;type=LIMIT;timeInForce=FOK;price=25000.1", "stopPrice")]
    [InlineData("limit-post-only", "type=LIMIT_MAKER;quantity=0.5;price=25000.1", "timeInForce")]
    [InlineData("limit-iceberg", "type=LIMIT;timeInForce=GTC;icebergQty=0.1", "stopPrice")]
    [InlineData("stop-market", "side=SELL;type=STOP_LOSS;quantity=0.5;stopPrice=24000", "price;timeInForce;workingType")]
    [InlineData("stop-limit", "type=STOP_LOSS_LIMIT;price=23990;stopPrice=24000;timeInForce=GTC", "workingType")]
    [InlineData("market-if-touched", "type=TAKE_PROFIT;stopPrice=26000", "price;timeInForce")]
    [InlineData("limit-if-touched", "type=TAKE_PROFIT_LIMIT;price=26010;stopPrice=26000;timeInForce=GTC", "workingType")]
    public async Task Spot_orders_are_posted_to_api_v3_order_with_the_documented_parameters(string kind, string expected, string absent)
    {
        await using BinanceExecRig rig = new(BinanceAccountType.Spot);
        rig.Routes.On("POST", "/api/v3/order", AckJson);
        Order order = Build(rig, kind);

        await rig.SubmitAsync(order);

        RecordedRequest request = Assert.Single(rig.Server.Requests);
        Assert.Equal("POST", request.Method);
        Assert.Equal("/api/v3/order", request.Path);
        Assert.Equal(order.ClientOrderId.Value, request.Query("newClientOrderId"));
        BinanceExecRig.AssertParameters(request, expected, absent);
        BinanceExecRig.AssertSigned(request);
    }

    [Theory]
    [InlineData("market-buy", "symbol=BTCUSDT;side=BUY;type=MARKET;quantity=0.5", "reduceOnly;price;timeInForce;workingType")]
    [InlineData("market-reduce-only", "side=SELL;type=MARKET;quantity=0.5;reduceOnly=true", "price")]
    [InlineData("limit-gtc", "type=LIMIT;timeInForce=GTC;price=25000.1", "stopPrice")]
    [InlineData("limit-post-only", "type=LIMIT;timeInForce=GTX;price=25000.1", "stopPrice")]
    [InlineData("limit-gtd", "type=LIMIT;timeInForce=GTD;goodTillDate=1700003600000", "stopPrice")]
    public async Task Futures_orders_are_posted_to_fapi_v1_order_with_the_documented_parameters(string kind, string expected, string absent)
    {
        await using BinanceExecRig rig = new(BinanceAccountType.UsdMFutures);
        rig.Routes.On("POST", "/fapi/v1/order", AckJson);
        Order order = Build(rig, kind);

        await rig.SubmitAsync(order);

        RecordedRequest request = Assert.Single(rig.Server.Requests);
        Assert.Equal("/fapi/v1/order", request.Path);
        Assert.Equal(order.ClientOrderId.Value, request.Query("newClientOrderId"));
        BinanceExecRig.AssertParameters(request, expected, absent);
        BinanceExecRig.AssertSigned(request);
    }

    private const string AlgoAckJson = """{"algoId":2146760,"clientAlgoId":"x","algoType":"CONDITIONAL","orderType":"STOP_MARKET","symbol":"BTCUSDT","side":"SELL","algoStatus":"NEW"}""";

    // Since 2025-12-09 the USD-margined market takes its conditional orders only on the algo service, and answers
    // -4120 for one sent to /fapi/v1/order. The algo service calls the trigger triggerPrice, the trailing
    // activation activatePrice and the client id clientAlgoId.
    [Theory]
    [InlineData("stop-market", "algoType=CONDITIONAL;type=STOP_MARKET;triggerPrice=24000;workingType=CONTRACT_PRICE;quantity=0.5", "price;timeInForce;stopPrice;newClientOrderId")]
    [InlineData("stop-market-mark", "algoType=CONDITIONAL;type=STOP_MARKET;triggerPrice=24000;workingType=MARK_PRICE", "price;stopPrice")]
    [InlineData("stop-limit", "algoType=CONDITIONAL;type=STOP;price=23990;triggerPrice=24000;timeInForce=GTC;workingType=CONTRACT_PRICE", "stopPrice")]
    [InlineData("market-if-touched", "algoType=CONDITIONAL;type=TAKE_PROFIT_MARKET;triggerPrice=26000;workingType=CONTRACT_PRICE", "price;stopPrice")]
    [InlineData("limit-if-touched", "algoType=CONDITIONAL;type=TAKE_PROFIT;price=26010;triggerPrice=26000;timeInForce=GTC", "stopPrice")]
    [InlineData("trailing-stop", "algoType=CONDITIONAL;type=TRAILING_STOP_MARKET;callbackRate=1.5;activatePrice=26000;quantity=0.5", "price;stopPrice;activationPrice")]
    public async Task Usdm_conditional_orders_are_posted_to_the_algo_order_endpoint(string kind, string expected, string absent)
    {
        await using BinanceExecRig rig = new(BinanceAccountType.UsdMFutures);
        rig.Routes.On("POST", "/fapi/v1/algoOrder", AlgoAckJson);
        Order order = Build(rig, kind);

        await rig.SubmitAsync(order);

        RecordedRequest request = Assert.Single(rig.Server.Requests);
        Assert.Equal("/fapi/v1/algoOrder", request.Path);
        Assert.Equal(order.ClientOrderId.Value, request.Query("clientAlgoId"));
        BinanceExecRig.AssertParameters(request, expected, absent);
        BinanceExecRig.AssertSigned(request);
        Assert.IsType<OrderSubmitted>(Assert.Single(rig.Sink.AllOrderEvents));
    }

    [Fact]
    public async Task An_untriggered_usdm_stop_is_cancelled_on_the_algo_order_endpoint()
    {
        await using BinanceExecRig rig = new(BinanceAccountType.UsdMFutures);
        rig.Routes.On("DELETE", "/fapi/v1/algoOrder", """{"algoId":2146760,"clientAlgoId":"x","code":"200","msg":"success"}""");
        Order order = Build(rig, "stop-market");
        rig.TradingRuntime.TradingRuntime.Cache.AddOrder(order);
        CancelOrder command = new(rig.TradingRuntime.Services.ModuleHostId, BinanceExecRig.Strategy, rig.Instrument.Id, order.ClientOrderId, new VenueOrderId("2146760"), null, Guid.NewGuid(), TestTradingRuntime.Now);

        await rig.Client.CancelOrderAsync(command, CancellationToken.None).WaitAsync(Wait.Timeout);

        RecordedRequest request = Assert.Single(rig.Server.Requests);
        Assert.Equal("DELETE", request.Method);
        Assert.Equal("/fapi/v1/algoOrder", request.Path);
        BinanceExecRig.AssertParameters(request, "clientAlgoId=" + order.ClientOrderId.Value, "origClientOrderId");
        Assert.IsType<OrderPendingCancel>(Assert.Single(rig.Sink.AllOrderEvents));
    }

    private const string CoinMAlgoAckJson = """{"algoId":3100401,"clientAlgoId":"x","algoType":"CONDITIONAL","orderType":"STOP_MARKET","symbol":"BTCUSD_PERP","side":"SELL","algoStatus":"NEW"}""";

    private static Order BuildCoinM(BinanceExecRig rig, string kind)
    {
        MarketKey id = rig.Instrument.Id;
        return kind switch
        {
            "stop-market" => rig.Orders.StopMarket(id, OrderSide.Sell, rig.Qty(2m), rig.Px(24_000m)),
            "stop-limit" => rig.Orders.StopLimit(id, OrderSide.Sell, rig.Qty(2m), rig.Px(23_990m), rig.Px(24_000m)),
            "market-if-touched" => rig.Orders.MarketIfTouched(id, OrderSide.Sell, rig.Qty(2m), rig.Px(26_000m)),
            "limit-if-touched" => rig.Orders.LimitIfTouched(id, OrderSide.Sell, rig.Qty(2m), rig.Px(26_010m), rig.Px(26_000m)),
            "trailing-stop" => rig.Orders.TrailingStopMarket(id, OrderSide.Sell, rig.Qty(2m), 150m, TrailingOffsetType.BasisPoints, activationPrice: rig.Px(26_000m)),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
        };
    }

    // The coin-margined market moved its conditional orders to the algo service too: /dapi/v1/order now answers
    // -4120 for STOP, STOP_MARKET, TAKE_PROFIT, TAKE_PROFIT_MARKET and TRAILING_STOP_MARKET, and the venue sends
    // them to POST /dapi/v1/algoOrder (added 2026-11-27), with the same field names as the USD-margined service.
    [Theory]
    [InlineData("stop-market", "symbol=BTCUSD_PERP;algoType=CONDITIONAL;type=STOP_MARKET;triggerPrice=24000;workingType=CONTRACT_PRICE;quantity=2", "price;timeInForce;stopPrice;newClientOrderId")]
    [InlineData("stop-limit", "algoType=CONDITIONAL;type=STOP;price=23990;triggerPrice=24000;timeInForce=GTC", "stopPrice")]
    [InlineData("market-if-touched", "algoType=CONDITIONAL;type=TAKE_PROFIT_MARKET;triggerPrice=26000", "price;stopPrice")]
    [InlineData("limit-if-touched", "algoType=CONDITIONAL;type=TAKE_PROFIT;price=26010;triggerPrice=26000;timeInForce=GTC", "stopPrice")]
    [InlineData("trailing-stop", "algoType=CONDITIONAL;type=TRAILING_STOP_MARKET;callbackRate=1.5;activatePrice=26000;quantity=2", "price;stopPrice;activationPrice")]
    public async Task Coinm_conditional_orders_are_posted_to_the_algo_order_endpoint(string kind, string expected, string absent)
    {
        await using BinanceExecRig rig = new(BinanceAccountType.CoinMFutures);
        rig.Routes.On("POST", "/dapi/v1/algoOrder", CoinMAlgoAckJson);
        Order order = BuildCoinM(rig, kind);

        await rig.SubmitAsync(order);

        RecordedRequest request = Assert.Single(rig.Server.Requests);
        Assert.Equal("/dapi/v1/algoOrder", request.Path);
        Assert.Equal(order.ClientOrderId.Value, request.Query("clientAlgoId"));
        BinanceExecRig.AssertParameters(request, expected, absent);
        BinanceExecRig.AssertSigned(request);
        Assert.IsType<OrderSubmitted>(Assert.Single(rig.Sink.AllOrderEvents));
    }

    [Fact]
    public async Task An_untriggered_coinm_stop_is_cancelled_on_the_algo_order_endpoint()
    {
        await using BinanceExecRig rig = new(BinanceAccountType.CoinMFutures);
        rig.Routes.On("DELETE", "/dapi/v1/algoOrder", """{"algoId":3100401,"clientAlgoId":"x","code":"200","msg":"success"}""");
        Order order = BuildCoinM(rig, "stop-market");
        rig.TradingRuntime.TradingRuntime.Cache.AddOrder(order);
        CancelOrder command = new(rig.TradingRuntime.Services.ModuleHostId, BinanceExecRig.Strategy, rig.Instrument.Id, order.ClientOrderId, new VenueOrderId("3100401"), null, Guid.NewGuid(), TestTradingRuntime.Now);

        await rig.Client.CancelOrderAsync(command, CancellationToken.None).WaitAsync(Wait.Timeout);

        RecordedRequest request = Assert.Single(rig.Server.Requests);
        Assert.Equal("DELETE", request.Method);
        Assert.Equal("/dapi/v1/algoOrder", request.Path);
        BinanceExecRig.AssertParameters(request, "clientAlgoId=" + order.ClientOrderId.Value, "origClientOrderId");
    }

    [Fact]
    public async Task The_configured_default_trigger_type_selects_the_working_type_of_futures_stops()
    {
        await using BinanceExecRig rig = new(BinanceAccountType.UsdMFutures, TriggerType.MarkPrice);
        rig.Routes.On("POST", "/fapi/v1/algoOrder", AlgoAckJson);

        await rig.SubmitAsync(Build(rig, "stop-market"));

        Assert.Equal("MARK_PRICE", Assert.Single(rig.Server.Requests).Query("workingType"));
    }

    [Fact]
    public async Task A_successful_submission_emits_only_OrderSubmitted_because_acceptance_comes_from_the_user_stream()
    {
        await using BinanceExecRig rig = new(BinanceAccountType.Spot);
        rig.Routes.On("POST", "/api/v3/order", AckJson);
        Order order = Build(rig, "limit-gtc");

        await rig.SubmitAsync(order);

        OrderSubmitted submitted = Assert.IsType<OrderSubmitted>(Assert.Single(rig.Sink.AllOrderEvents));
        Assert.Equal(order.ClientOrderId, submitted.ClientOrderId);
        Assert.Equal(BinanceExecRig.Strategy, submitted.StrategyId);
        Assert.Equal(new AccountId("BINANCE-SPOT"), submitted.AccountId);
    }

    [Theory]
    [InlineData(-2010, "Account has insufficient balance for requested action.")]
    [InlineData(-1013, "Filter failure: NOTIONAL")]
    [InlineData(-2019, "Margin is insufficient.")]
    [InlineData(-1121, "Invalid symbol.")]
    public async Task A_venue_error_becomes_OrderRejected_with_the_venue_message_as_reason(int code, string message)
    {
        await using BinanceExecRig rig = new(BinanceAccountType.Spot);
        rig.Routes.On("POST", "/api/v3/order", _ => StubResponse.Error(400, $"{{\"code\":{code},\"msg\":\"{message}\"}}"));
        Order order = Build(rig, "limit-gtc");

        await rig.SubmitAsync(order);

        Assert.Equal([typeof(OrderSubmitted), typeof(OrderRejected)], rig.Sink.AllOrderEvents.Select(e => e.GetType()));
        OrderRejected rejected = (OrderRejected)rig.Sink.AllOrderEvents[1];
        Assert.Equal(order.ClientOrderId, rejected.ClientOrderId);
        Assert.Equal(message, rejected.Reason);
    }

    [Theory]
    [InlineData(BinanceAccountType.Spot, "/api/v3/order", 503)]
    [InlineData(BinanceAccountType.UsdMFutures, "/fapi/v1/order", 500)]
    [InlineData(BinanceAccountType.CoinMFutures, "/dapi/v1/order", 504)]
    public async Task An_uncertain_placement_is_sent_once_and_awaits_reconciliation(BinanceAccountType type, string path, int status)
    {
        await using BinanceExecRig rig = new(type);
        rig.Routes.On("POST", path, _ => StubResponse.Error(status, """{"code":-1001,"msg":"unknown"}"""));
        Order order = rig.Orders.Limit(rig.Instrument.Id, OrderSide.Buy, rig.Qty(1m), rig.Px(25000m));

        await rig.SubmitAsync(order);

        RecordedRequest only = Assert.Single(rig.Server.RequestsTo(path), r => r.Method == "POST");
        BinanceExecRig.AssertSigned(only);
        order.Apply(Assert.IsType<OrderSubmitted>(Assert.Single(rig.Sink.AllOrderEvents)));
        Assert.Equal(OrderStatus.Submitted, order.Status);
        RecordedRequest query = Assert.Single(rig.Server.RequestsTo(path), r => r.Method == "GET");
        Assert.Equal(only.Query("newClientOrderId"), query.Query("origClientOrderId"));
    }

    [Fact]
    public async Task An_uncertain_placement_can_be_confirmed_by_matching_status_and_fills()
    {
        await using BinanceExecRig rig = new(BinanceAccountType.Spot, brokerId: "x-Test");
        Order order = Build(rig, "limit-gtc");
        rig.Routes.On("POST", rig.OrderPath, _ => StubResponse.Error(503, "{}"))
            .On("GET", rig.OrderPath, request => StubResponse.Json($$"""
                {"symbol":"BTCUSDT","orderId":28,"clientOrderId":"{{request.Query("origClientOrderId")}}","side":"BUY",
                 "type":"LIMIT","price":"25000.1","origQty":"0.5","executedQty":"0","status":"NEW"}
                """))
            .On("GET", "/api/v3/myTrades", "[]");

        await rig.SubmitAsync(order);

        RecordedRequest post = Assert.Single(rig.Server.RequestsTo(rig.OrderPath), r => r.Method == "POST");
        RecordedRequest query = Assert.Single(rig.Server.RequestsTo(rig.OrderPath), r => r.Method == "GET");
        Assert.Equal(post.Query("newClientOrderId"), query.Query("origClientOrderId"));
        Assert.Equal("28", Assert.Single(rig.Server.RequestsTo("/api/v3/myTrades")).Query("orderId"));
        Assert.IsType<OrderSubmitted>(Assert.Single(rig.Sink.AllOrderEvents));
        Assert.Equal(OrderStatus.Accepted, order.Status);
        Assert.Equal(new VenueOrderId("28"), order.VenueOrderId);
    }

    [Fact]
    public async Task An_order_type_the_venue_does_not_offer_is_rejected_locally_without_any_request()
    {
        await using BinanceExecRig rig = new(BinanceAccountType.Spot);
        Order order = Build(rig, "trailing-stop");

        await rig.SubmitAsync(order);

        OrderRejected rejected = Assert.IsType<OrderRejected>(Assert.Single(rig.Sink.AllOrderEvents));
        Assert.Contains("TrailingStopMarket", rejected.Reason);
        Assert.Empty(rig.Server.Requests);
    }

    /// <summary>
    /// <b>A trailing offset this venue cannot express is refused rather than sent as the wrong unit.</b> It trails by
    /// a percentage - callbackRate - and by nothing else. A basis-point offset is that figure in other units and
    /// converts exactly; a price offset does not, and there is no reference price here to turn one into the other
    /// without inventing it.
    ///
    /// <para>
    /// It used to send the number unconverted, so "trail 500 behind" arrived as "trail 500 percent", was clamped to
    /// this venue's ceiling and accepted - an order that trailed by something nobody asked for, with a fill price to
    /// match. Refused locally, before any request, so there is nothing at the venue to undo.
    /// </para>
    /// </summary>
    [Fact]
    public async Task A_trailing_offset_given_as_a_price_is_refused_rather_than_sent_as_a_percentage()
    {
        await using BinanceExecRig rig = new(BinanceAccountType.UsdMFutures);
        Order order = rig.Orders.TrailingStopMarket(
            rig.Instrument.Id, OrderSide.Sell, rig.Qty(0.5m), 500m, TrailingOffsetType.Price, activationPrice: rig.Px(26_000m));

        await rig.SubmitAsync(order);

        OrderRejected rejected = Assert.IsType<OrderRejected>(rig.Sink.AllOrderEvents.Last());
        Assert.Contains("percentage", rejected.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("basis points", rejected.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(rig.Server.Requests);
    }

    /// <summary>And the unit it can express still goes through, converted: 150 basis points is 1.5 percent.</summary>
    [Fact]
    public async Task A_trailing_offset_in_basis_points_is_sent_as_the_percentage_it_equals()
    {
        await using BinanceExecRig rig = new(BinanceAccountType.UsdMFutures);
        rig.Routes.On("POST", "/fapi/v1/algoOrder", AlgoAckJson);
        Order order = rig.Orders.TrailingStopMarket(
            rig.Instrument.Id, OrderSide.Sell, rig.Qty(0.5m), 150m, TrailingOffsetType.BasisPoints, activationPrice: rig.Px(26_000m));

        await rig.SubmitAsync(order);

        Assert.Equal("1.5", rig.Server.RequestsTo("/fapi/v1/algoOrder").Last().Query("callbackRate"));
    }

    [Fact]
    public async Task An_order_for_an_instrument_the_client_does_not_know_is_rejected_locally()
    {
        await using BinanceExecRig rig = new(BinanceAccountType.Spot);
        Order order = rig.Orders.Market(MarketKey.Parse("bx-market:v2/BINANCE/DOGEUSDT"), OrderSide.Buy, new Quantity(10m, 0));

        await rig.SubmitAsync(order);

        OrderRejected rejected = Assert.IsType<OrderRejected>(Assert.Single(rig.Sink.AllOrderEvents));
        Assert.Contains("bx-market:v2/BINANCE/DOGEUSDT", rejected.Reason);
        Assert.Empty(rig.Server.Requests);
    }

    [Theory]
    [InlineData(BinanceAccountType.Spot, "/api/v3/order")]
    [InlineData(BinanceAccountType.UsdMFutures, "/fapi/v1/order")]
    public async Task Cancel_deletes_the_order_by_raw_symbol_and_original_client_order_id(BinanceAccountType type, string path)
    {
        await using BinanceExecRig rig = new(type);
        rig.Routes.On("DELETE", path, AckJson);
        CancelOrder command = new(rig.TradingRuntime.Services.ModuleHostId, BinanceExecRig.Strategy, rig.Instrument.Id, new ClientOrderId("O-1"), new VenueOrderId("28"), null, Guid.NewGuid(), TestTradingRuntime.Now);

        await rig.Client.CancelOrderAsync(command, CancellationToken.None).WaitAsync(Wait.Timeout);

        RecordedRequest request = Assert.Single(rig.Server.Requests);
        Assert.Equal("DELETE", request.Method);
        Assert.Equal(path, request.Path);
        BinanceExecRig.AssertParameters(request, "symbol=BTCUSDT;origClientOrderId=O-1", string.Empty);
        BinanceExecRig.AssertSigned(request);
        OrderPendingCancel pending = Assert.IsType<OrderPendingCancel>(Assert.Single(rig.Sink.AllOrderEvents));
        Assert.Equal(new VenueOrderId("28"), pending.VenueOrderId);
    }

    [Fact]
    public async Task A_refused_cancel_becomes_OrderCancelRejected_with_the_venue_message()
    {
        await using BinanceExecRig rig = new(BinanceAccountType.Spot);
        rig.Routes.On("DELETE", "/api/v3/order", _ => StubResponse.Error(400, "{\"code\":-2011,\"msg\":\"Unknown order sent.\"}"));
        CancelOrder command = new(rig.TradingRuntime.Services.ModuleHostId, BinanceExecRig.Strategy, rig.Instrument.Id, new ClientOrderId("O-1"), null, null, Guid.NewGuid(), TestTradingRuntime.Now);

        await rig.Client.CancelOrderAsync(command, CancellationToken.None).WaitAsync(Wait.Timeout);

        Assert.Equal([typeof(OrderPendingCancel), typeof(OrderCancelRejected)], rig.Sink.AllOrderEvents.Select(e => e.GetType()));
        Assert.Equal("Unknown order sent.", ((OrderCancelRejected)rig.Sink.AllOrderEvents[1]).Reason);
    }

    [Theory]
    [InlineData(BinanceAccountType.Spot, "/api/v3/openOrders")]
    [InlineData(BinanceAccountType.UsdMFutures, "/fapi/v1/allOpenOrders")]
    public async Task Cancel_all_uses_the_venue_endpoint_for_the_whole_symbol(BinanceAccountType type, string path)
    {
        await using BinanceExecRig rig = new(type);
        rig.Routes.On("DELETE", path, "[]");
        CancelAllOrders command = new(rig.TradingRuntime.Services.ModuleHostId, BinanceExecRig.Strategy, rig.Instrument.Id, null, null, Guid.NewGuid(), TestTradingRuntime.Now);

        await rig.Client.CancelAllOrdersAsync(command, CancellationToken.None).WaitAsync(Wait.Timeout);

        RecordedRequest request = Assert.Single(rig.Server.Requests);
        Assert.Equal("DELETE", request.Method);
        Assert.Equal(path, request.Path);
        Assert.Equal("BTCUSDT", request.Query("symbol"));
        BinanceExecRig.AssertSigned(request);
    }

    [Theory]
    [InlineData(BinanceAccountType.Spot, null, "0.3")]
    [InlineData(BinanceAccountType.Spot, "0.75", "0.55")]
    [InlineData(BinanceAccountType.Spot, "0.2", null)]
    [InlineData(BinanceAccountType.UsdMFutures, "0.75", "0.75")]
    public async Task A_replacement_only_rests_the_unfilled_quantity_while_an_in_place_amend_uses_the_total(
        BinanceAccountType type, string? total, string? expected)
    {
        await using BinanceExecRig rig = new(type);
        bool spot = type == BinanceAccountType.Spot;
        string path = spot ? "/api/v3/order/cancelReplace" : "/fapi/v1/order";
        rig.Routes.On(spot ? "POST" : "PUT", path, AckJson);
        Order order = Build(rig, "limit-gtc");
        TrackedOrders.PartFill(order, rig.Client.AccountId, rig.Instrument, 0.2m);
        rig.TradingRuntime.TradingRuntime.Cache.AddOrder(order);
        Quantity? size = total is null ? null : rig.Qty(decimal.Parse(total, System.Globalization.CultureInfo.InvariantCulture));

        await rig.Client.ModifyOrderAsync(new ModifyOrder(order.ModuleHostId, order.StrategyId, order.MarketKey,
            order.ClientOrderId, order.VenueOrderId, size, rig.Px(24900m), null, null, Guid.NewGuid(), TestTradingRuntime.Now),
            CancellationToken.None).WaitAsync(Wait.Timeout);

        if (expected is null)
        {
            Assert.Empty(rig.Server.RequestsTo(path));
            Assert.IsType<OrderModifyRejected>(Assert.Single(rig.Sink.AllOrderEvents));
            return;
        }

        BinanceExecRig.AssertParameters(Assert.Single(rig.Server.RequestsTo(path)), "quantity=" + expected, string.Empty);
        OrderUpdated update = Assert.IsType<OrderUpdated>(rig.Sink.AllOrderEvents.Last());
        Assert.Equal(size ?? order.Quantity, update.Quantity);
    }

    [Fact]
    public async Task Spot_modification_is_a_cancel_replace_that_keeps_the_client_order_id()
    {
        await using BinanceExecRig rig = new(BinanceAccountType.Spot);
        rig.Routes.On("POST", "/api/v3/order/cancelReplace", "{\"cancelResult\":\"SUCCESS\",\"newOrderResult\":\"SUCCESS\"}");
        Order order = Build(rig, "limit-gtc");
        rig.TradingRuntime.TradingRuntime.Cache.AddOrder(order);
        ModifyOrder command = new(rig.TradingRuntime.Services.ModuleHostId, BinanceExecRig.Strategy, order.MarketKey, order.ClientOrderId, new VenueOrderId("28"), null, rig.Px(24_900m), null, null, Guid.NewGuid(), TestTradingRuntime.Now);

        await rig.Client.ModifyOrderAsync(command, CancellationToken.None).WaitAsync(Wait.Timeout);

        RecordedRequest request = Assert.Single(rig.Server.Requests);
        Assert.Equal("POST", request.Method);
        BinanceExecRig.AssertParameters(request, $"symbol=BTCUSDT;side=BUY;type=LIMIT;cancelReplaceMode=STOP_ON_FAILURE;cancelOrigClientOrderId={order.ClientOrderId};newClientOrderId={order.ClientOrderId};timeInForce=GTC;quantity=0.5;price=24900", string.Empty);
        BinanceExecRig.AssertSigned(request);
        Assert.Equal([typeof(OrderPendingUpdate), typeof(OrderUpdated)], rig.Sink.AllOrderEvents.Select(e => e.GetType()));
        OrderUpdated updated = (OrderUpdated)rig.Sink.AllOrderEvents[1];
        Assert.Equal(0.5m, updated.Quantity.Value); // unchanged quantity is carried over
        Assert.Equal(24_900m, updated.Price!.Value.Value);
    }

    [Fact]
    public async Task Futures_modification_is_a_put_on_the_order_endpoint()
    {
        await using BinanceExecRig rig = new(BinanceAccountType.UsdMFutures);
        rig.Routes.On("PUT", "/fapi/v1/order", AckJson);
        Order order = Build(rig, "limit-gtc");
        rig.TradingRuntime.TradingRuntime.Cache.AddOrder(order);
        ModifyOrder command = new(rig.TradingRuntime.Services.ModuleHostId, BinanceExecRig.Strategy, order.MarketKey, order.ClientOrderId, null, rig.Qty(0.75m), rig.Px(24_900m), null, null, Guid.NewGuid(), TestTradingRuntime.Now);

        await rig.Client.ModifyOrderAsync(command, CancellationToken.None).WaitAsync(Wait.Timeout);

        RecordedRequest request = Assert.Single(rig.Server.Requests);
        Assert.Equal("PUT", request.Method);
        BinanceExecRig.AssertParameters(request, $"symbol=BTCUSDT;origClientOrderId={order.ClientOrderId};side=BUY;quantity=0.75;price=24900", string.Empty);
        BinanceExecRig.AssertSigned(request);
        Assert.Equal(0.75m, ((OrderUpdated)rig.Sink.AllOrderEvents[1]).Quantity.Value);
    }

    [Fact]
    public async Task Modifying_anything_but_a_limit_order_is_refused_locally()
    {
        await using BinanceExecRig rig = new(BinanceAccountType.Spot);
        Order order = Build(rig, "stop-market");
        rig.TradingRuntime.TradingRuntime.Cache.AddOrder(order);
        ModifyOrder command = new(rig.TradingRuntime.Services.ModuleHostId, BinanceExecRig.Strategy, order.MarketKey, order.ClientOrderId, null, null, null, rig.Px(23_000m), null, Guid.NewGuid(), TestTradingRuntime.Now);

        await rig.Client.ModifyOrderAsync(command, CancellationToken.None).WaitAsync(Wait.Timeout);

        OrderModifyRejected rejected = Assert.IsType<OrderModifyRejected>(Assert.Single(rig.Sink.AllOrderEvents));
        Assert.Contains("limit", rejected.Reason);
        Assert.Empty(rig.Server.Requests);
    }

    [Fact]
    public async Task A_refused_modification_becomes_OrderModifyRejected_with_the_venue_message()
    {
        await using BinanceExecRig rig = new(BinanceAccountType.UsdMFutures);
        rig.Routes.On("PUT", "/fapi/v1/order", _ => StubResponse.Error(400, "{\"code\":-5027,\"msg\":\"No need to modify the order.\"}"));
        Order order = Build(rig, "limit-gtc");
        rig.TradingRuntime.TradingRuntime.Cache.AddOrder(order);
        ModifyOrder command = new(rig.TradingRuntime.Services.ModuleHostId, BinanceExecRig.Strategy, order.MarketKey, order.ClientOrderId, null, null, rig.Px(25_000.1m), null, null, Guid.NewGuid(), TestTradingRuntime.Now);

        await rig.Client.ModifyOrderAsync(command, CancellationToken.None).WaitAsync(Wait.Timeout);

        Assert.Equal([typeof(OrderPendingUpdate), typeof(OrderModifyRejected)], rig.Sink.AllOrderEvents.Select(e => e.GetType()));
        Assert.Equal("No need to modify the order.", ((OrderModifyRejected)rig.Sink.AllOrderEvents[1]).Reason);
    }

    [Theory]
    [InlineData(BinanceAccountType.Spot, "BINANCE-SPOT", AccountType.Cash)]
    [InlineData(BinanceAccountType.UsdMFutures, "BINANCE-USDMFUTURES", AccountType.Margin)]
    public async Task The_account_identity_follows_the_account_type(BinanceAccountType type, string accountId, AccountType accountType)
    {
        await using BinanceExecRig rig = new(type);

        Assert.Equal(new AccountId(accountId), rig.Client.AccountId);
        Assert.Equal(accountType, rig.Client.AccountType);
        Assert.Equal(new Venue("BINANCE"), rig.Client.Venue);
        Assert.Equal(OmsType.Netting, rig.Client.OmsType);
    }
}
