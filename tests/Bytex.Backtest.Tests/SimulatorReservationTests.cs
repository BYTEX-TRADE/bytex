using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;

namespace Bytex.Backtest.Tests;

// Why: a reservation is the only thing stopping one balance backing two orders in the simulator. These pin the
// four ways it used to leak: a partial fill released the whole hold, a quote-quantity order was costed as base
// units, its conversion ran again on the next partial fill, and a duplicate client order id stripped the
// original order of its hold. Every scenario is sized so the old behaviour took the balance below zero.
public sealed class SimulatorReservationTests
{
    private static SimOptions Cash(decimal usdt) => new()
    {
        StartingBalances = [new Money(usdt, Currencies.USDT)],
        FeeModel = new FixedFeeModel(Money.Zero(Currencies.USDT)),
        BypassRisk = true,
    };

    [Fact]
    public void A_partial_fill_keeps_the_remainder_reserved()
    {
        // Balance 100, limit buy 10 @ 10 against one on the ask: one fills, nine rest. The nine still need their
        // 90 held, so a second buy of 9 @ 10 has nothing free to spend and is refused. When size arrives the
        // remainder fills and the account lands on exactly zero, not -90.
        using SimHarness sim = SimHarness.Spot(Cash(100m));
        LimitOrder? first = null;
        LimitOrder? second = null;
        sim.Quote(1000, 9.90m, 10.00m, size: 1m)
            .At(1500, s => first = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(10m), sim.Px(10.00m))))
            .At(2500, s => second = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(9m), sim.Px(10.00m))))
            .Quote(3000, 9.90m, 10.00m, size: 20m)
            .Run();

        Assert.Equal(OrderStatus.Rejected, second!.Status);
        Assert.Equal(sim.Qty(10m), first!.FilledQuantity);
        Assert.Equal(OrderStatus.Filled, first.Status);
        Assert.Equal(0m, sim.Balance(Currencies.USDT));
    }

    [Fact]
    public void A_partially_filled_remainder_can_still_be_cancelled()
    {
        // The remainder stays registered at the venue after a partial fill, so cancelling it works instead of
        // answering "order not found at venue" for an order that is still resting.
        using SimHarness sim = SimHarness.Spot(Cash(100m));
        LimitOrder? order = null;
        sim.Quote(1000, 9.90m, 10.00m, size: 1m)
            .At(1500, s => order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(10m), sim.Px(10.00m))))
            .At(2500, s => s.Cancel(order!))
            .Quote(3000, 9.90m, 10.00m, size: 20m)
            .Run();

        Assert.Equal(sim.Qty(1m), order!.FilledQuantity);
        Assert.Equal(OrderStatus.Canceled, order.Status);
        Assert.Equal(90m, sim.Balance(Currencies.USDT));
    }

    [Fact]
    public void A_quote_quantity_buy_is_costed_as_the_quote_amount_it_names()
    {
        // Asset at 0.10, balance 100, quote buy naming 1,000 of quote currency. Costed as base units that is
        // 1,000 x 0.10 = 100 and passes, then spends 1,000 for a balance of -900. Costed as what it names, the
        // venue refuses it up front.
        using SimHarness sim = SimHarness.Spot(Cash(100m));
        MarketOrder? order = null;
        sim.Quote(1000, 0.09m, 0.10m, size: 100_000m)
            .At(1500, s => order = s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1_000m), quoteQuantity: true)))
            .Quote(2000, 0.09m, 0.10m, size: 100_000m)
            .Run();

        Assert.Equal(OrderStatus.Rejected, order!.Status);
        Assert.Empty(sim.Fills(order));
        Assert.Equal(100m, sim.Balance(Currencies.USDT));
    }

    [Fact]
    public void Quote_quantity_conversion_runs_once_across_partial_fills()
    {
        // Quote buy of 1,000 @ 10 converts to 100 base. Ten fills, ninety rest. Converting again on the next fill
        // would read the ninety base units as ninety quote, shrink the order to nine, and kill it at 10/100
        // filled; converted once, the remainder fills whole and spends exactly the 1,000 named.
        using SimHarness sim = SimHarness.Spot(Cash(10_000m));
        LimitOrder? order = null;
        sim.Quote(1000, 9.90m, 10.00m, size: 10m)
            .At(1500, s => order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1_000m), sim.Px(10.00m), quoteQuantity: true)))
            .Quote(2000, 9.90m, 10.00m, size: 90m)
            .Run();

        Assert.Equal(sim.Qty(100m), order!.Quantity);
        Assert.Equal(sim.Qty(100m), order.FilledQuantity);
        Assert.Equal(OrderStatus.Filled, order.Status);
        Assert.Equal(9_000m, sim.Balance(Currencies.USDT));
    }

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
