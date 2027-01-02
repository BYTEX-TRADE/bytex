using Bytex.Adapters.Binance;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;

namespace Bytex.Adapters.Tests.Binance;

public sealed partial class BinanceExecutionCommandTests
{
    private static Order Conditional(BinanceExecRig rig, string type)
    {
        MarketKey id = rig.Instrument.Id;
        Quantity size = rig.Qty(2m);
        return type switch
        {
            "STOP_MARKET" => rig.Orders.StopMarket(id, OrderSide.Sell, size, rig.Px(24000m), TriggerType.MarkPrice),
            "STOP" => rig.Orders.StopLimit(id, OrderSide.Sell, size, rig.Px(23900m), rig.Px(24000m)),
            "TAKE_PROFIT_MARKET" => rig.Orders.MarketIfTouched(id, OrderSide.Sell, size, rig.Px(26000m)),
            "TAKE_PROFIT" => rig.Orders.LimitIfTouched(id, OrderSide.Sell, size, rig.Px(26050m), rig.Px(26000m)),
            "TRAILING_STOP_MARKET" => rig.Orders.TrailingStopMarket(id, OrderSide.Sell, size, 125m, TrailingOffsetType.BasisPoints, activationPrice: rig.Px(26000m)),
            _ => throw new ArgumentOutOfRangeException(nameof(type)),
        };
    }

    [Theory]
    [InlineData("STOP_MARKET")]
    [InlineData("STOP")]
    [InlineData("TAKE_PROFIT_MARKET")]
    [InlineData("TAKE_PROFIT")]
    [InlineData("TRAILING_STOP_MARKET")]
    public Task Issue3469_UsdM_conditionals_route_the_entire_order_lifecycle(string type) =>
        CheckConditionalAsync(BinanceAccountType.UsdMFutures, "/fapi/v1", type);

    [Theory]
    [InlineData("STOP_MARKET")]
    [InlineData("STOP")]
    [InlineData("TAKE_PROFIT_MARKET")]
    [InlineData("TAKE_PROFIT")]
    [InlineData("TRAILING_STOP_MARKET")]
    public Task Issue5355_CoinM_conditionals_route_the_entire_order_lifecycle(string type) =>
        CheckConditionalAsync(BinanceAccountType.CoinMFutures, "/dapi/v1", type);

