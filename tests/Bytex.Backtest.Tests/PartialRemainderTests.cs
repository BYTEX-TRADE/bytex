using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;

namespace Bytex.Backtest.Tests;

public sealed class PartialRemainderTests
{
    [Fact]
    public void Repricing_a_partial_fill_reserves_only_the_working_remainder()
    {
        using SimHarness sim = SimHarness.Spot();
        LimitOrder? order = null;
        Money? held = null;
        sim.Quote(1000, 100m, 100.1m)
            .At(1500, s => order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(5m), sim.Px(99m))))
            .Quote(2000, 98.9m, 99m, size: 2m)
            .At(2200, s => s.Modify(order!, price: sim.Px(98m)))
            .Quote(2500, 98.9m, 99m, size: 5m)
            .At(2700, s =>
            {
                held = sim.Account.BalanceLocked(Currencies.USDT);
                s.Cancel(order!);
            })
            .Quote(3000, 97.9m, 98m, size: 5m)
            .Run();

        Assert.Equal(sim.Px(98m), order!.Price);
        Assert.Equal(sim.Qty(2m), order.FilledQuantity);
        Assert.Equal(new Money(3m * 98m * 1.002m, Currencies.USDT), held);
        Assert.Equal(OrderStatus.Canceled, order.Status);
        Assert.Equal(Money.Zero(Currencies.USDT), sim.Account.BalanceLocked(Currencies.USDT));
    }
}
