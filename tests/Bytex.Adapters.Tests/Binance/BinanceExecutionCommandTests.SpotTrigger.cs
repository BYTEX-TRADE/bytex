using Bytex.Adapters.Binance;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Events;

namespace Bytex.Adapters.Tests.Binance;

public sealed partial class BinanceExecutionCommandTests
{
    [Theory]
    [InlineData(TriggerType.BidAsk)]
    [InlineData(TriggerType.MarkPrice)]
    [InlineData(TriggerType.IndexPrice)]
    public async Task A_spot_stop_on_a_reference_spot_cannot_watch_is_not_sent_as_last(TriggerType reference)
    {
        await using BinanceExecRig rig = new(BinanceAccountType.Spot);
        var order = rig.Orders.StopMarket(rig.Instrument.Id, OrderSide.Sell, rig.Qty(0.1m), rig.Px(24000m), reference);

        await rig.SubmitAsync(order);

        Assert.Empty(rig.Server.RequestsTo("/api/v3/order"));
        Assert.Contains(rig.Sink.AllOrderEvents, e => e is OrderRejected && e.ClientOrderId == order.ClientOrderId);
    }

    [Fact]
    public async Task A_spot_stop_on_the_last_price_is_still_sent()
    {
        await using BinanceExecRig rig = new(BinanceAccountType.Spot);
        rig.Routes.On("POST", rig.OrderPath, AckJson);
        var order = rig.Orders.StopMarket(rig.Instrument.Id, OrderSide.Sell, rig.Qty(0.1m), rig.Px(24000m), TriggerType.LastPrice);

        await rig.SubmitAsync(order);

        Assert.Single(rig.Server.RequestsTo(rig.OrderPath));
    }
}
