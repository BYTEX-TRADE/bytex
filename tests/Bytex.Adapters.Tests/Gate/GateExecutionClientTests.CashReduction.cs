using Bytex.Adapters.Gate;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;

namespace Bytex.Adapters.Tests.Gate;

public sealed partial class GateExecutionClientTests
{
    [Fact]
    public async Task A_spot_close_of_a_held_position_is_sent_as_an_ordinary_sell()
    {
        await using Rig rig = await new Rig(GateProductType.Spot).ConnectAsync();
        var holding = CashHolding.Open(rig.TradingRuntime, rig.Traded, rig.Client.AccountId, Rig.Strategy, 0.05m);

        // What Strategy.ClosePosition submits: a reduce-only market order for the whole holding.
        await rig.SubmitAsync(rig.Track(rig.Orders.Market(rig.Traded.Id, OrderSide.Sell, holding.Quantity, reduceOnly: true)));

        Assert.DoesNotContain(rig.Sink.AllOrderEvents, e => e is OrderRejected or OrderDenied);
        var body = rig.Body(rig.Prefix + "/orders");
        Assert.Equal("sell", body.GetProperty("side").GetString());
        Assert.Equal(0.05m, decimal.Parse(body.GetProperty("amount").GetString()!, System.Globalization.CultureInfo.InvariantCulture));
        Assert.False(body.TryGetProperty("reduce_only", out _));
    }

    [Fact]
    public async Task A_spot_exit_cannot_be_amended_past_the_holding()
    {
        await using Rig rig = await new Rig(GateProductType.Spot).ConnectAsync();
        CashHolding.Open(rig.TradingRuntime, rig.Traded, rig.Client.AccountId, Rig.Strategy, 0.05m);
        var exit = rig.Track(rig.Orders.Limit(rig.Traded.Id, OrderSide.Sell, rig.Qty(0.05m), rig.Px(100m), reduceOnly: true));
        TrackedOrders.Accept(exit, rig.Client.AccountId, "1");

        await rig.Client.ModifyOrderAsync(new ModifyOrder(exit.ModuleHostId, exit.StrategyId, exit.MarketKey, exit.ClientOrderId,
            exit.VenueOrderId, rig.Qty(0.06m), null, null, null, Guid.NewGuid(), TestTradingRuntime.Now), CancellationToken.None);

        Assert.IsType<OrderModifyRejected>(Assert.Single(rig.Sink.AllOrderEvents));
        Assert.Empty(rig.Server.RequestsTo(rig.Prefix + "/orders/1"));
    }
}
