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
    private const string ReplacePath = "/api/v3/order/cancelReplace";

    private static Task AmendSpot(BinanceExecRig rig, Order order, Quantity? size = null) =>
        rig.Client.ModifyOrderAsync(new ModifyOrder(order.ModuleHostId, order.StrategyId, order.MarketKey,
            order.ClientOrderId, order.VenueOrderId, size, rig.Px(24900m), null, null, Guid.NewGuid(), TestTradingRuntime.Now), default);

    [Theory]
    [InlineData(409, "SUCCESS", "FAILURE", 28, OrderStatus.Canceled)]
    [InlineData(200, "SUCCESS", "FAILURE", 28, OrderStatus.Canceled)]
    [InlineData(409, "SUCCESS", "NOT_ATTEMPTED", 28, OrderStatus.Canceled)]
    [InlineData(409, "SUCCESS", "FAILURE", 99, OrderStatus.Accepted)]
    [InlineData(400, "FAILURE", "NOT_ATTEMPTED", 28, OrderStatus.Accepted)]
    [InlineData(400, "FAILURE", "FAILURE", 28, OrderStatus.Accepted)]
    [InlineData(200, "FAILURE", "SUCCESS", 28, OrderStatus.Accepted)]
    [InlineData(200, "SUCCESS", "SUCCESS", 28, OrderStatus.Accepted)]
    public async Task Issue2767_Spot_replacement_retires_only_the_confirmed_leg(
        int http, string canceled, string replacement, int returnedId, OrderStatus expected)
    {
        await using BinanceExecRig rig = new(BinanceAccountType.Spot);
        Order order = Build(rig, "limit-gtc");
        TrackedOrders.Accept(order, rig.Client.AccountId, "28");
        var runtime = rig.TradingRuntime.TradingRuntime;
        var venue = order.MarketKey.Venue;
        var cash = new Money(30000m, rig.Instrument.QuoteCurrency);
        runtime.Portfolio.UpdateAccount(new AccountState(rig.Client.AccountId, AccountType.Cash, null, true,
            [new AccountBalance(cash, new Money(0m, cash.Currency), cash)], [], new Dictionary<string, string>(),
            Guid.NewGuid(), TestTradingRuntime.Now, TestTradingRuntime.Now));
        runtime.Cache.AddOrder(order);
        var originalHold = Assert.Single(runtime.Portfolio.BalancesLocked(venue)).Value.Amount;
        Assert.True(originalHold > 0m);
        var next = replacement == "SUCCESS" ? """{"orderId":29}""" : """{"code":-2010,"msg":"new order rejected"}""";
        var data = $$"""
            {"cancelResult":"{{canceled}}","newOrderResult":"{{replacement}}",
             "cancelResponse":{"symbol":"BTCUSDT","orderId":{{returnedId}},"origClientOrderId":"{{order.ClientOrderId.Value}}","status":"CANCELED"},
             "newOrderResponse":{{next}} }
            """;
        rig.Routes.On("POST", ReplacePath, _ => http == 200 ? StubResponse.Json(data) :
            StubResponse.Error(http, $$"""{"code":-2021,"msg":"partial failure","data":{{data}} }"""));

        await AmendSpot(rig, order);
        var events = rig.Sink.AllOrderEvents;
        foreach (var e in events) { order.Apply(e); }
        runtime.Cache.UpdateOrder(order);
        var success = canceled == "SUCCESS" && replacement == "SUCCESS";
        Assert.Equal(expected, order.Status);
        Assert.Equal(success ? "29" : "28", order.VenueOrderId?.Value);
        Assert.Equal(expected == OrderStatus.Accepted, order.IsOpen);
        Assert.Equal(!success, events.Any(e => e is OrderModifyRejected));
        var held = runtime.Portfolio.BalancesLocked(venue);
        if (expected == OrderStatus.Canceled) { Assert.Empty(held); }
        else if (success) { Assert.InRange(Assert.Single(held).Value.Amount, 1m, originalHold - 1m); }
        else { Assert.Equal(originalHold, Assert.Single(held).Value.Amount); }
        var feed = OfflineVenue.Delegate<Func<string, Task>>(rig.Client, "HandleUserMessageAsync");
        await feed("""{"id":0,"status":200,"result":{"subscriptionId":7}}""");
        await feed($$"""{"e":"executionReport","c":"cancel","C":"{{order.ClientOrderId.Value}}","x":"CANCELED","X":"CANCELED","i":28,"E":5000}""");
        Assert.Equal(success ? 0 : 1, rig.Sink.AllOrderEvents.OfType<OrderCanceled>().Count());
    }
}
