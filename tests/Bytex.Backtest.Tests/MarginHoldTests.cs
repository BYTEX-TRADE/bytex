using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;

namespace Bytex.Backtest.Tests;

// Why: a venue does not let one balance back several orders. The margin an order would have to post is held the
// moment the order is worked, not when it fills - without that an account could commit the same money as many times
// over as it could send orders, every order would pass the margin check, and leverage and liquidation were both out
// of reach of anything a user could do. What is pinned here is the hold: that it is taken, that it is the right size,
// that closing asks for nothing, and that it is given back.
public sealed class MarginHoldTests
{
    private static readonly MarketKey Perp = TestInstruments.Perp().Id;

    /// <summary>
    /// A balance that can carry one 1 BTC order and not two. The hold is judged at the price the order names, so a
    /// limit at 49 000 holds 2 450 at twenty times leverage - a twentieth of the notional, which is also the least
    /// this instrument will take.
    /// </summary>
    private static SimOptions Tight(decimal leverage = 20m, bool bypassRisk = false, OmsType oms = OmsType.Netting) => new()
    {
        AccountType = AccountType.Margin,
        OmsType = oms,
        StartingBalances = [new Money(3_000m, Currencies.USDT)],
        DefaultLeverage = leverage,
        BypassRisk = bypassRisk,
    };