    private static async Task CheckConditionalAsync(BinanceAccountType family, string prefix, string type)
    {
        await using BinanceExecRig rig = new(family, brokerId: "bx-");
        Order order = Conditional(rig, type);
        string symbol = rig.Instrument.RawSymbol.Value;
        string client = "bx-" + order.ClientOrderId.Value;
        string path = prefix + "/algoOrder";
        bool trailing = type == "TRAILING_STOP_MARKET";
        string trigger = type.StartsWith("STOP", StringComparison.Ordinal) ? "24000" : "26000";
        string reply = $$"""
            {"algoId":42,"clientAlgoId":"{{client}}","orderType":"{{type}}","algoType":"CONDITIONAL","algoStatus":"NEW",
             "symbol":"{{symbol}}","quantity":"2","side":"SELL","timeInForce":"GTC","triggerPrice":"{{(trailing ? "0" : trigger)}}",
             "actualOrderId":"","workingType":"MARK_PRICE","createTime":100,"updateTime":200,"callbackRate":"1.25"}
            """;
        rig.Routes.On("POST", path, reply).On("GET", path, reply).On("DELETE", path, """{"algoId":42,"code":"200","msg":"success"}""")
            .On("GET", prefix + "/openOrders", "[]").On("GET", prefix + "/openAlgoOrders", "[" + reply + "]")
            .On("GET", prefix + "/allOrders", "[]").On("GET", prefix + "/allAlgoOrders", "[" + reply + "]");
        await rig.SubmitAsync(order);
        RecordedRequest post = Assert.Single(rig.Server.Requests);
        Assert.Equal(path, post.Path);
        Assert.Equal("POST", post.Method);
        BinanceExecRig.AssertSigned(post);
        BinanceExecRig.AssertParameters(post, $"type={type};algoType=CONDITIONAL;symbol={symbol};clientAlgoId={client};quantity=2",
            "stopPrice;activationPrice;newClientOrderId");
        if (trailing) { BinanceExecRig.AssertParameters(post, "activatePrice=26000;callbackRate=1.25", "triggerPrice"); }
        else { BinanceExecRig.AssertParameters(post, "triggerPrice=" + trigger, ""); }
        foreach (var e in rig.Sink.AllOrderEvents) { order.Apply(e); }
        var feed = OfflineVenue.Delegate<Func<string, Task>>(rig.Client, "HandleUserMessageAsync");
        await feed($$$"""{"e":"ALGO_UPDATE","E":201,"o":{"s":"{{{symbol}}}","caid":"{{{client}}}","aid":42,"X":"NEW"}}""");
        order.Apply(Assert.Single(rig.Sink.AllOrderEvents.OfType<OrderAccepted>()));
        var report = await rig.Client.GenerateOrderStatusReportAsync(order.MarketKey, order.ClientOrderId, order.VenueOrderId, default);
        Assert.NotNull(report);
        Assert.Equal(order.Type, report.OrderType);
        Assert.Equal(order.ClientOrderId, report.ClientOrderId);
        Assert.Equal(order.VenueOrderId, report.VenueOrderId);
        Assert.Equal(OrderStatus.Accepted, report.OrderStatus);
        Assert.Equal("42", Assert.Single(rig.Server.RequestsTo(path), req => req.Method == "GET").Query("algoId"));
        foreach (bool open in new[] { true, false })
        {
            var listed = Assert.Single(await rig.Client.GenerateOrderStatusReportsAsync(order.MarketKey, null, null, open, default));
            Assert.Equal(report.VenueOrderId, listed.VenueOrderId);
        }
        await rig.Client.CancelOrderAsync(new CancelOrder(order.ModuleHostId, order.StrategyId, order.MarketKey,
            order.ClientOrderId, order.VenueOrderId, null, Guid.NewGuid(), TestTradingRuntime.Now), default);
        var cancel = Assert.Single(rig.Server.RequestsTo(path), req => req.Method == "DELETE");
        BinanceExecRig.AssertSigned(cancel);
        BinanceExecRig.AssertParameters(cancel, "algoId=42", "orderId;origClientOrderId;symbol");
        await feed($$$"""{"e":"ALGO_UPDATE","E":202,"o":{"s":"{{{symbol}}}","caid":"{{{client}}}","aid":42,"X":"CANCELED"}}""");
        Assert.Equal(order.VenueOrderId, Assert.Single(rig.Sink.AllOrderEvents.OfType<OrderCanceled>()).VenueOrderId);
        Assert.Empty(rig.Server.RequestsTo(prefix + "/order"));
    }

