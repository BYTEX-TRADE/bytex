using Bytex.Core.Engines;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Tests.Support;

namespace Bytex.Core.Tests.Engines;

// Why: R4.14 and R4.15. The loss limit counted what had been realised and looked only at the order in front of it, so
// the two things that do the damage were both invisible to it: a position held through a fall costs the account just
// as much as one closed in it, and a strategy that holds and sends nothing is never judged at all. A limit like that
// reports a loss instead of stopping it. What is pinned here is that the open loss counts, that it is watched between
// fills, and that reaching the limit stops the engine trading rather than only denying the next order - stops it
// where a position can still be got out of, once per period, and until a host resumes it.
public class OrderPolicyLossWatchTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_quote_buy_is_checked_before_the_first_price(bool withCap)
    {
        RiskHarness h = new(new OrderPolicyConfig
        {
            MaxNotionalPerOrder = new Dictionary<MarketKey, decimal> { [TestIds.BtcUsdt] = withCap ? 1_000m : 2_000m },
        });
        h.Cache.AddInstrument(TestInstruments.BtcUsdt());
        h.Cache.AddAccount(new CashAccount(TestEvents.CashState(TestIds.BinanceAccount, (Currencies.USDT, 1_500m, 500m))));
        h.Submit(TestOrders.Market("O-OVER", TestIds.BtcUsdt, OrderSide.Buy, "1000.01", quoteQuantity: true));
        Assert.StartsWith(withCap ? "NOTIONAL_EXCEEDS_MAX_PER_ORDER" : "INSUFFICIENT_BALANCE", Assert.Single(h.Denied).Reason, StringComparison.Ordinal);
        Assert.Empty(h.Forwarded);

        h.Submit(TestOrders.Market("O-EXACT", TestIds.BtcUsdt, OrderSide.Buy, "1000.00", quoteQuantity: true));
        Assert.Single(h.Forwarded);
    }

    [Fact]
    public void A_cash_list_cannot_spend_the_same_quote_balance_twice()
    {
        RiskHarness h = Harness(new RiskLimits());
        h.SubmitList(
            TestOrders.Market("O-1", TestIds.BtcUsdt, OrderSide.Buy, "7500.00", quoteQuantity: true),
            TestOrders.Limit("O-2", TestIds.BtcUsdt, OrderSide.Buy, "0.100", "50000.00"));
        Assert.Empty(h.Forwarded);
        Assert.Equal(2, h.Denied.Count);
        Assert.All(h.Denied, d => Assert.StartsWith("INSUFFICIENT_BALANCE", d.Reason, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(null, "65000.00")]
    [InlineData("1.300", null)]
    [InlineData("1.100", "46000.00")]
    public void An_amendment_checks_the_resulting_order_against_its_cap(string? quantity, string? price)
    {
        RiskHarness h = new(new OrderPolicyConfig
        {
            MaxNotionalPerOrder = new Dictionary<MarketKey, decimal> { [TestIds.BtcUsdt] = 50_000m },
        });
        h.Cache.AddInstrument(TestInstruments.BtcUsdt());
        Order order = h.AddAccepted(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "0.800", "40000.00"));
        h.Modify(order, quantity, price);
        Assert.Empty(h.Forwarded);
        Assert.StartsWith("NOTIONAL_EXCEEDS_MAX_PER_ORDER", Assert.Single(h.ModifyRejected).Reason, StringComparison.Ordinal);
        Assert.Equal(Quantity.Parse("0.800"), order.Quantity);
        Assert.Equal(Price.Parse("40000.00"), order.Price);
        h.Modify(order, "1.000", "50000.00");
        Assert.Single(h.Forwarded);
    }

    [Fact]
    public void First_observed_equity_remains_the_period_basis_after_late_account_arrival()
    {
        RiskHarness h = new(new OrderPolicyConfig
        {
            Limits = new RiskLimits { MaxExposure = RiskLimit.PercentOfEquity(10m), MaxLossPerPeriod = RiskLimit.PercentOfEquity(5m) },
        });
        h.Cache.AddInstrument(TestInstruments.BtcUsdt());
        h.Submit(Adds("O-1"));
        CashAccount account = new(TestEvents.CashState(TestIds.BinanceAccount, (Currencies.USDT, 10_000m, 0m)));
        h.Cache.AddAccount(account);
        h.Submit(Adds("O-2"));
        account.Apply(TestEvents.CashState(TestIds.BinanceAccount, (Currencies.USDT, 20_000m, 0m)));
        h.Submit(TestOrders.Limit("O-3", TestIds.BtcUsdt, OrderSide.Buy, "0.030", "50000.00"));
        Assert.StartsWith("EXPOSURE_LIMIT", Assert.Single(h.Denied).Reason, StringComparison.Ordinal);

        OpenLong(h);
        PriceIs(h, "49400.00");
        Assert.Equal(TradingState.Reducing, h.Engine.TradingState);
    }

    [Fact]
    public void A_loss_flatten_cancels_the_locally_emulated_market()
    {
        RiskHarness h = Harness(new RiskLimits { MaxLossPerPeriod = RiskLimit.Of(Thousand), OnLossLimit = LossLimitBreach.Flatten });
        OpenLong(h);
        Order order = TestOrders.StopMarket("O-LOCAL", TestIds.BtcUsdt, OrderSide.Buy, "0.100", "55000.00");
        h.Cache.AddOrder(order);
        order.Apply(new OrderEmulated(order.ModuleHostId, order.StrategyId, order.MarketKey,
            order.ClientOrderId, Guid.NewGuid(), h.Clock.Timestamp, h.Clock.Timestamp));
        h.Cache.UpdateOrder(order);
        PriceIs(h, "48000.00");
        CancelAllOrders cancel = Assert.Single(h.Forwarded.OfType<CancelAllOrders>());
        Assert.Equal(order.StrategyId, cancel.StrategyId);
        Assert.Equal(order.MarketKey, cancel.MarketKey);
    }

    private static readonly Money Thousand = new(1_000m, Currencies.USDT);

    private static RiskHarness Harness(RiskLimits limits, decimal equity = 10_000m)
    {
        RiskHarness h = new(new OrderPolicyConfig { Limits = limits });
        h.Cache.AddInstrument(TestInstruments.BtcUsdt());
        h.Cache.AddAccount(new CashAccount(TestEvents.CashState(TestIds.BinanceAccount, (Currencies.USDT, equity, 0m), (Currencies.BTC, 10m, 0m))));
        return h;
    }

    /// <summary>A long position of one bitcoin opened at 50,000, which is what the price is then moved against.</summary>
    private static void OpenLong(RiskHarness h) =>
        h.AddPosition(TestInstruments.BtcUsdt(), OrderSide.Buy, "1.000", "50000.00", positionId: "P-OPEN");

    /// <summary>Publishes a price, the way a venue does: the engine's watch is driven by exactly this.</summary>
    private static void PriceIs(RiskHarness h, string price)
    {
        QuoteTick quote = new(TestIds.BtcUsdt, Price.Parse(price), Price.Parse(price), Quantity.Parse("1.000"), Quantity.Parse("1.000"), h.Clock.Timestamp, h.Clock.Timestamp);
        h.Cache.AddQuoteTick(quote);
        h.Bus.Publish(Topics.Quotes(TestIds.BtcUsdt), quote);
    }

    [Fact]
    public void Mark_only_loss_triggers_reducing_without_a_quote_or_trade()
    {
        RiskHarness h = Harness(new RiskLimits { MaxLossPerPeriod = RiskLimit.Of(Thousand) });
        OpenLong(h);
        MarkPriceUpdate mark = new(TestIds.BtcUsdt, Price.Parse("49000"), h.Clock.Timestamp, h.Clock.Timestamp);
        h.Cache.AddMarkPrice(mark);
        h.Bus.Publish(Topics.MarkPrices(TestIds.BtcUsdt), mark);
        Assert.Equal(TradingState.Reducing, h.Engine.TradingState);
        Assert.Equal(1, h.Engine.LossLimitStoppedCount);
    }

    private static Order Adds(string id) => TestOrders.Limit(id, TestIds.BtcUsdt, OrderSide.Buy, "0.010", "50000.00");

    private static Order GetsOut(string id) => TestOrders.Market(id, TestIds.BtcUsdt, OrderSide.Sell, "1.000");

    [Theory]
    [InlineData("49200.00", true)]  // 800 down: inside the limit
    [InlineData("49000.00", false)] // 1,000 down: the limit is reached, not merely passed
    [InlineData("45000.00", false)]
    public void What_an_open_position_is_down_counts_towards_the_limit(string price, bool allowed)
    {
        // Told only to deny, so that the reason on the order is the loss limit itself rather than the state the
        // engine would otherwise have put itself into: what it does about a breach is the subject further down.
        RiskHarness h = Harness(new RiskLimits { MaxLossPerPeriod = RiskLimit.Of(Thousand), OnLossLimit = LossLimitBreach.DenyAdds });
        OpenLong(h);
        PriceIs(h, price);

        h.Submit(Adds("O-1"));

        if (allowed)
        {
            Assert.Single(h.Forwarded);
            Assert.Equal(0, h.Engine.LossLimitDeniedCount);
            Assert.Equal(TradingState.Active, h.Engine.TradingState);
        }
        else
        {
            Assert.Empty(h.Forwarded);
            Assert.StartsWith("LOSS_LIMIT", Assert.Single(h.Denied).Reason, StringComparison.Ordinal);
            Assert.Contains("realised and open", Assert.Single(h.Denied).Reason, StringComparison.Ordinal);
            Assert.Equal(1, h.Engine.LossLimitDeniedCount);
        }
    }

    [Fact]
    public void What_is_realised_and_what_is_open_are_counted_together()
    {
        // 600 realised and 600 open is 1,200: neither half reaches the limit on its own.
        RiskHarness h = Harness(new RiskLimits { MaxLossPerPeriod = RiskLimit.Of(Thousand), OnLossLimit = LossLimitBreach.DenyAdds });
        h.AddPosition(TestInstruments.BtcUsdt(), OrderSide.Buy, "1.000", "50000.00", positionId: "P-CLOSED");
        h.Cache.Position(new PositionId("P-CLOSED"))!
            .Apply(TestEvents.Filled(TestOrders.Market("O-CLOSE", TestIds.BtcUsdt, OrderSide.Sell, "1.000"), "T-CLOSE", "1.000", "49400.00", positionId: new PositionId("P-CLOSED")));
        OpenLong(h);
        PriceIs(h, "49400.00");

        h.Submit(Adds("O-1"));

        Assert.Empty(h.Forwarded);
        Assert.Contains(new Money(1_200m, Currencies.USDT).ToString(), Assert.Single(h.Denied).Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_position_moving_against_the_node_stops_it_trading_with_no_order_in_sight()
    {
        // Nothing is submitted at all here: the whole point is that the engine sees the loss between fills.
        RiskHarness h = Harness(new RiskLimits { MaxLossPerPeriod = RiskLimit.Of(Thousand) });
        OpenLong(h);

        PriceIs(h, "49500.00");
        Assert.Equal(TradingState.Active, h.Engine.TradingState);
        Assert.Equal(0, h.Engine.LossLimitStoppedCount);

        h.Clock.SetTime(h.Clock.Timestamp + TimeSpan.FromMinutes(1));
        PriceIs(h, "48500.00");

        Assert.Equal(TradingState.Reducing, h.Engine.TradingState);
        Assert.Equal(1, h.Engine.LossLimitStoppedCount);

        // Stopped where a position can still be got out of: what adds is denied, what closes goes through.
        h.Submit(Adds("O-ADD"));
        h.Submit(GetsOut("O-OUT"));

        Assert.StartsWith("TRADING_REDUCING", Assert.Single(h.Denied).Reason, StringComparison.Ordinal);
        Assert.Single(h.Forwarded);
    }

    [Fact]
    public void The_watch_runs_no_more_often_than_its_interval()
    {
        RiskHarness h = new(new OrderPolicyConfig
        {
            Limits = new RiskLimits { MaxLossPerPeriod = RiskLimit.Of(Thousand) },
            LossWatchInterval = TimeSpan.FromSeconds(10),
        });
        h.Cache.AddInstrument(TestInstruments.BtcUsdt());
        h.Cache.AddAccount(new CashAccount(TestEvents.CashState(TestIds.BinanceAccount, (Currencies.USDT, 10_000m, 0m))));

        for (int i = 0; i < 5; i++)
        {
            h.Clock.SetTime(h.Clock.Timestamp + TimeSpan.FromSeconds(1));
            PriceIs(h, "50000.00");
        }

        Assert.Equal(1, h.Engine.LossWatchCount);

        h.Clock.SetTime(h.Clock.Timestamp + TimeSpan.FromSeconds(10));
        PriceIs(h, "50000.00");

        Assert.Equal(2, h.Engine.LossWatchCount);
    }

    [Fact]
    public void A_node_with_no_loss_limit_watches_nothing()
    {
        RiskHarness h = Harness(new RiskLimits { MaxExposure = RiskLimit.Of(Thousand) });
        OpenLong(h);

        for (int i = 0; i < 10; i++)
        {
            h.Clock.SetTime(h.Clock.Timestamp + TimeSpan.FromMinutes(1));
            PriceIs(h, "10000.00");
        }

        Assert.Equal(0, h.Engine.LossWatchCount);
        Assert.Equal(TradingState.Active, h.Engine.TradingState);
    }

    [Fact]
    public void A_limit_told_only_to_deny_never_touches_the_trading_state()
    {
        RiskHarness h = Harness(new RiskLimits { MaxLossPerPeriod = RiskLimit.Of(Thousand), OnLossLimit = LossLimitBreach.DenyAdds });
        OpenLong(h);
        PriceIs(h, "45000.00");

        Assert.Equal(TradingState.Active, h.Engine.TradingState);
        Assert.Equal(0, h.Engine.LossLimitStoppedCount);

        h.Submit(Adds("O-1"));
        Assert.StartsWith("LOSS_LIMIT", Assert.Single(h.Denied).Reason, StringComparison.Ordinal);
        Assert.Equal(TradingState.Active, h.Engine.TradingState);

        // And the order after it is judged on its own merits: the loss recovers and it goes through.
        h.Clock.SetTime(h.Clock.Timestamp + TimeSpan.FromMinutes(1));
        PriceIs(h, "50000.00");
        h.Submit(Adds("O-2"));

        Assert.Single(h.Forwarded);
    }

    [Fact]
    public void The_engine_stops_itself_once_in_a_period_and_a_host_that_resumes_it_is_not_overruled()
    {
        RiskHarness h = Harness(new RiskLimits { MaxLossPerPeriod = RiskLimit.Of(Thousand), LossPeriod = TimeSpan.FromDays(1) });
        OpenLong(h);
        PriceIs(h, "45000.00");

        Assert.Equal(TradingState.Reducing, h.Engine.TradingState);

        // What a host does through TradingNode.Resume.
        h.Engine.SetTradingState(TradingState.Active);
        for (int i = 0; i < 5; i++)
        {
            h.Clock.SetTime(h.Clock.Timestamp + TimeSpan.FromMinutes(1));
            PriceIs(h, "44000.00");
        }

        Assert.Equal(TradingState.Active, h.Engine.TradingState);
        Assert.Equal(1, h.Engine.LossLimitStoppedCount);

        // The limit still stands, though: the rest of the period is judged order by order.
        h.Submit(Adds("O-1"));
        Assert.StartsWith("LOSS_LIMIT", Assert.Single(h.Denied).Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_new_period_opens_where_the_positions_stand_so_an_old_loss_does_not_trip_it_again()
    {
        RiskHarness h = Harness(new RiskLimits { MaxLossPerPeriod = RiskLimit.Of(Thousand), LossPeriod = TimeSpan.FromDays(1) });
        OpenLong(h);
        PriceIs(h, "45000.00");

        Assert.Equal(TradingState.Reducing, h.Engine.TradingState);
        h.Engine.SetTradingState(TradingState.Active);

        // A day later the position is still 5,000 down, and that loss belongs to the period it happened in: the new
        // period opens where the position stands, so only what it loses from here counts against the new day.
        h.Clock.SetTime(TestOrders.T0 + TimeSpan.FromDays(1));
        PriceIs(h, "45000.00");

        Assert.Equal(TradingState.Active, h.Engine.TradingState);
        h.Submit(Adds("O-1"));
        Assert.Single(h.Forwarded);

        // And a fall of a further 1,000 inside the new period does stop it.
        h.Clock.SetTime(h.Clock.Timestamp + TimeSpan.FromMinutes(1));
        PriceIs(h, "44000.00");

        Assert.Equal(TradingState.Reducing, h.Engine.TradingState);
        Assert.Equal(2, h.Engine.LossLimitStoppedCount);
    }

    [Fact]
    public void A_bypassed_engine_watches_nothing()
    {
        RiskHarness h = new(new OrderPolicyConfig { Bypass = true, Limits = new RiskLimits { MaxLossPerPeriod = RiskLimit.Of(Thousand) } });
        h.Cache.AddInstrument(TestInstruments.BtcUsdt());
        h.Cache.AddAccount(new CashAccount(TestEvents.CashState(TestIds.BinanceAccount, (Currencies.USDT, 10_000m, 0m))));
        OpenLong(h);
        PriceIs(h, "40000.00");

        Assert.Equal(0, h.Engine.LossWatchCount);
        Assert.Equal(TradingState.Active, h.Engine.TradingState);
    }

    // Why: stopping is not closing. A node that stops itself holds what it held, and the account goes on losing on the
    // very position that breached the limit until a person closes it - which is half a kill switch. Flatten is the
    // other half, and because it closes someone's position without being asked at the moment it happens, it is never
    // a default and everything it does has to be visible.
    [Fact]
    public void Flatten_takes_the_book_off_the_venue_when_the_limit_is_reached()
    {
        RiskHarness h = Harness(new RiskLimits { MaxLossPerPeriod = RiskLimit.Of(Thousand), OnLossLimit = LossLimitBreach.Flatten });
        OpenLong(h);
        LimitOrder resting = h.AddAccepted(TestOrders.Limit("O-RESTING", TestIds.BtcUsdt, OrderSide.Buy, "0.500", "48000.00"));

        h.Clock.SetTime(h.Clock.Timestamp + TimeSpan.FromMinutes(1));
        PriceIs(h, "48500.00");

        // Stopped, as StopTrading would, and then emptied: the resting order cancelled and the position sent a
        // closing order of exactly its size, reduce-only, so it can never open the other side.
        Assert.Equal(TradingState.Reducing, h.Engine.TradingState);
        Assert.Equal(1, h.Engine.LossLimitStoppedCount);
        Assert.Equal(1, h.Engine.LossLimitFlattenedCount);

        Assert.Single(h.Forwarded.OfType<CancelAllOrders>());
        SubmitOrder closing = Assert.Single(h.Forwarded.OfType<SubmitOrder>());
        Assert.Equal(OrderSide.Sell, closing.Order.Side);
        Assert.Equal(Quantity.Parse("1.000"), closing.Order.Quantity);
        Assert.True(closing.Order.IsReduceOnly, "the closing order could open a position");
        Assert.Equal(OrderType.Market, closing.Order.Type);
        Assert.Contains("LOSS_LIMIT_FLATTEN", closing.Order.Tags);
        Assert.Equal(new PositionId("P-OPEN"), closing.PositionId);
        Assert.Equal(resting.StrategyId, closing.StrategyId);
    }

    [Fact]
    public void Flatten_is_not_what_happens_unless_it_was_asked_for()
    {
        // The default stops and leaves the position alone: closing it is a decision a host makes, not a default.
        RiskHarness h = Harness(new RiskLimits { MaxLossPerPeriod = RiskLimit.Of(Thousand) });
        OpenLong(h);

        h.Clock.SetTime(h.Clock.Timestamp + TimeSpan.FromMinutes(1));
        PriceIs(h, "48500.00");

        Assert.Equal(TradingState.Reducing, h.Engine.TradingState);
        Assert.Equal(0, h.Engine.LossLimitFlattenedCount);
        Assert.Empty(h.Forwarded);
    }

    [Fact]
    public void Flatten_closes_every_position_once_and_only_once()
    {
        // Two instruments, and a second price after the breach: the closing orders go out on the first breach and the
        // engine does not send them again - a position closed twice would open the other side.
        RiskHarness h = Harness(new RiskLimits { MaxLossPerPeriod = RiskLimit.Of(Thousand), OnLossLimit = LossLimitBreach.Flatten });
        h.Cache.AddInstrument(TestInstruments.EthUsdt());
        OpenLong(h);
        h.AddPosition(TestInstruments.EthUsdt(), OrderSide.Sell, "10.000", "3000.00", positionId: "P-ETH");

        h.Clock.SetTime(h.Clock.Timestamp + TimeSpan.FromMinutes(1));
        PriceIs(h, "48500.00");
        Assert.Equal(2, h.Engine.LossLimitFlattenedCount);

        h.Clock.SetTime(h.Clock.Timestamp + TimeSpan.FromMinutes(1));
        PriceIs(h, "48000.00");

        Assert.Equal(2, h.Engine.LossLimitFlattenedCount);
        Assert.Equal(2, h.Forwarded.OfType<SubmitOrder>().Count());
        Assert.Equal([OrderSide.Sell, OrderSide.Buy], h.Forwarded.OfType<SubmitOrder>().Select(c => c.Order.Side));
    }

    [Fact]
    public void A_reset_engine_has_closed_nothing()
    {
        // A count that survived a reset would be another run's, and the number of positions a limit closed is
        // something a report puts its name to.
        RiskHarness h = Harness(new RiskLimits { MaxLossPerPeriod = RiskLimit.Of(Thousand), OnLossLimit = LossLimitBreach.Flatten });
        OpenLong(h);
        h.Clock.SetTime(h.Clock.Timestamp + TimeSpan.FromMinutes(1));
        PriceIs(h, "48500.00");
        Assert.Equal(1, h.Engine.LossLimitFlattenedCount);

        h.Engine.Reset();

        Assert.Equal(0, h.Engine.LossLimitFlattenedCount);
        Assert.Equal(0, h.Engine.LossLimitStoppedCount);
    }

    [Fact]
    public void A_closing_order_the_engine_sent_itself_is_not_denied_by_the_state_it_just_set()
    {
        // The orders go through this engine, and it has just put itself into Reducing: an engine that denied its own
        // closing orders would stop the node and leave the position open, which is the thing Flatten exists to fix.
        RiskHarness h = Harness(new RiskLimits { MaxLossPerPeriod = RiskLimit.Of(Thousand), OnLossLimit = LossLimitBreach.Flatten });
        OpenLong(h);

        h.Clock.SetTime(h.Clock.Timestamp + TimeSpan.FromMinutes(1));
        PriceIs(h, "48500.00");

        Assert.Empty(h.Denied);
        Assert.Single(h.Forwarded.OfType<SubmitOrder>());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Opening_equity_includes_spot_holdings_or_unrealized_margin_pnl(bool cash)
    {
        RiskHarness h = new(new OrderPolicyConfig { Limits = new RiskLimits { MaxLossPerPeriod = RiskLimit.PercentOfEquity(2m) } });
        var instrument = TestInstruments.BtcUsdt();
        h.Cache.AddInstrument(instrument);
        if (cash)
        {
            h.Cache.AddAccount(new CashAccount(TestEvents.CashState(TestIds.BinanceAccount, (Currencies.USDT, 10000m, 0m), (Currencies.BTC, 1m, 0m))));
        }
        else
        {
            h.Cache.AddAccount(new MarginAccount(TestEvents.MarginState(TestIds.BinanceAccount, (Currencies.USDT, 20000m, 0m))));
        }

        h.Engine.Start();
        h.AddPosition(instrument, OrderSide.Buy, "1.000", cash ? "90000.00" : "10000.00");
        h.Clock.SetTime(TestOrders.T0 + TimeSpan.FromDays(1));
        PriceIs(h, "90000.00");
        h.Clock.SetTime(h.Clock.Timestamp + TimeSpan.FromMinutes(1));
        PriceIs(h, "89100.00");
        Assert.Equal(TradingState.Active, h.Engine.TradingState);
        h.Clock.SetTime(h.Clock.Timestamp + TimeSpan.FromMinutes(1));
        PriceIs(h, "88000.00");
        Assert.Equal(TradingState.Reducing, h.Engine.TradingState);
    }

    // From a position opened before the engine had a price for it, and from a holdings snapshot with no position.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Opening_equity_includes_shares_held_in_a_cash_account(bool reported)
    {
        RiskHarness h = new(new OrderPolicyConfig { Limits = new RiskLimits { MaxLossPerPeriod = RiskLimit.PercentOfEquity(5m) } });
        Equity shares = Shares();
        h.Cache.AddInstrument(shares);
        // 900 shares bought at 100 out of 100,000: the cash is spent and the shares are not a balance.
        AccountState state = TestEvents.CashState(TestIds.BinanceAccount, (Currencies.USDT, 10_000m, 0m));
        h.Cache.AddAccount(new CashAccount(reported ? state with { Securities = [new SecurityBalance(shares.Id, 900m, 0m)] } : state));
        if (!reported)
        {
            h.AddPosition(shares, OrderSide.Buy, "900", "100.00");
        }

        h.Engine.Start();

        void Quoted(string price)
        {
            QuoteTick quote = new(shares.Id, Price.Parse(price), Price.Parse(price), Quantity.Parse("1"), Quantity.Parse("1"), h.Clock.Timestamp, h.Clock.Timestamp);
            h.Cache.AddQuoteTick(quote);
            h.Bus.Publish(Topics.Quotes(shares.Id), quote);
        }

        Quoted("100.00");
        h.Clock.SetTime(TestOrders.T0 + TimeSpan.FromDays(1));
        Quoted("100.00");
        if (reported)
        {
            h.AddPosition(shares, OrderSide.Buy, "900", "100.00");
        }

        h.Clock.SetTime(h.Clock.Timestamp + TimeSpan.FromMinutes(1));
        Quoted("99.00"); // 900 lost of 100,000
        Assert.Equal(TradingState.Active, h.Engine.TradingState);

        h.Clock.SetTime(h.Clock.Timestamp + TimeSpan.FromMinutes(1));
        Quoted("94.00"); // 5,400 lost
        Assert.Equal(TradingState.Reducing, h.Engine.TradingState);
    }

    // The opening equity of the first period is taken before any price: the shares are added when one arrives.
    [Fact]
    public void Shares_priced_after_the_start_are_added_to_the_opening_equity()
    {
        RiskHarness h = new(new OrderPolicyConfig { Limits = new RiskLimits { MaxLossPerPeriod = RiskLimit.PercentOfEquity(5m) } });
        Equity shares = Shares();
        h.Cache.AddInstrument(shares);
        h.Cache.AddAccount(new CashAccount(TestEvents.CashState(TestIds.BinanceAccount, (Currencies.USDT, 10_000m, 0m))));
        h.AddPosition(shares, OrderSide.Buy, "900", "100.00");
        h.Engine.Start();

        foreach (string price in new[] { "100.00", "99.00" })
        {
            QuoteTick quote = new(shares.Id, Price.Parse(price), Price.Parse(price), Quantity.Parse("1"), Quantity.Parse("1"), h.Clock.Timestamp, h.Clock.Timestamp);
            h.Cache.AddQuoteTick(quote);
            h.Bus.Publish(Topics.Quotes(shares.Id), quote);
            h.Clock.SetTime(h.Clock.Timestamp + TimeSpan.FromMinutes(1));
        }

        Assert.Equal(TradingState.Active, h.Engine.TradingState);
    }

    private static Equity Shares() => new(new InstrumentSpec
    {
        Id = MarketKey.Parse("bx-market:v2/BINANCE/ACME"),
        AssetClass = AssetClass.Equity,
        InstrumentClass = InstrumentClass.Spot,
        QuoteCurrency = Currencies.USDT,
        PricePrecision = 2,
        SizePrecision = 0,
        PriceIncrement = new Price(0.01m, 2),
        SizeIncrement = new Quantity(1m, 0),
        EventTime = TestOrders.T0,
        CreatedTime = TestOrders.T0,
    });

    [Theory]
    [InlineData(1, false)]
    [InlineData(100, true)]
    public void Emergency_flatten_sends_one_close_per_position_despite_rate_or_policy_cap(int rate, bool capped)
    {
        RiskHarness h = new(new OrderPolicyConfig
        {
            Limits = new RiskLimits { MaxLossPerPeriod = RiskLimit.Of(Thousand), OnLossLimit = LossLimitBreach.Flatten },
            MaxOrderSubmitRate = rate,
            MaxNotionalPerOrder = new Dictionary<MarketKey, decimal> { [TestIds.BtcUsdt] = capped ? 100m : 100000m },
        });
        h.Cache.AddInstrument(TestInstruments.BtcUsdt());
        h.Cache.AddInstrument(TestInstruments.EthUsdt());
        h.Cache.AddAccount(new MarginAccount(TestEvents.MarginState(TestIds.BinanceAccount, (Currencies.USDT, 10000m, 0m))));
        OpenLong(h);
        h.AddPosition(TestInstruments.EthUsdt(), OrderSide.Buy, "1.000", "3000.00", "P-ETH");
        PriceIs(h, "48000.00");
        Assert.Equal(2, h.Forwarded.OfType<SubmitOrder>().Count());
        Assert.Empty(h.Denied);
        Assert.Equal(2, h.Engine.LossLimitFlattenedCount);
    }

    [Fact]
    public void Emergency_flatten_targets_each_hedge_leg_even_when_net_flat()
    {
        RiskHarness h = new(new OrderPolicyConfig
        {
            Limits = new RiskLimits { MaxLossPerPeriod = RiskLimit.Of(Thousand), OnLossLimit = LossLimitBreach.Flatten },
        });
        h.Cache.AddInstrument(TestInstruments.BtcUsdt());
        h.Cache.AddAccount(new MarginAccount(TestEvents.MarginState(TestIds.BinanceAccount, (Currencies.USDT, 10000m, 0m))));
        OpenLong(h);
        h.AddPosition(TestInstruments.BtcUsdt(), OrderSide.Sell, "1.000", "47000.00", "P-SHORT");
        PriceIs(h, "48000.00");
        var closes = h.Forwarded.OfType<SubmitOrder>().ToArray();
        Assert.Equal(2, closes.Length);
        Assert.Empty(h.Denied);
        Assert.All(closes, command =>
        {
            var held = h.Cache.Position(command.PositionId!.Value)!;
            Assert.True(held.IsOppositeSide(command.Order.Side));
            Assert.Equal(held.Quantity, command.Order.Quantity);
            Assert.True(command.Order.IsReduceOnly);
        });
    }
}
