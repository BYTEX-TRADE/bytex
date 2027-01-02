using Bytex.Core.Model;
using Bytex.Core.Model.Events;

namespace Bytex.Adapters.Tests.Binance;

public sealed partial class BinanceRecordedTests
{
    [Theory]
    [InlineData("DECREMENT", "NEW")]
    [InlineData("TRANSFER", "PARTIALLY_FILLED")]
    public async Task Issue3046_Active_prevention_decrements_once_and_the_remainder_can_still_fill(string mode, string status)
    {
        using Fixture f = new();
        var order = f.Add();
        await Admit(f);
        string Prevention(string amount) => $$"""
            {"e":"executionReport","s":"BTCUSDT","E":1001,"c":"tracked","i":28,"x":"TRADE_PREVENTION","X":"{{status}}",
             "V":"{{mode}}","q":"1.0","A":"{{amount}}","B":"0.1"}
            """;
        await f.Account(Prevention("0.3"));
        await f.Account(Prevention("0.3"));
        await f.Account(Prevention("0.1"));
        order.Apply(Assert.IsType<OrderUpdated>(Assert.Single(f.Sink.AllOrderEvents)));
        Assert.True(order.IsOpen);
        Assert.Equal(0.7m, order.Quantity.Value);
        Assert.Equal(0m, order.FilledQuantity.Value);
        f.Reply = _ => """
            {"symbol":"BTCUSDT","orderId":28,"clientOrderId":"tracked","status":"NEW","side":"BUY","type":"LIMIT",
             "origQty":"1.0","executedQty":"0","preventedQuantity":"0.3","price":"100"}
            """;
        var report = await f.Client.GenerateOrderStatusReportAsync(order.MarketKey, order.ClientOrderId, order.VenueOrderId, default);
        Assert.Equal(0.7m, report!.Quantity.Value);
        await f.Account("""
            {"e":"executionReport","s":"BTCUSDT","E":1002,"c":"tracked","i":28,"x":"TRADE","X":"FILLED",
             "o":"LIMIT","S":"BUY","l":"0.7","L":"100.0","t":71,"m":true}
            """);
        order.Apply(Assert.Single(f.Sink.AllOrderEvents.OfType<OrderFilled>()));
        Assert.Equal(OrderStatus.Filled, order.Status);
    }

    [Fact]
    public async Task Issue3046_Active_prevention_does_not_swallow_a_later_real_expiry()
    {
        using Fixture f = new();
        f.Add();
        await Admit(f);
        await f.Account(Event("TRADE_PREVENTION", 28));
        Assert.Empty(f.Sink.AllOrderEvents);
        await f.Account(Event("TRADE_PREVENTION", 28, "EXPIRED_IN_MATCH"));
        await f.Account(Event("EXPIRED", 28, "EXPIRED_IN_MATCH"));
        Assert.IsType<OrderCanceled>(Assert.Single(f.Sink.AllOrderEvents));
    }
}
