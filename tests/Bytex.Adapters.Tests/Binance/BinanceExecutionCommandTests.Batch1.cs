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
    [Fact]
    public async Task Issue4301_Unsupported_iceberg_does_not_expose_the_full_size()
    {
        await using BinanceExecRig rig = new(BinanceAccountType.UsdMFutures);
        var order = rig.Orders.Limit(rig.Instrument.Id, OrderSide.Sell, rig.Qty(0.05m), rig.Px(85000m), displayQuantity: rig.Qty(0.01m));

        await rig.SubmitAsync(order);

        Assert.Empty(rig.Server.RequestsTo("/fapi/v1/order"));
        Assert.Contains(rig.Sink.AllOrderEvents, e => e is OrderRejected && e.ClientOrderId == order.ClientOrderId);
    }

    [Theory]
    [InlineData(BinanceAccountType.UsdMFutures, "maker-gtd")]
    [InlineData(BinanceAccountType.Spot, "maker-stop")]
    [InlineData(BinanceAccountType.Spot, "day-limit")]
    public async Task Issue4244_Unsupported_lifetime_or_post_only_is_refused(BinanceAccountType account, string kind)
    {
        await using BinanceExecRig rig = new(account);
        Order order = kind switch
        {
            "maker-gtd" => rig.Orders.Limit(rig.Instrument.Id, OrderSide.Sell, rig.Qty(0.05m), rig.Px(85000m), timeInForce: TimeInForce.Gtd,
                expireTime: UnixNanos.FromMilliseconds(1_700_003_600_000), postOnly: true),
            "maker-stop" => rig.Orders.StopLimit(rig.Instrument.Id, OrderSide.Sell, rig.Qty(0.05m), rig.Px(84000m), rig.Px(85000m), postOnly: true),
            _ => rig.Orders.Limit(rig.Instrument.Id, OrderSide.Sell, rig.Qty(0.05m), rig.Px(85000m), timeInForce: TimeInForce.Day),
        };

        await rig.SubmitAsync(order);

        Assert.Empty(rig.Server.RequestsTo(account == BinanceAccountType.Spot ? "/api/v3/order" : "/fapi/v1/order"));
        Assert.Contains(rig.Sink.AllOrderEvents, e => e is OrderRejected && e.ClientOrderId == order.ClientOrderId);
    }

    [Theory]
    [InlineData(TriggerType.IndexPrice)]
    [InlineData(TriggerType.BidAsk)]
    public async Task Issue3674_Unsupported_futures_stop_reference_is_not_sent_as_last(TriggerType reference)
    {
        await using BinanceExecRig rig = new(BinanceAccountType.UsdMFutures);
        var order = rig.Orders.StopMarket(rig.Instrument.Id, OrderSide.Sell, rig.Qty(0.1m), rig.Px(24000m), reference);

        await rig.SubmitAsync(order);

        Assert.Empty(rig.Server.RequestsTo("/fapi/v1/order"));
        Assert.Contains(rig.Sink.AllOrderEvents, e => e is OrderRejected && e.ClientOrderId == order.ClientOrderId);
    }
}
