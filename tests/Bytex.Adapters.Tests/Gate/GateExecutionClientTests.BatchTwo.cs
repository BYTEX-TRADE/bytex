using System.Text.Json;
using Bytex.Adapters.Gate;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Model.Reports;
using Bytex.Core.Trading;
namespace Bytex.Adapters.Tests.Gate;

public sealed partial class GateExecutionClientTests
{
    public sealed class BatchTwo
    {
        [Theory]
        [InlineData(GateProductType.Spot)]
        [InlineData(GateProductType.Futures)]
        public async Task Issue3560_Fok_limit_cannot_be_placed_as_a_resting_maker_order(GateProductType product)
        {
            await using Rig rig = await new Rig(product).ConnectAsync();
            var order = rig.Orders.Limit(rig.Traded.Id, OrderSide.Buy, rig.Qty(.05m), rig.Px(100m), timeInForce: TimeInForce.Fok, postOnly: true);
            await rig.SubmitAsync(rig.Track(order));
            Assert.Contains(rig.Sink.AllOrderEvents, e => e is OrderRejected && e.ClientOrderId == order.ClientOrderId);
            Assert.Empty(rig.Server.RequestsTo(rig.Prefix + "/orders"));
        }

        [Fact]
        public async Task Issue3667_Acknowledged_Gate_leverage_reaches_the_account_snapshot()
        {
            await using Rig rig = await new Rig(GateProductType.Futures, leverage: 5m).ConnectAsync();
            var state = await rig.Sink.NextAccountStateAsync();
            Assert.NotNull(state.Leverages);
            Assert.Equal(5m, state.Leverages[rig.Traded.Id]);
        }

        [Fact]
        public async Task Issue4851_Spot_reduce_only_sell_stays_off_the_venue()
        {
            await using Rig rig = await new Rig(GateProductType.Spot).ConnectAsync();
            var order = rig.Orders.Limit(rig.Traded.Id, OrderSide.Sell, rig.Qty(.05m), rig.Px(100m), reduceOnly: true);
            await rig.SubmitAsync(rig.Track(order));
            Assert.Contains(rig.Sink.AllOrderEvents, e => e is OrderRejected && e.ClientOrderId == order.ClientOrderId);
            Assert.Empty(rig.Server.RequestsTo(rig.Prefix + "/orders"));
        }

        [Fact]
        public async Task Issue5365_Spot_market_Fok_cannot_be_placed_as_Ioc()
        {
            await using Rig rig = await new Rig(GateProductType.Spot).ConnectAsync();
            var order = rig.Orders.Market(rig.Traded.Id, OrderSide.Sell, rig.Qty(.05m), timeInForce: TimeInForce.Fok);
            await rig.SubmitAsync(rig.Track(order));
            Assert.Contains(rig.Sink.AllOrderEvents, e => e is OrderRejected && e.ClientOrderId == order.ClientOrderId);
            Assert.Empty(rig.Server.RequestsTo(rig.Prefix + "/orders"));
        }
    }
}