    [Theory]
    [InlineData(BinanceAccountType.UsdMFutures, "/fapi/v1", "FILLED", OrderStatus.Filled)]
    [InlineData(BinanceAccountType.CoinMFutures, "/dapi/v1", "CANCELED", OrderStatus.Canceled)]
    public async Task Issue3469_Issue5355_Finished_parent_requires_child_evidence(
        BinanceAccountType family, string prefix, string final, OrderStatus expected)
    {
        await using BinanceExecRig rig = new(family);
        Order order = Conditional(rig, "STOP");
        string symbol = rig.Instrument.RawSymbol.Value;
        string client = order.ClientOrderId.Value;
        string path = prefix + "/algoOrder";
        string parent = $$"""
            {"symbol":"{{symbol}}","algoId":42,"clientAlgoId":"{{client}}","orderType":"STOP",
             "algoStatus":"FINISHED","actualOrderId":"42","actualQty":"2","algoType":"CONDITIONAL"}
            """;
        string child = $$"""
            {"symbol":"{{symbol}}","orderId":42,"clientOrderId":"child","type":"LIMIT","status":"{{final}}",
             "price":"23900","side":"SELL","origQty":"2","executedQty":"{{(final == "FILLED" ? "2" : "0")}}","time":200}
            """;
        rig.Routes.On("GET", path, parent).On("GET", prefix + "/order", child);
        rig.TradingRuntime.TradingRuntime.Cache.AddOrder(order);
        var report = await rig.Client.GenerateOrderStatusReportAsync(order.MarketKey, order.ClientOrderId, null, default);
        Assert.NotNull(report);
        Assert.Equal(expected, report.OrderStatus);
        Assert.Equal(order.ClientOrderId, report.ClientOrderId);
        Assert.Equal(order.Type, report.OrderType);
        Assert.Equal(final == "FILLED" ? 2m : 0m, report.FilledQuantity.Value);
        Assert.Equal(client, Assert.Single(rig.Server.RequestsTo(path)).Query("clientAlgoId"));
        Assert.Equal("42", Assert.Single(rig.Server.RequestsTo(prefix + "/order")).Query("orderId"));
        rig.Routes.On("GET", prefix + "/allOrders", "[" + child + "]")
            .On("GET", prefix + "/allAlgoOrders", "[" + parent + "]");
        var linked = Assert.Single(await rig.Client.GenerateOrderStatusReportsAsync(order.MarketKey, null, null, false, default));
        Assert.Equal(expected, linked.OrderStatus);
        Assert.Equal(order.ClientOrderId, linked.ClientOrderId);
        Assert.Equal(order.Type, linked.OrderType);
        Assert.Single(rig.Server.RequestsTo(prefix + "/order"));
    }

    [Theory]
    [InlineData(BinanceAccountType.UsdMFutures, "/fapi/v1")]
    [InlineData(BinanceAccountType.CoinMFutures, "/dapi/v1")]
    public async Task Issue3469_Issue5355_Triggered_child_is_an_ordinary_order_even_with_the_same_number(
        BinanceAccountType family, string prefix)
    {
        await using BinanceExecRig rig = new(family);
        Order order = Conditional(rig, "STOP");
        string symbol = rig.Instrument.RawSymbol.Value;
        string client = order.ClientOrderId.Value;
        rig.Routes.On("POST", prefix + "/algoOrder", """{"algoId":42}""")
            .On("DELETE", prefix + "/order", """{"orderId":42}""");
        await rig.SubmitAsync(order);
        order.Apply(Assert.Single(rig.Sink.AllOrderEvents));
        var feed = OfflineVenue.Delegate<Func<string, Task>>(rig.Client, "HandleUserMessageAsync");
        string Update(string state) => $$$"""
            {"e":"ALGO_UPDATE","E":201,"o":{"s":"{{{symbol}}}","caid":"{{{client}}}","aid":42,"ai":"42","X":"{{{state}}}"}}
            """;
        await feed(Update("NEW"));
        order.Apply(Assert.Single(rig.Sink.AllOrderEvents.OfType<OrderAccepted>()));
        var parent = order.VenueOrderId;
        await feed(Update("TRIGGERED"));
        await feed(Update("FINISHED"));
        order.Apply(Assert.Single(rig.Sink.AllOrderEvents.OfType<OrderTriggered>()));
        Assert.True(order.IsOpen);
        Assert.NotEqual(parent, order.VenueOrderId);
        await rig.Client.CancelOrderAsync(new CancelOrder(order.ModuleHostId, order.StrategyId, order.MarketKey,
            order.ClientOrderId, family == BinanceAccountType.UsdMFutures ? order.VenueOrderId : null,
            null, Guid.NewGuid(), TestTradingRuntime.Now), default);
        var cancel = Assert.Single(rig.Server.RequestsTo(prefix + "/order"));
        BinanceExecRig.AssertParameters(cancel, $"orderId=42;symbol={symbol}", "algoId;clientAlgoId");
        await feed($$$"""
            {"e":"ORDER_TRADE_UPDATE","E":204,"o":{"s":"{{{symbol}}}","c":"child","i":42,"x":"CANCELED","X":"CANCELED"}}
            """);
        Assert.Equal(order.VenueOrderId, Assert.Single(rig.Sink.AllOrderEvents.OfType<OrderCanceled>()).VenueOrderId);
    }

