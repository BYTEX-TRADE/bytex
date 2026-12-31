using System.Globalization;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;

namespace Bytex.Adapters.Tests.Bitget;

public sealed partial class BitgetExecutionClientTests
{
    [Fact]
    public async Task A_spot_close_of_a_held_position_is_sent_as_an_ordinary_sell()
    {
        await using Rig rig = await new Rig().ConnectAsync();
        var holding = CashHolding.Open(rig.TradingRuntime, rig.Definition, rig.Client.AccountId, _strategy, 0.5m);

        // What Strategy.ClosePosition submits: a reduce-only market order for the whole holding.
        await rig.SubmitAsync(rig.Orders.Market(rig.Instrument, OrderSide.Sell, holding.Quantity, reduceOnly: true));

        Assert.DoesNotContain(rig.Sink.AllOrderEvents, e => e is OrderRejected);
        using var body = rig.LastBody(SpotPlaceOrder);
        Assert.Equal("sell", body.RootElement.GetProperty("side").GetString());
        Assert.Equal(0.5m, decimal.Parse(body.RootElement.GetProperty("size").GetString()!, CultureInfo.InvariantCulture));
        Assert.False(body.RootElement.TryGetProperty("reduceOnly", out _));
    }

    [Fact]
    public async Task A_spot_exit_cannot_be_replaced_past_the_holding()
    {
        await using Rig rig = await new Rig().ConnectAsync();
        CashHolding.Open(rig.TradingRuntime, rig.Definition, rig.Client.AccountId, _strategy, 0.5m);
        var exit = rig.Orders.Limit(rig.Instrument, OrderSide.Sell, rig.Qty(0.5m), rig.At(100m), reduceOnly: true);
        rig.TradingRuntime.TradingRuntime.Cache.AddOrder(exit);
        TrackedOrders.Accept(exit, rig.Client.AccountId, "1");

        await rig.Client.ModifyOrderAsync(new ModifyOrder(exit.ModuleHostId, exit.StrategyId, exit.MarketKey, exit.ClientOrderId,
            exit.VenueOrderId, rig.Qty(0.6m), null, null, null, Guid.NewGuid(), TestTradingRuntime.Now), CancellationToken.None);

        Assert.IsType<OrderModifyRejected>(Assert.Single(rig.Sink.AllOrderEvents));
        Assert.Empty(rig.Server.RequestsTo(SpotCancelReplace));
    }
}
