using Bytex.Core.Model;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Tests.Support;

namespace Bytex.Core.Tests.Engines;

// Why: a reduce-only exit below the instrument's notional floor is let through at submit because it only closes.
// Repricing it after part of the position has gone (its own partial fill, or another exit) must not be refused
// against the floor: the order is still reduce-only on the side that closes the position.
public class OrderPolicyModifyReducingExitTests
{
    [Theory]
    [InlineData(null, "3990.00", true)] // reprice: 0.001 unfilled closes the 0.001 still held
    [InlineData("0.003", "3000.00", false)] // 0.002 unfilled is more than is held: the floor applies
    public void A_partly_filled_reduce_only_exit_keeps_the_notional_floor_exemption(string? quantity, string price, bool forwarded)
    {
        RiskHarness h = new();
        var instrument = TestInstruments.BtcUsdt(minNotional: new Money(10m, Currencies.USDT));
        h.Cache.AddInstrument(instrument);
        var position = h.AddPosition(instrument, OrderSide.Buy, "0.002", "4000.00");

        LimitOrder exit = TestOrders.Limit("EXIT", TestIds.BtcUsdt, OrderSide.Sell, "0.002", "4000.00", reduceOnly: true);
        h.Cache.AddOrder(exit);
        h.Submit(exit);
        Assert.Single(h.Forwarded); // 8 USDT is under the 10 USDT floor, but it closes, so it goes.
        h.Forwarded.Clear();

        exit.Apply(TestEvents.Submitted(exit));
        exit.Apply(TestEvents.Accepted(exit, "V-EXIT"));
        var fill = TestEvents.Filled(exit, "T-1", "0.001", "4000.00", positionId: position.Id);
        exit.Apply(fill);
        h.Cache.UpdateOrder(exit);
        position.Apply(fill);
        h.Cache.UpdatePosition(position);
        Assert.Equal(0.001m, position.Quantity.Value);

        h.Modify(exit, quantity, price);

        Assert.Equal(forwarded, h.Forwarded.Count == 1);
        Assert.Equal(!forwarded, h.ModifyRejected.Count == 1);
    }
}