    [Theory]
    [InlineData(BinanceAccountType.UsdMFutures, "/fapi/v1")]
    [InlineData(BinanceAccountType.CoinMFutures, "/dapi/v1")]
    public async Task Issue3469_Issue5355_Uncertain_placement_is_queried_once_by_the_parent_client_id(
        BinanceAccountType family, string prefix)
    {
        await using BinanceExecRig rig = new(family);
        Order order = Conditional(rig, "STOP_MARKET");
        string path = prefix + "/algoOrder";
        rig.Routes.On("POST", path, _ => StubResponse.Error(503, """{"code":-1001,"msg":"unconfirmed"}"""))
            .On("GET", path, $$"""
                {"symbol":"{{rig.Instrument.RawSymbol.Value}}","algoId":42,"clientAlgoId":"{{order.ClientOrderId.Value}}",
                 "orderType":"STOP_MARKET","side":"SELL","quantity":"2","algoStatus":"NEW","createTime":100}
                """);
        await rig.SubmitAsync(order);
        Assert.Collection(rig.Server.Requests,
            post => Assert.Equal("POST", post.Method),
            lookup =>
            {
                Assert.Equal("GET", lookup.Method);
                Assert.Equal(path, lookup.Path);
                Assert.Equal(order.ClientOrderId.Value, lookup.Query("clientAlgoId"));
            });
        Assert.DoesNotContain(rig.Sink.AllOrderEvents, e => e is OrderRejected);
    }

    [Theory]
    [InlineData(BinanceAccountType.UsdMFutures, "REJECTED", OrderStatus.Rejected)]
    [InlineData(BinanceAccountType.CoinMFutures, "EXPIRED", OrderStatus.Expired)]
    public async Task Issue3469_Issue5355_Terminal_parent_cannot_reopen_or_match_another_symbol(
        BinanceAccountType family, string state, OrderStatus expected)
    {
        await using BinanceExecRig rig = new(family);
        Order order = Conditional(rig, "STOP");
        rig.TradingRuntime.TradingRuntime.Cache.AddOrder(order);
        var now = TestTradingRuntime.Now;
        order.Apply(new OrderSubmitted(order.ModuleHostId, order.StrategyId, order.MarketKey,
            order.ClientOrderId, rig.Client.AccountId, Guid.NewGuid(), now, now));
        var feed = OfflineVenue.Delegate<Func<string, Task>>(rig.Client, "HandleUserMessageAsync");
        string Update(string symbol, string status) => $$$"""
            {"e":"ALGO_UPDATE","E":201,"o":{"s":"{{{symbol}}}","caid":"{{{order.ClientOrderId.Value}}}","aid":42,"X":"{{{status}}}","rm":"margin refused"}}
            """;
        await feed(Update("OTHER", state));
        Assert.Empty(rig.Sink.AllOrderEvents);
        await feed(Update(rig.Instrument.RawSymbol.Value, "NEW"));
        order.Apply(Assert.Single(rig.Sink.AllOrderEvents));
        await feed(Update(rig.Instrument.RawSymbol.Value, state));
        await feed(Update(rig.Instrument.RawSymbol.Value, state));
        await feed(Update(rig.Instrument.RawSymbol.Value, "NEW"));
        order.Apply(Assert.Single(rig.Sink.AllOrderEvents.Skip(1)));
        Assert.Equal(expected, order.Status);
    }
}
