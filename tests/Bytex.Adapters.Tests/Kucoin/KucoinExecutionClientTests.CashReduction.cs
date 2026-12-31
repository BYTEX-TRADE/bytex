using System.Globalization;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;

namespace Bytex.Adapters.Tests.Kucoin;

public sealed partial class KucoinExecutionClientTests
{
    [Fact]
    public async Task A_spot_close_of_a_held_position_is_sent_as_an_ordinary_sell()
    {
        await using Rig rig = await new Rig().ConnectAsync();
        rig.Routes.On("POST", "/api/v1/hf/orders", KucoinPayloads.Envelope("""{"orderId":"1","clientOid":"x"}"""));
        var holding = CashHolding.Open(rig.TradingRuntime, rig.Instrument, rig.Client.AccountId, Rig.Strategy, 1m);

        // What Strategy.ClosePosition submits: a reduce-only market order for the whole holding.
        await rig.SubmitAsync(rig.Track(rig.Orders.Market(rig.Instrument.Id, OrderSide.Sell, holding.Quantity, reduceOnly: true)));

        Assert.DoesNotContain(rig.Sink.AllOrderEvents, e => e is OrderRejected);
        var body = rig.Body("/api/v1/hf/orders");
        Assert.Equal("sell", body.GetProperty("side").GetString());
        Assert.Equal(1m, decimal.Parse(body.GetProperty("size").GetString()!, CultureInfo.InvariantCulture));
        Assert.False(body.TryGetProperty("reduceOnly", out _));
    }

    [Fact]
    public async Task A_spot_exit_cannot_be_amended_past_the_holding()
    {
        await using Rig rig = await new Rig().ConnectAsync();
        CashHolding.Open(rig.TradingRuntime, rig.Instrument, rig.Client.AccountId, Rig.Strategy, 1m);
        var exit = rig.Track(rig.Orders.Limit(rig.Instrument.Id, OrderSide.Sell, rig.Qty(1m), rig.Px(100m), reduceOnly: true));
        TrackedOrders.Accept(exit, rig.Client.AccountId, "9");

        await rig.Client.ModifyOrderAsync(new ModifyOrder(exit.ModuleHostId, exit.StrategyId, exit.MarketKey, exit.ClientOrderId,
            exit.VenueOrderId, rig.Qty(2m), null, null, null, Guid.NewGuid(), TestTradingRuntime.Now), CancellationToken.None);

        Assert.IsType<OrderModifyRejected>(Assert.Single(rig.Sink.AllOrderEvents));
        Assert.Empty(rig.Server.RequestsTo("/api/v1/hf/orders/alter"));
    }
}