    [Fact]
    public void A_position_flip_holds_only_the_excess_and_refuses_an_unfunded_reversal()
    {
        using SimHarness sim = SimHarness.Perp(Tight(bypassRisk: true));
        sim.Quote(1000, 50_000m, 50_000m)
            .At(1200, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m))))
            .At(1400, s => s.Submit(s.Orders.Limit(sim.Id, OrderSide.Sell, sim.Qty(1.1m), sim.Px(51_000m))))
            .At(1500, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Sell, sim.Qty(20m))))
            .Quote(2000, 50_000m, 50_000m).Run();
        Assert.Equal(1m, sim.Exchange.NetPosition(sim.Id));
        Assert.Single(sim.Events.OfType<OrderRejected>());
        Assert.Equal(new Money(2755m, Currencies.USDT), sim.Account.BalanceLocked(Currencies.USDT));
    }

    [Fact]
    public void A_stop_in_a_margin_account_is_budgeted_at_its_trigger()
    {
        using SimHarness sim = SimHarness.Perp(Tight(bypassRisk: true));
        sim.Quote(1000, 50_000m, 50_000m)
            .At(1200, s => s.Submit(s.Orders.StopMarket(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(54_000m))))
            .Quote(2000, 50_000m, 50_000m).Run();
        Assert.Equal(new Money(2700m, Currencies.USDT), sim.Account.BalanceLocked(Currencies.USDT));
    }


    [Fact]
    public void Hold_updates_include_the_open_positions_margin_until_close()
    {
        using SimHarness sim = SimHarness.Perp();
        sim.Quote(1000, 50_000m, 50_000m)
            .At(1200, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m))))
            .At(1500, s =>
            {
                var next = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(48_000m)));
                s.Modify(next, price: sim.Px(47_000m));
                s.Cancel(next);
            })
            .At(1800, s => s.CloseAll(sim.Id))
            .Quote(2000, 50_000m, 50_000m).Run();
        var holds = sim.Events.OfType<AccountState>().Where(e => e.EventTime == Scripted.Ms(1500)).ToList();
        Assert.Equal(3, holds.Count);
        Assert.All(holds, e => Assert.Equal(2500m, Assert.Single(e.Margins).Initial.Amount));
        Assert.Empty(sim.Events.OfType<AccountState>().Last().Margins);
    }

    [Fact]
    public void Two_orders_cannot_be_backed_by_the_same_balance()
    {
        using SimHarness sim = SimHarness.Perp(Tight());
        sim.Quote(1000, 50_000.0m, 50_000.0m, size: 100m)
            .At(1500, s =>
            {
                s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(49_000.0m)));
                s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(49_000.0m)));
            })
            .Quote(2000, 50_000.0m, 50_000.0m, size: 100m)
            .Run();

        // The first holds its 2 500 of a 3 000 balance; the second is refused because the money is spoken for, and
        // what refuses it says margin rather than leaving somebody to work it out.
        Assert.Equal(1, sim.Exchange.OpenOrderCount);
        string reason = sim.Events.OfType<OrderDenied>().Select(e => e.Reason)
            .Concat(sim.Events.OfType<OrderRejected>().Select(e => e.Reason))
            .Single();
        Assert.Contains("MARGIN", reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void The_venue_refuses_it_itself_and_does_not_lean_on_the_order_policy()
    {
        // The risk engine can be turned off, and a venue that only held together with it was not holding anything.
        using SimHarness sim = SimHarness.Perp(Tight(bypassRisk: true));
        sim.Quote(1000, 50_000.0m, 50_000.0m, size: 100m)
            .At(1500, s =>
            {
                s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(49_000.0m)));
                s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(49_000.0m)));
            })
            .Quote(2000, 50_000.0m, 50_000.0m, size: 100m)
            .Run();

        Assert.Equal(1, sim.Exchange.OpenOrderCount);
        OrderRejected rejected = Assert.Single(sim.Events.OfType<OrderRejected>());
        Assert.Contains("insufficient margin", rejected.Reason, StringComparison.Ordinal);
        Assert.Contains("20x leverage", rejected.Reason, StringComparison.Ordinal);
    }

    [Theory]
    // 1 BTC at 49 000 is 49 000 of notional. What is held is the larger of the leverage share and the instrument's
    // 5% floor: the whole notional at 1x, a tenth at 10x, a twentieth at 20x - and still a twentieth at 50x, because
    // leverage past the floor buys nothing. Setting leverage is what makes the hold smaller, and only down to there.
    [InlineData(1, 49_000)]
    [InlineData(10, 4_900)]
    [InlineData(20, 2_450)]
    [InlineData(50, 2_450)]
    public void What_is_held_is_the_leverage_share_of_the_notional_or_the_instruments_floor(decimal leverage, decimal held)
    {
        using SimHarness sim = SimHarness.Perp(Tight(leverage: leverage) with { StartingBalances = [new Money(60_000m, Currencies.USDT)] });
        sim.Quote(1000, 50_000.0m, 50_000.0m, size: 100m)
            .At(1500, s => s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(49_000.0m))))
            .Quote(2000, 50_000.0m, 50_000.0m, size: 100m)
            .Run();

        Assert.Equal(new Money(held, Currencies.USDT), Locked(sim));
    }

    [Fact]
    public void Closing_a_position_asks_for_nothing()
    {
        // A venue never refuses a close for want of margin: closing gives margin back rather than wanting more. An
        // account that could not close what it holds is an account that can only be liquidated.
        using SimHarness sim = SimHarness.Perp(Tight());
        sim.Quote(1000, 50_000.0m, 50_000.0m, size: 100m)
            .At(1500, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m))))
            .Quote(2000, 50_000.0m, 50_000.0m, size: 100m)
            .At(2500, s => s.Submit(s.Orders.Limit(sim.Id, OrderSide.Sell, sim.Qty(1m), sim.Px(51_000.0m))))
            .Quote(3000, 50_000.0m, 50_000.0m, size: 100m)
            .Run();

        Assert.Empty(sim.Events.OfType<OrderRejected>());
        Assert.Empty(sim.Events.OfType<OrderDenied>());
        Assert.Equal(1, sim.Exchange.OpenOrderCount);
    }

    [Fact]
    public void On_a_hedging_venue_an_order_against_the_position_still_has_to_be_paid_for()
    {
        // The same order that closes a position on a netting venue opens one of its own on a hedging venue, and that
        // one has to be paid for like any other.
        using SimHarness sim = SimHarness.Perp(Tight(bypassRisk: true, oms: OmsType.Hedging));
        sim.Quote(1000, 50_000.0m, 50_000.0m, size: 100m)
            .At(1500, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m))))
            .Quote(2000, 50_000.0m, 50_000.0m, size: 100m)
            .At(2500, s => s.Submit(s.Orders.Limit(sim.Id, OrderSide.Sell, sim.Qty(1m), sim.Px(51_000.0m))))
            .Quote(3000, 50_000.0m, 50_000.0m, size: 100m)
            .Run();

        OrderRejected rejected = Assert.Single(sim.Events.OfType<OrderRejected>());
        Assert.Contains("insufficient margin", rejected.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Cancelling_an_order_gives_its_margin_back()
    {
        using SimHarness sim = SimHarness.Perp(Tight());
        Core.Model.Orders.LimitOrder? first = null;
        sim.Quote(1000, 50_000.0m, 50_000.0m, size: 100m)
            .At(1500, s => first = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(49_000.0m))))
            .Quote(2000, 50_000.0m, 50_000.0m, size: 100m)
            .At(2500, s => s.Cancel(first!))
            .Quote(3000, 50_000.0m, 50_000.0m, size: 100m)
            .At(3500, s => s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(49_000.0m))))
            .Quote(4000, 50_000.0m, 50_000.0m, size: 100m)
            .Run();

        Assert.Empty(sim.Events.OfType<OrderRejected>());
        Assert.Empty(sim.Events.OfType<OrderDenied>());
        Assert.Equal(new Money(2_450m, Currencies.USDT), Locked(sim));
    }

    [Fact]
    public void A_cash_account_is_still_refused_in_the_words_it_always_was()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions
        {
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(1_000m, Currencies.USDT)],
            BypassRisk = true,
        });
        sim.Quote(1000, 100.00m, 100.00m, size: 1_000m)
            .At(1500, s => s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(100m), sim.Px(100.00m))))
            .Quote(2000, 100.00m, 100.00m, size: 1_000m)
            .Run();

        Assert.Equal("insufficient balance", Assert.Single(sim.Events.OfType<OrderRejected>()).Reason);
    }

    [Fact]
    public void The_account_is_told_the_leverage_the_venue_grants()
    {
        // Nothing set it before this: every account in the cache stood at 1x however the venue was configured, so the
        // risk engine judged margin at 1x and anything sizing against the account could not know better.
        using SimHarness sim = SimHarness.Perp(new SimOptions
        {
            AccountType = AccountType.Margin,
            StartingBalances = [new Money(100_000m, Currencies.USDT)],
            DefaultLeverage = 10m,
            Leverages = new Dictionary<MarketKey, decimal> { [Perp] = 20m },
        });
        sim.Quote(1000, 50_000.0m, 50_000.0m, size: 100m).Run();

        MarginAccount account = Assert.IsType<MarginAccount>(sim.Engine.TradingRuntime.Cache.AccountForVenue(sim.Id.Venue));
        Assert.Equal(20m, account.Leverage(Perp));
        Assert.Equal(10m, account.Leverage(new MarketKey(new Symbol("ETHUSDT-PERP"), sim.Id.Venue)));
    }

    [Fact]
    public void A_released_oto_exit_that_closes_the_entry_gives_its_opening_hold_back()
    {
        // While the entry rests the account is flat, so the exit would open a short and holds 55 000 / 20 = 2 750.
        // Once the entry fills, the same sell closes the long and holds nothing; the account then has
        // 6 000 - 2 450 = 3 550 free, enough for a second 1 BTC buy at 49 000 (2 450).
        using SimHarness sim = SimHarness.Perp(Tight(bypassRisk: true) with { StartingBalances = [new Money(6_000m, Currencies.USDT)] });
        sim.Quote(1000, 50_000m, 50_000m)
            .At(1200, s =>
            {
                ClientOrderId entry = s.Orders.GenerateClientOrderId();
                ClientOrderId exit = s.Orders.GenerateClientOrderId();
                OrderListId list = s.Orders.GenerateOrderListId();
                OrderParams Leg(ClientOrderId id, OrderSide side) => new()
                {
                    ModuleHostId = s.ModuleHostId, StrategyId = s.StrategyId, MarketKey = sim.Id,
                    ClientOrderId = id, Side = side, Quantity = sim.Qty(1m), OrderListId = list,
                    Contingency = id == entry ? ContingencyType.Oto : ContingencyType.None,
                    LinkedOrderIds = id == entry ? [exit] : [],
                    ParentOrderId = id == entry ? null : entry,
                    InitId = Guid.NewGuid(), CreatedTime = s.Now,
                };
                s.SubmitList(new OrderList(list, [
                    LimitOrder.Create(Leg(entry, OrderSide.Buy), sim.Px(49_000m)),
                    LimitOrder.Create(Leg(exit, OrderSide.Sell), sim.Px(55_000m))]));
            })
            .Quote(1500, 49_000m, 49_000m)
            .At(1600, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m))))
            .Quote(2000, 49_000m, 49_000m).Run();

        Assert.Empty(sim.Events.OfType<OrderRejected>());
        Assert.Equal(2m, sim.Exchange.NetPosition(sim.Id));
        Assert.Equal(new Money(4_900m, Currencies.USDT), Locked(sim));
    }

    private static Money Locked(SimHarness sim) =>
        sim.Engine.TradingRuntime.Cache.AccountForVenue(sim.Id.Venue)!.BalanceLocked(Currencies.USDT)!.Value;
}
