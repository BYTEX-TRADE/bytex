using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;

namespace Bytex.Backtest.Tests;

// Why: on a cash (spot) account every fill moves two balances and a fee. The arithmetic is simple enough to do by
// hand, so every balance below is asserted to the last decimal.
public sealed class CashAccountTests
{
    [Fact]
    public void An_equity_purchase_does_not_create_quote_cash_for_the_shares()
    {
        Equity equity = new(new InstrumentSpec
        {
            Id = new MarketKey(new Symbol("ACME"), TestInstruments.Sim),
            AssetClass = AssetClass.Equity, InstrumentClass = InstrumentClass.Spot,
            QuoteCurrency = Currencies.USD, PricePrecision = 2, SizePrecision = 0,
            PriceIncrement = new Price(0.01m, 2), SizeIncrement = new Quantity(1m, 0),
        });
        using SimHarness sim = SimHarness.For(equity, new SimOptions
        {
            StartingBalances = [new Money(1000m, Currencies.USD)], BypassRisk = true,
        });
        sim.Quote(1000, 100m, 100m)
            .At(1100, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(10m))))
            .At(1200, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Sell, sim.Qty(10m))))
            .Quote(2000, 100m, 100m).Run();
        Assert.Equal(2, sim.Events.OfType<OrderFilled>().Count());
        var first = sim.Events.OfType<AccountState>().Last(e => e.EventTime == Scripted.Ms(1100));
        Assert.Equal(0m, Assert.Single(first.Balances).Total.Amount);
        Assert.Equal(1000m, sim.Balance(Currencies.USD));
    }

    [Theory]
    [InlineData(1.25, true)]
    [InlineData(1.26, false)]
    public void Sale_commission_can_use_proceeds_and_free_cash_but_no_more(decimal fee, bool accepted)
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions
        {
            StartingBalances = [new Money(0.01m, Currencies.BTC), new Money(0.25m, Currencies.USDT)],
            FeeModel = new FixedFeeModel(new Money(fee, Currencies.USDT)),
            BypassRisk = true,
        });
        sim.Quote(1000, 100m, 100.1m)
            .At(1500, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Sell, sim.Qty(0.01m))))
            .Quote(2000, 100m, 100.1m).Run();
        Assert.Equal(accepted ? 0m : 0.25m, sim.Balance(Currencies.USDT));
        Assert.Equal(accepted ? 0m : 0.01m, sim.Balance(Currencies.BTC));
    }

    // A share has no base currency, so the venue cannot see it in a balance: what can be delivered is what was bought.
    [Theory]
    [InlineData(0, 1, false)]
    [InlineData(10, 10, true)]
    [InlineData(10, 11, false)]
    public void An_equity_sale_cannot_deliver_more_shares_than_are_held(int bought, int sold, bool accepted)
    {
        using SimHarness sim = EquityVenue();
        MarketOrder? sale = null;
        sim.Quote(1000, 100m, 100m, size: 100m);
        if (bought > 0)
        {
            sim.At(1100, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(bought))));
        }

        sim.At(1200, s => sale = s.Submit(s.Orders.Market(sim.Id, OrderSide.Sell, sim.Qty(sold))))
            .Quote(2000, 100m, 100m, size: 100m).Run();

        Assert.Equal(accepted ? OrderStatus.Filled : OrderStatus.Rejected, sale!.Status);
        if (!accepted)
        {
            Assert.Equal("insufficient balance", Assert.IsType<OrderRejected>(sale.LastEvent).Reason);
        }

        Assert.Equal(accepted ? 1000m : 1000m - bought * 100m, sim.Balance(Currencies.USD));
    }

    [Fact]
    public void Working_equity_sales_cannot_promise_the_same_shares_twice()
    {
        using SimHarness sim = EquityVenue();
        LimitOrder? first = null;
        LimitOrder? second = null;
        LimitOrder? third = null;
        sim.Quote(1000, 100m, 100m)
            .At(1100, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(10m))))
            .At(1200, s => first = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Sell, sim.Qty(6m), sim.Px(110m))))
            .At(1300, s => second = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Sell, sim.Qty(5m), sim.Px(111m))))
            .At(1400, s => s.Cancel(first!))
            .At(1500, s => third = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Sell, sim.Qty(10m), sim.Px(112m))))
            .Quote(2000, 100m, 100m).Run();

        Assert.Equal(OrderStatus.Rejected, second!.Status);
        Assert.Equal(OrderStatus.Accepted, third!.Status);
    }

    [Fact]
    public void Shares_claimed_by_a_parked_exit_cannot_be_sold_when_its_entry_fills()
    {
        using SimHarness sim = EquityVenue();
        LimitOrder? entry = null;
        MarketOrder? extra = null;
        sim.Quote(1000, 101m, 101m)
            .At(1100, s =>
            {
                ClientOrderId entryId = s.Orders.GenerateClientOrderId();
                ClientOrderId exitId = s.Orders.GenerateClientOrderId();
                OrderListId listId = s.Orders.GenerateOrderListId();
                OrderParams Params(ClientOrderId id, OrderSide side) => new()
                {
                    ModuleHostId = s.ModuleHostId, StrategyId = s.StrategyId, MarketKey = sim.Id, ClientOrderId = id,
                    Side = side, Quantity = sim.Qty(5m), OrderListId = listId, InitId = Guid.NewGuid(), CreatedTime = s.Now,
                };
                entry = LimitOrder.Create(Params(entryId, OrderSide.Buy) with { Contingency = ContingencyType.Oto, LinkedOrderIds = [exitId] }, sim.Px(100m));
                LimitOrder exit = LimitOrder.Create(Params(exitId, OrderSide.Sell) with { ParentOrderId = entryId }, sim.Px(110m));
                s.SubmitList(new OrderList(listId, [entry, exit]));
            })
            .Quote(2000, 99m, 99m);
        sim.Engine.TradingRuntime.MessageBus.Subscribe("events.*", message =>
        {
            if (extra is null && message is OrderFilled filled && filled.ClientOrderId == entry!.ClientOrderId)
            {
                extra = sim.Strategy.Submit(sim.Strategy.Orders.Market(sim.Id, OrderSide.Sell, sim.Qty(5m)));
            }
        });
        sim.Run();

        Assert.Equal(OrderStatus.Rejected, extra!.Status);
        Assert.Equal(5m, sim.Exchange.NetPosition(sim.Id));
    }

    [Fact]
    public void Independently_managed_equity_exits_are_refused_together_like_a_currency_pair()
    {
        using SimHarness sim = EquityVenue(supportContingentOrders: false);
        OrderList? pair = null;
        sim.Quote(1000, 100m, 100m)
            .At(1100, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(10m))))
            .At(1200, s => pair = s.SubmitList(Contingent.SellExitPair(s, sim.Id, sim.Qty(10m), sim.Px(110m), sim.Px(90m))))
            .Quote(2000, 100m, 100m).Run();

        Assert.All(pair!.Orders, order => Assert.Equal(OrderStatus.Rejected, order.Status));
    }

    private static SimHarness EquityVenue(bool supportContingentOrders = true)
    {
        Equity equity = new(new InstrumentSpec
        {
            Id = new MarketKey(new Symbol("ACME"), TestInstruments.Sim),
            AssetClass = AssetClass.Equity, InstrumentClass = InstrumentClass.Spot,
            QuoteCurrency = Currencies.USD, PricePrecision = 2, SizePrecision = 0,
            PriceIncrement = new Price(0.01m, 2), SizeIncrement = new Quantity(1m, 0),
        });
        return SimHarness.For(equity, new SimOptions
        {
            StartingBalances = [new Money(1000m, Currencies.USD)], BypassRisk = true, SupportContingentOrders = supportContingentOrders,
        });
    }

    [Fact]
    public void Stop_buys_are_held_at_the_trigger_including_taker_fees()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions
        {
            StartingBalances = [new Money(1000m, Currencies.USDT)], BypassRisk = true,
        });
        sim.Quote(1000, 100m, 100.1m)
            .At(1300, s => s.Submit(s.Orders.StopMarket(sim.Id, OrderSide.Buy, sim.Qty(9m), sim.Px(120m))))
            .At(1500, s => s.Submit(s.Orders.StopMarket(sim.Id, OrderSide.Buy, sim.Qty(5m), sim.Px(120m))))
            .Quote(2000, 100m, 100.1m).Run();
        Assert.Single(sim.Events.OfType<OrderRejected>());
        Assert.Equal(new Money(601.20m, Currencies.USDT), sim.Account.BalanceLocked(Currencies.USDT));
    }

    [Fact]
    public void A_partial_fill_keeps_only_the_remaining_cash_locked_and_accepts_a_cancel()
    {
        using SimHarness sim = SimHarness.Spot();
        LimitOrder? order = null;
        Money? held = null;
        sim.Quote(1000, 100m, 100.1m)
            .At(1500, s => order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(5m), sim.Px(99m))))
            .Quote(2000, 98.9m, 99m, size: 2m)
            .At(2200, s =>
            {
                held = sim.Account.BalanceLocked(Currencies.USDT);
                s.Cancel(order!);
            })
            .Quote(2500, 98.9m, 99m, size: 5m)
            .Run();

        Assert.Equal(new Money(297m + 0.594m, Currencies.USDT), held);
        Assert.Equal(OrderStatus.Canceled, order!.Status);
        Assert.Equal(sim.Qty(2m), order.FilledQuantity);
        Assert.Equal(Money.Zero(Currencies.USDT), sim.Account.BalanceLocked(Currencies.USDT));
    }

    [Fact]
    public void Starting_balances_are_published_as_the_first_account_state_in_every_configured_currency()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions
        {
            StartingBalances = [new Money(5000m, Currencies.USDT), new Money(2m, Currencies.BTC), new Money(30m, Currencies.ETH)],
        });
        sim.Quote(1000, 100.00m, 100.10m).Run();

        AccountState initial = Assert.Single(sim.Events.OfType<AccountState>());
        Assert.Equal(AccountType.Cash, initial.AccountType);
        Assert.Empty(initial.Securities!);
        Assert.Equal("SIM-001", initial.AccountId.Value);
        Dictionary<string, decimal> totals = initial.Balances.ToDictionary(b => b.Currency.Code, b => b.Total.Amount);
        Assert.Equal(3, totals.Count);
        Assert.Equal(5000m, totals["USDT"]);
        Assert.Equal(2m, totals["BTC"]);
        Assert.Equal(30m, totals["ETH"]);
        Assert.All(initial.Balances, b => Assert.Equal(b.Total, b.Free));
        Assert.Equal(Scripted.Ms(1000), initial.EventTime);
    }

    [Fact]
    public void An_equity_venue_keeps_unreported_holdings_unknown()
    {
        Equity equity = new(new InstrumentSpec
        {
            Id = new MarketKey(new Symbol("ACME"), TestInstruments.Sim),
            AssetClass = AssetClass.Equity,
            InstrumentClass = InstrumentClass.Spot,
            QuoteCurrency = Currencies.USD,
            PricePrecision = 2,
            SizePrecision = 0,
            PriceIncrement = new Price(0.01m, 2),
            SizeIncrement = new Quantity(1m, 0),
        });
        using SimHarness sim = SimHarness.For(equity, new SimOptions { StartingBalances = [new Money(1000m, Currencies.USD)] });
        sim.Quote(1000, 100m, 101m).Run();

        Assert.Null(Assert.Single(sim.Events.OfType<AccountState>()).Securities);
        Assert.Null(sim.Account.Securities);
    }

    [Fact]
    public void Buy_moves_quote_out_base_in_and_charges_the_taker_fee_in_quote_currency()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions { StartingBalances = [new Money(10_000m, Currencies.USDT)] });
        sim.Quote(1000, 100.00m, 100.10m)
            .At(1500, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(2m))))
            .Quote(2000, 100.00m, 100.10m)
            .Run();

        // 2 * 100.10 = 200.20 notional; fee 200.20 * 0.002 = 0.4004; 10 000 - 200.20 - 0.4004 = 9 799.3996
        Assert.Equal(9_799.3996m, sim.Balance(Currencies.USDT));
        Assert.Equal(2m, sim.Balance(Currencies.BTC));
    }

    [Fact]
    public void Sell_moves_base_out_quote_in_and_charges_the_fee_in_quote_currency()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions { StartingBalances = [new Money(10m, Currencies.BTC)] });
        sim.Quote(1000, 100.00m, 100.10m)
            .At(1500, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Sell, sim.Qty(4m))))
            .Quote(2000, 100.00m, 100.10m)
            .Run();

        // 4 * 100.00 = 400 received; fee 0.8; USDT = 399.2
        Assert.Equal(399.2m, sim.Balance(Currencies.USDT));
        Assert.Equal(6m, sim.Balance(Currencies.BTC));
    }

    [Fact]
    public void Maker_fill_is_charged_the_cheaper_maker_rate()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions { StartingBalances = [new Money(10_000m, Currencies.USDT)] });
        sim.Quote(1000, 100.00m, 100.10m)
            .At(1500, s => s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(10m), sim.Px(99.00m))))
            .Quote(2000, 98.80m, 98.90m)
            .Run();

        // 10 * 99.00 = 990; maker fee 0.99; 10 000 - 990 - 0.99 = 9 009.01
        Assert.Equal(9_009.01m, sim.Balance(Currencies.USDT));
        Assert.Equal(10m, sim.Balance(Currencies.BTC));
    }

    [Fact]
    public void Round_trip_leaves_the_price_difference_minus_both_fees()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions { StartingBalances = [new Money(10_000m, Currencies.USDT)] });
        sim.Quote(1000, 99.90m, 100.00m)
            .At(1500, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(5m))))
            .Quote(2000, 110.00m, 110.10m)
            .At(2500, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Sell, sim.Qty(5m))))
            .Quote(3000, 110.00m, 110.10m)
            .Run();

        // buy 5 @ 100.00 = 500, fee 1.00; sell 5 @ 110.00 = 550, fee 1.10; 10 000 - 500 - 1 + 550 - 1.1 = 10 047.9
        Assert.Equal(10_047.9m, sim.Balance(Currencies.USDT));
        Assert.Equal(0m, sim.Balance(Currencies.BTC));
    }

    [Fact]
    public void Account_state_after_each_fill_matches_the_venue_balances_and_is_stamped_with_the_fill_time()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions { StartingBalances = [new Money(10_000m, Currencies.USDT)] });
        sim.Quote(1000, 100.00m, 100.10m)
            .At(1500, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(2m))))
            .Quote(2000, 100.00m, 100.10m)
            .Run();

        List<AccountState> states = sim.Events.OfType<AccountState>().ToList();
        Assert.Equal(3, states.Count);

        // Accepting the order moves no money but holds what the fill will take: 2 * 100.10 and the 0.4004 taker fee.
        Assert.Equal(Scripted.Ms(1500), states[1].EventTime);
        AccountBalance held = states[1].Balances.Single(b => b.Currency.Equals(Currencies.USDT));
        Assert.Equal(new Money(10_000m, Currencies.USDT), held.Total);
        Assert.Equal(new Money(200.6004m, Currencies.USDT), held.Locked);

        Assert.Equal(Scripted.Ms(1500), states[2].EventTime);
        Assert.Equal(new Money(9_799.3996m, Currencies.USDT), states[2].Balances.Single(b => b.Currency.Equals(Currencies.USDT)).Total);
        Assert.Equal(new Money(2m, Currencies.BTC), states[2].Balances.Single(b => b.Currency.Equals(Currencies.BTC)).Total);
        Assert.All(states[2].Balances, b => Assert.Equal(Money.Zero(b.Currency), b.Locked));

        Account cached = sim.Account;
        Assert.IsType<CashAccount>(cached);
        Assert.Equal(new Money(9_799.3996m, Currencies.USDT), cached.BalanceTotal(Currencies.USDT));
    }

    [Fact]
    public void Pre_trade_risk_check_denies_a_buy_the_account_cannot_afford_before_it_reaches_the_venue()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions { StartingBalances = [new Money(50m, Currencies.USDT)] });
        MarketOrder? order = null;
        sim.Quote(1000, 100.00m, 100.10m)
            .At(1500, s => order = s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m))))
            .Quote(2000, 100.00m, 100.10m)
            .Run();

        Assert.Equal(OrderStatus.Denied, order!.Status);
        Assert.StartsWith("INSUFFICIENT_BALANCE", Assert.IsType<OrderDenied>(order.LastEvent).Reason, StringComparison.Ordinal);
        Assert.Equal(50m, sim.Balance(Currencies.USDT));
    }

    [Theory]
    [InlineData(OrderSide.Buy)] // 50 USDT cannot pay for 1 BTC at 100.10
    [InlineData(OrderSide.Sell)] // 0.5 BTC cannot deliver 1 BTC
    public void Venue_itself_rejects_an_order_the_account_cannot_cover(OrderSide side)
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions
        {
            BypassRisk = true,
            StartingBalances = [new Money(50m, Currencies.USDT), new Money(0.5m, Currencies.BTC)],
        });
        MarketOrder? order = null;
        sim.Quote(1000, 100.00m, 100.10m)
            .At(1500, s => order = s.Submit(s.Orders.Market(sim.Id, side, sim.Qty(1m))))
            .Quote(2000, 100.00m, 100.10m)
            .Run();

        Assert.Equal(OrderStatus.Rejected, order!.Status);
        Assert.Equal("insufficient balance", Assert.IsType<OrderRejected>(order.LastEvent).Reason);
        Assert.Equal(50m, sim.Balance(Currencies.USDT));
        Assert.Equal(0.5m, sim.Balance(Currencies.BTC));
    }

    [Fact]
    public void Venue_checks_a_limit_buy_against_its_limit_price_not_the_market_price()
    {
        // 95 USDT covers 1 BTC at a 90.00 limit even though the ask is 100.10.
        using SimHarness sim = SimHarness.Spot(new SimOptions { BypassRisk = true, StartingBalances = [new Money(95m, Currencies.USDT)] });
        LimitOrder? order = null;
        sim.Quote(1000, 100.00m, 100.10m)
            .At(1500, s => order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(90.00m))))
            .Quote(2000, 100.00m, 100.10m)
            .Run();

        Assert.Equal(OrderStatus.Accepted, order!.Status);
    }

    [Fact]
    public void Portfolio_reports_the_quote_currency_locked_by_a_resting_buy_order()
    {
        using SimHarness sim = SimHarness.Spot();
        sim.Quote(1000, 100.00m, 100.10m)
            .At(1500, s => s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(2m), sim.Px(99.00m))))
            .At(1600, s => s.Submit(s.Orders.Limit(sim.Id, OrderSide.Sell, sim.Qty(3m), sim.Px(101.00m))))
            .Quote(2000, 100.00m, 100.10m)
            .Run();

        IReadOnlyDictionary<Currency, Money> locked = sim.Engine.TradingRuntime.Portfolio.BalancesLocked(TestInstruments.Sim);
        Assert.Equal(new Money(198m, Currencies.USDT), locked[Currencies.USDT]); // 2 * 99.00
        Assert.Equal(new Money(3m, Currencies.BTC), locked[Currencies.BTC]);
    }

    [Fact]
    public void Resting_buy_order_locks_its_notional_in_the_account()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions { StartingBalances = [new Money(1000m, Currencies.USDT)] });
        LimitOrder? first = null;
        LimitOrder? second = null;
        sim.Quote(1000, 100.00m, 100.10m)
            .At(1500, s => first = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(8m), sim.Px(99.00m)))) // locks 792 of 1000
            .At(1600, s => second = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(8m), sim.Px(99.00m)))) // needs another 792
            .Quote(2000, 100.00m, 100.10m)
            .Run();

        Assert.Equal(OrderStatus.Accepted, first!.Status);
        Assert.Contains(second!.Status, new[] { OrderStatus.Denied, OrderStatus.Rejected });
        // 8 * 99.00 = 792 notional and the 1.584 taker fee it would be charged with: what the venue holds for the order
        // is everything the fill will take, so the rest of the balance is honestly free.
        Assert.Equal(new Money(793.584m, Currencies.USDT), sim.Account.BalanceLocked(Currencies.USDT));
    }

    [Fact]
    public void Cash_balance_never_goes_negative()
    {
        // Exactly 100.10 USDT buys 1 BTC at 100.10, but the 0.2002 taker fee is then taken from an empty balance.
        using SimHarness sim = SimHarness.Spot(new SimOptions { StartingBalances = [new Money(100.10m, Currencies.USDT)] });
        sim.Quote(1000, 100.00m, 100.10m)
            .At(1500, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m))))
            .Quote(2000, 100.00m, 100.10m)
            .Run();

        Assert.True(sim.Balance(Currencies.USDT) >= 0m, $"USDT balance is {sim.Balance(Currencies.USDT)}");
    }

    [Fact]
    public void A_cash_venue_refuses_a_derivative_rather_than_booking_it_as_spot()
    {
        using BacktestEngine engine = new();
        SimulatedExchange cash = engine.AddVenue(new SimulatedVenueConfig { Venue = TestInstruments.Sim, AccountType = AccountType.Cash });

        // A cash account settles a fill by exchanging two currencies. A perpetual has no base currency to exchange, so
        // it would trade with no margin, no leverage and a short that sells what the account never held.
        ArgumentException refused = Assert.Throws<ArgumentException>(() => cash.AddInstrument(TestInstruments.Perp()));
        Assert.Contains("cash account", refused.Message, StringComparison.Ordinal);
        Assert.Contains("accountType to margin", refused.Message, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => cash.AddInstrument(TestInstruments.InversePerp()));
        Assert.Empty(cash.Instruments);
    }

    [Fact]
    public void A_cash_venue_refuses_a_derivative_whichever_was_configured_first()
    {
        // The instrument can be added before the venue exists, in which case the venue adopts it when it is added.
        using BacktestEngine instrumentFirst = new();
        instrumentFirst.AddInstrument(TestInstruments.Perp());
        Assert.Throws<ArgumentException>(() => instrumentFirst.AddVenue(new SimulatedVenueConfig { Venue = TestInstruments.Sim, AccountType = AccountType.Cash }));

        using BacktestEngine venueFirst = new();
        venueFirst.AddVenue(new SimulatedVenueConfig { Venue = TestInstruments.Sim, AccountType = AccountType.Cash });
        Assert.Throws<ArgumentException>(() => venueFirst.AddInstrument(TestInstruments.Perp()));
    }

    [Fact]
    public void A_cash_venue_takes_spot_and_a_margin_venue_takes_the_derivative_it_refused()
    {
        using BacktestEngine engine = new();
        SimulatedExchange cash = engine.AddVenue(new SimulatedVenueConfig { Venue = TestInstruments.Sim, AccountType = AccountType.Cash });
        cash.AddInstrument(TestInstruments.Spot());
        Assert.Single(cash.Instruments);

        SimulatedExchange margin = engine.AddVenue(new SimulatedVenueConfig { Venue = TestInstruments.Alt, AccountType = AccountType.Margin });
        margin.AddInstrument(TestInstruments.Perp(TestInstruments.Alt));
        Assert.Single(margin.Instruments);
    }

    [Fact]
    public void Two_resting_orders_cannot_spend_the_same_balance()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions { BypassRisk = true, StartingBalances = [new Money(1000m, Currencies.USDT)] });
        LimitOrder? first = null;
        LimitOrder? second = null;
        LimitOrder? third = null;
        sim.Quote(1000, 100.00m, 100.10m)
            .At(1500, s => first = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(5m), sim.Px(99.00m))))   // 495 + 0.99 fee
            .At(1600, s => second = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(5m), sim.Px(99.00m))))  // another 495.99, still covered
            .At(1700, s => third = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(5m), sim.Px(99.00m))))   // nothing left to hold
            .Quote(2000, 100.00m, 100.10m)
            .Run();

        Assert.Equal(OrderStatus.Accepted, first!.Status);
        Assert.Equal(OrderStatus.Accepted, second!.Status);
        Assert.Equal(OrderStatus.Rejected, third!.Status);
        Assert.Equal("insufficient balance", Assert.IsType<OrderRejected>(third.LastEvent).Reason);
    }

    [Fact]
    public void Cancelling_a_resting_order_gives_its_funds_back()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions { BypassRisk = true, StartingBalances = [new Money(1000m, Currencies.USDT)] });
        LimitOrder? first = null;
        LimitOrder? second = null;
        sim.Quote(1000, 100.00m, 100.10m)
            .At(1500, s => first = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(9m), sim.Px(99.00m))))
            .At(1600, s => s.Cancel(first!))
            .At(1700, s => second = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(9m), sim.Px(99.00m))))
            .Quote(2000, 100.00m, 100.10m)
            .Run();

        Assert.Equal(OrderStatus.Canceled, first!.Status);
        Assert.Equal(OrderStatus.Accepted, second!.Status);
        Assert.Equal(new Money(891 + 1.782m, Currencies.USDT), sim.Account.BalanceLocked(Currencies.USDT));
    }

    [Fact]
    public void A_fill_turns_the_hold_into_the_money_it_moved()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions { StartingBalances = [new Money(1000m, Currencies.USDT)] });
        sim.Quote(1000, 100.00m, 100.10m)
            .At(1500, s => s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(5m), sim.Px(99.00m))))
            .Quote(2000, 98.00m, 98.10m)
            .Run();

        // What was held for the order is gone once the fill has taken it: the remaining balance is all free.
        Assert.Equal(5m, sim.Balance(Currencies.BTC));
        Assert.Equal(new Money(0m, Currencies.USDT), sim.Account.BalanceLocked(Currencies.USDT));
        Assert.Equal(new Money(sim.Balance(Currencies.USDT), Currencies.USDT), sim.Account.BalanceFree(Currencies.USDT));
        Assert.True(sim.Balance(Currencies.USDT) > 0m, $"USDT balance is {sim.Balance(Currencies.USDT)}");
    }

    [Fact]
    public void A_sell_holds_the_base_currency_it_has_to_deliver()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions { BypassRisk = true, StartingBalances = [new Money(4m, Currencies.BTC)] });
        LimitOrder? first = null;
        LimitOrder? second = null;
        sim.Quote(1000, 100.00m, 100.10m)
            .At(1500, s => first = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Sell, sim.Qty(3m), sim.Px(101.00m))))
            .At(1600, s => second = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Sell, sim.Qty(3m), sim.Px(101.00m))))
            .Quote(2000, 100.00m, 100.10m)
            .Run();

        Assert.Equal(OrderStatus.Accepted, first!.Status);
        Assert.Equal(OrderStatus.Rejected, second!.Status);
        // The fee for a sell comes out of the quote currency the sale brings in, so only the base currency is held.
        Assert.Equal(new Money(3m, Currencies.BTC), sim.Account.BalanceLocked(Currencies.BTC));
        Assert.Equal(new Money(1m, Currencies.BTC), sim.Account.BalanceFree(Currencies.BTC));
    }

    [Fact]
    public void A_reduce_only_exit_holds_nothing_so_a_spot_bracket_still_works()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions { StartingBalances = [new Money(1000m, Currencies.USDT)] });
        sim.Quote(1000, 100.00m, 100.10m)
            .At(1500, s => s.SubmitList(s.Orders.BracketOrder(sim.Id, OrderSide.Buy, sim.Qty(5m), sim.Px(90.00m), sim.Px(110.00m))))
            .Quote(2000, 100.00m, 100.10m)
            .Run();

        // The entry took 500.50 of the 1000 with its fee; the stop and the target are reduce-only, so they hold nothing
        // although together they would sell twice the position.
        Assert.Equal(5m, sim.Balance(Currencies.BTC));
        Assert.Equal(new Money(0m, Currencies.USDT), sim.Account.BalanceLocked(Currencies.USDT));
    }

    [Fact]
    public void An_amendment_holds_what_the_order_needs_now()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions { BypassRisk = true, StartingBalances = [new Money(1000m, Currencies.USDT)] });
        LimitOrder? order = null;
        sim.Quote(1000, 100.00m, 100.10m)
            .At(1500, s => order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(9m), sim.Px(99.00m))))
            .At(1600, s => s.Modify(order!, sim.Qty(2m), sim.Px(99.00m)))
            .Quote(2000, 100.00m, 100.10m)
            .Run();

        // 2 * 99.00 = 198 plus the 0.396 fee, not the 891 the order was submitted for.
        Assert.Equal(new Money(198.396m, Currencies.USDT), sim.Account.BalanceLocked(Currencies.USDT));
        Assert.Equal(new Money(801.604m, Currencies.USDT), sim.Account.BalanceFree(Currencies.USDT));
    }
}
