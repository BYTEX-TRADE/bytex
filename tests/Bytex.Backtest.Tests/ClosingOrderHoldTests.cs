using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;

namespace Bytex.Backtest.Tests;

// An order that would only close a position holds nothing. Once something else has closed that position, the same
// resting order opens one, and the account has to carry it like any other.
public sealed class ClosingOrderHoldTests
{
    [Fact]
    public void A_resting_exit_holds_margin_once_the_position_it_was_to_close_is_gone()
    {
        using SimHarness sim = SimHarness.Perp(new SimOptions
        {
            AccountType = AccountType.Margin,
            StartingBalances = [new Money(3_000m, Currencies.USDT)],
            DefaultLeverage = 20m,
            BypassRisk = true,
        });
        Order? second = null;
        sim.Quote(1000, 50_000m, 50_000m)
            .At(1200, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m))))
            .At(1400, s => s.Submit(s.Orders.Limit(sim.Id, OrderSide.Sell, sim.Qty(1m), sim.Px(55_000m))))
            .At(1600, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Sell, sim.Qty(1m))))
            .At(1800, s => second = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Sell, sim.Qty(1m), sim.Px(54_000m))))
            .Quote(2000, 50_000m, 50_000m).Run();

        Assert.Equal(new Money(2_750m, Currencies.USDT), sim.Account.BalanceLocked(Currencies.USDT));
        Assert.Equal(OrderStatus.Rejected, second!.Status);
    }

    [Fact]
    public void A_resting_exit_holds_for_the_part_a_partly_closed_position_no_longer_covers()
    {
        using SimHarness sim = SimHarness.Perp(new SimOptions
        {
            AccountType = AccountType.Margin,
            StartingBalances = [new Money(3_000m, Currencies.USDT)],
            DefaultLeverage = 20m,
            BypassRisk = true,
        });
        sim.Quote(1000, 50_000m, 50_000m)
            .At(1200, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m))))
            .At(1400, s => s.Submit(s.Orders.Limit(sim.Id, OrderSide.Sell, sim.Qty(1m), sim.Px(55_000m))))
            .At(1600, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Sell, sim.Qty(0.4m))))
            .Quote(2000, 50_000m, 50_000m).Run();

        // The 0.6 still open posts 1 500 at twenty times, and the 0.4 of the resting sell that would now open a short
        // holds 0.4 x 55 000 / 20.
        Assert.Equal(new Money(2_600m, Currencies.USDT), sim.Account.BalanceLocked(Currencies.USDT));
    }

    [Fact]
    public void A_resting_exit_gives_its_hold_back_when_the_position_it_closes_is_rebuilt()
    {
        using SimHarness sim = SimHarness.Perp(new SimOptions
        {
            AccountType = AccountType.Margin,
            StartingBalances = [new Money(10_000m, Currencies.USDT)],
            DefaultLeverage = 20m,
            BypassRisk = true,
        });
        sim.Quote(1000, 50_000m, 50_000m)
            .At(1200, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m))))
            .At(1400, s => s.Submit(s.Orders.Limit(sim.Id, OrderSide.Sell, sim.Qty(1m), sim.Px(55_000m))))
            .At(1600, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Sell, sim.Qty(1m))))
            .At(1800, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m))))
            .Quote(2000, 50_000m, 50_000m).Run();

        Assert.Equal(new Money(2_500m, Currencies.USDT), sim.Account.BalanceLocked(Currencies.USDT));
    }
}
