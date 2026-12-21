using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;

namespace Bytex.Backtest.Tests;

// Why: a reservation is the only thing stopping one balance backing two orders in the simulator, and every
// order event is routed by client order id. A second order submitted under an id already in use therefore
// threatened the first twice over: its rejection landed on the original, and the simulator deregistered and
// released the original's hold while it was still resting.
public sealed class DuplicateClientOrderIdTests
{
    private static SimOptions Cash(decimal usdt) => new()
    {
        StartingBalances = [new Money(usdt, Currencies.USDT)],
        FeeModel = new FixedFeeModel(Money.Zero(Currencies.USDT)),
        BypassRisk = true,
    };

    [Fact]
    public void A_duplicate_client_order_id_does_not_release_the_original_reservation()
    {
        // Resting buy 10 @ 10 holds the whole 100. A duplicate under the same client order id is refused before
        // it is sent - events route by id, so its rejection would otherwise land on the original - and the
        // original keeps its hold: a further buy of 9.5 @ 10 still finds nothing free, and the original can
        // still be cancelled by its id.
        using SimHarness sim = SimHarness.Spot(Cash(100m));
        LimitOrder? original = null;
        LimitOrder? duplicate = null;
        LimitOrder? third = null;
        sim.Quote(1000, 9.90m, 10.10m, size: 10m)
            .At(1500, s => original = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(10m), sim.Px(10.00m), clientOrderId: new ClientOrderId("dup-1"))))
            .At(2000, s => duplicate = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(10m), sim.Px(10.00m), clientOrderId: new ClientOrderId("dup-1"))))
            .At(2500, s => third = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(9.5m), sim.Px(10.00m))))
            .At(3000, s => s.Cancel(original!))
            .Quote(3500, 9.90m, 10.10m, size: 10m)
            .Run();

        Assert.Equal(OrderStatus.Initialized, duplicate!.Status);
        Assert.Equal(OrderStatus.Rejected, third!.Status);
        Assert.Equal(OrderStatus.Canceled, original!.Status);
        Assert.Equal(100m, sim.Balance(Currencies.USDT));
    }
}
