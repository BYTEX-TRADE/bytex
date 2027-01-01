using Bytex.Core.Engines;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Tests.Support;

namespace Bytex.Core.Tests.Engines;

// Why: R4.7 - the engine asked a cash account whether it could pay for an order and never asked a margin account
// whether it could hold one, so a node could submit a position its account had no margin for and learn about it from
// the venue, or from a position nobody could carry. What is pinned here is the question it now asks: the initial
// margin at the account's own leverage against the balance that is free of the margin already committed, with
// anything that reduces let through, and the figures named in the denial.
public class OrderPolicyMarginTests
{
    [Fact]
    public void A_zero_contract_face_cannot_convert_a_quote_budget()
    {
        Assert.ThrowsAny<ArgumentException>(() => Perp(0m));
    }

    [Theory]
    [InlineData(99, false)]
    [InlineData(100, true)]
    public void Quote_margin_uses_the_contract_multiplier(decimal free, bool approved)
    {
        CryptoPerpetual instrument = Perp(0.01m);
        RiskHarness h = new();
        h.Cache.AddInstrument(instrument);
        MarginAccount account = new(TestEvents.MarginState(TestIds.BinanceAccount, (Currencies.USDT, free, 0m)));
        account.SetDefaultLeverage(10m);
        h.Cache.AddAccount(account);
        h.Submit(TestOrders.Limit("QUOTE", instrument.Id, OrderSide.Buy, "1000", "2000.00", quoteQuantity: true));
        Assert.Equal(approved, h.Forwarded.Count == 1);
        Assert.Equal(!approved, h.Denied.Count == 1);
    }

    [Theory]
    [InlineData(3_000, false)]
    [InlineData(5_000, true)]
    public void Order_list_reserves_margin_for_all_members(decimal free, bool approved)
    {
        RiskHarness h = Harness(total: free, locked: 0m, leverage: 20m);
        h.SubmitList(Buy("O-ONE", "1.000"), Buy("O-TWO", "1.000"));
        if (approved)
        {
            Assert.Single(h.Forwarded);
            Assert.Empty(h.Denied);
        }
        else
        {
            Assert.Empty(h.Forwarded);
            Assert.Equal(2, h.Denied.Count);
            Assert.All(h.Denied, d => Assert.StartsWith("INSUFFICIENT_MARGIN", d.Reason, StringComparison.Ordinal));
        }
    }

    private const decimal Price = 50_000m;

    /// <summary>A perpetual on a margin account: 5% initial margin, 2.5% maintenance, leverage as the test says.</summary>
    private static CryptoPerpetual Perp(decimal multiplier = 1m) => new(new InstrumentSpec
    {
        Multiplier = new Quantity(multiplier, 2),
        Id = new MarketKey(new Symbol("BTCUSDT-PERP"), TestIds.Binance),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Swap,
        QuoteCurrency = Currencies.USDT,
        BaseCurrency = Currencies.BTC,
        SettlementCurrency = Currencies.USDT,
        PricePrecision = 2,
        SizePrecision = 3,
        PriceIncrement = new Price(0.01m, 2),
        SizeIncrement = new Quantity(0.001m, 3),
        MarginInit = 0.05m,
        MarginMaint = 0.025m,
        MakerFee = 0m,
        TakerFee = 0m,
    });

    private static RiskHarness Harness(decimal total, decimal locked, decimal leverage = 1m, OrderPolicyConfig? config = null)
    {
        CryptoPerpetual instrument = Perp();
        RiskHarness h = new(config);
        h.Cache.AddInstrument(instrument);
        MarginAccount account = new(TestEvents.MarginState(TestIds.BinanceAccount, (Currencies.USDT, total, locked)));
        account.SetDefaultLeverage(leverage);
        h.Cache.AddAccount(account);
        return h;
    }

    private static LimitOrder Buy(string id, string quantity) =>
        TestOrders.Limit(id, Perp().Id, OrderSide.Buy, quantity, "50000.00");

    [Theory]
    // 1 BTC at 50,000 is 50,000 of notional. What has to be posted is the larger of the leverage share and the
    // instrument's 5% floor: the whole 50,000 at 1x, 5,000 at 10x, 2,500 at 20x - and still 2,500 at 50x, because
    // the floor binds and leverage past 20x on this instrument buys nothing.
    [InlineData(1, 60_000, true)]
    [InlineData(1, 40_000, false)]
    [InlineData(10, 6_000, true)]
    [InlineData(10, 4_000, false)]
    [InlineData(20, 3_000, true)]
    [InlineData(20, 2_000, false)]
    [InlineData(50, 3_000, true)]
    [InlineData(50, 2_000, false)]
    public void An_order_is_judged_against_the_margin_it_needs_at_the_accounts_leverage(decimal leverage, decimal free, bool allowed)
    {
        RiskHarness h = Harness(total: free, locked: 0m, leverage: leverage);

        h.Submit(Buy("O-1", "1.000"));

        if (allowed)
        {
            Assert.Single(h.Forwarded);
            Assert.Equal(0, h.Engine.MarginDeniedCount);
        }
        else
        {
            Assert.Empty(h.Forwarded);
            OrderDenied denied = Assert.Single(h.Denied);
            Assert.StartsWith("INSUFFICIENT_MARGIN", denied.Reason, StringComparison.Ordinal);
            Assert.Contains(new Money(Price * Math.Max(1m / leverage, 0.05m), Currencies.USDT).ToString(), denied.Reason, StringComparison.Ordinal);
            Assert.Contains(new Money(free, Currencies.USDT).ToString(), denied.Reason, StringComparison.Ordinal);
            Assert.Contains($"{leverage}x", denied.Reason, StringComparison.Ordinal);
            Assert.Equal(1, h.Engine.MarginDeniedCount);
        }
    }

    [Fact]
    public void The_margin_already_committed_is_not_free_for_another_order()
    {
        // 3,000 in the account with 2,500 posted against a position it already holds: 500 free, and this order needs
        // 2,500. The venue reports committed margin as the locked part of the balance, which is what "free" means.
        RiskHarness h = Harness(total: 3_000m, locked: 2_500m);

        h.Submit(Buy("O-1", "1.000"));

        Assert.StartsWith("INSUFFICIENT_MARGIN", Assert.Single(h.Denied).Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void An_order_that_reduces_is_never_denied_for_margin()
    {
        // Nothing is free, and both of these still go: one says reduce-only, the other is the other side of a
        // position the account holds. Closing a position gives margin back rather than asking for more.
        RiskHarness h = Harness(total: 2_500m, locked: 2_500m);
        h.AddPosition(Perp(), OrderSide.Buy, "1.000", "50000.00");

        h.Submit(TestOrders.Market("O-REDUCE-ONLY", Perp().Id, OrderSide.Buy, "0.100", reduceOnly: true));
        h.Submit(TestOrders.Limit("O-CLOSING", Perp().Id, OrderSide.Sell, "1.000", "50000.00"));

        Assert.Equal(2, h.Forwarded.Count);
        Assert.Empty(h.Denied);
        Assert.Equal(0, h.Engine.MarginDeniedCount);
    }

    [Fact]
    public void A_quote_quantity_order_is_judged_on_the_size_it_converts_to()
    {
        // 50,000 USDT of a 50,000 instrument is 1 BTC, so it needs the same 2,500 at 20x as the order above and not
        // 2,500 times a price.
        RiskHarness h = Harness(total: 2_000m, locked: 0m, leverage: 20m);

        h.Submit(TestOrders.Limit("O-1", Perp().Id, OrderSide.Buy, "50000.000", "50000.00", quoteQuantity: true));

        Assert.Contains(new Money(2_500m, Currencies.USDT).ToString(), Assert.Single(h.Denied).Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_cash_account_is_judged_the_way_it_always_was()
    {
        // The margin check is for margin accounts: a cash account still answers for what the order costs, which is
        // the whole notional and not a margin fraction of it.
        RiskHarness h = new();
        h.Cache.AddInstrument(TestInstruments.BtcUsdt());
        h.Cache.AddAccount(new CashAccount(TestEvents.CashState(TestIds.BinanceAccount, (Currencies.USDT, 3_000m, 0m))));

        h.Submit(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));

        Assert.StartsWith("INSUFFICIENT_BALANCE", Assert.Single(h.Denied).Reason, StringComparison.Ordinal);
        Assert.Equal(0, h.Engine.MarginDeniedCount);
    }

    [Fact]
    public void An_engine_told_not_to_check_margin_does_not()
    {
        RiskHarness h = Harness(total: 1m, locked: 0m, config: new OrderPolicyConfig { CheckMargin = false });

        h.Submit(Buy("O-1", "1.000"));

        Assert.Single(h.Forwarded);
        Assert.Empty(h.Denied);
    }

    [Fact]
    public void A_reset_engine_starts_its_count_of_refused_margin_again()
    {
        RiskHarness h = Harness(total: 1m, locked: 0m);
        h.Submit(Buy("O-1", "1.000"));
        Assert.Equal(1, h.Engine.MarginDeniedCount);

        h.Engine.Reset();

        Assert.Equal(0, h.Engine.MarginDeniedCount);
    }

    [Fact]
    public void A_leverage_the_margin_arithmetic_cannot_use_is_refused_where_it_is_set()
    {
        MarginAccount account = new(TestEvents.MarginState(TestIds.BinanceAccount, (Currencies.USDT, 1_000m, 0m)));

        Assert.Throws<ArgumentOutOfRangeException>(() => account.SetDefaultLeverage(0m));
        Assert.Throws<ArgumentOutOfRangeException>(() => account.SetDefaultLeverage(0.5m));
        Assert.Throws<ArgumentOutOfRangeException>(() => account.SetLeverage(Perp().Id, 0m));
    }

    [Theory]
    [InlineData(49999, false)]
    [InlineData(50000, true)]
    public void Margin_for_a_reversal_covers_only_the_new_side(decimal free, bool approved)
    {
        RiskHarness h = Harness(50000m + free, 50000m);
        h.AddPosition(Perp(), OrderSide.Buy, "1.000", "50000.00");
        h.Submit(TestOrders.Limit("B", Perp().Id, OrderSide.Sell, "2.000", "50000.00"));
        Assert.Equal(approved, h.Forwarded.Count == 1);
        if (!approved)
        {
            Assert.StartsWith("INSUFFICIENT_MARGIN", Assert.Single(h.Denied).Reason, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(false, "0.500", 1250, true)]
    [InlineData(true, "0.500", 1250, true)]
    [InlineData(false, "0.500", 1249, false)]
    [InlineData(true, "0.500", 1249, false)]
    [InlineData(false, "1.000", 2500, true)]
    [InlineData(true, "1.000", 2500, false)]
    public void Independent_hedge_legs_do_not_share_a_margin_tier(bool directed, string quantity, decimal free, bool approved)
    {
        RiskHarness h = Harness(3750m + free, 3750m, 20m);
        h.Engine.ResolveOrderOms = (_, _, _) => OmsType.Hedging;
        var account = Assert.IsType<MarginAccount>(h.Cache.AccountForVenue(TestIds.Binance));
        account.MarginModel = new TieredMarginModel([new MarginTier(0, .05m, .02m), new MarginTier(100000m, .10m, .03m)]);
        var first = h.AddPosition(Perp(), OrderSide.Buy, "1.000", "50000.00", "P-1");
        h.AddPosition(Perp(), OrderSide.Buy, "0.500", "50000.00", "P-2");
        var order = Buy("ADD", quantity);

        // Only the full BTC directed at P-1 should reach the 100,000 tier.
        h.Engine.Execute(new SubmitOrder(order.ModuleHostId, order.StrategyId, order,
            directed ? first.Id : null, null, null, Guid.NewGuid(), h.Clock.Timestamp));

        Assert.Equal(approved, h.Forwarded.Count == 1);
        Assert.Equal(!approved, h.Denied.Count == 1);
    }

    [Theory]
    [InlineData("0.500", false, 1250, true)]
    [InlineData("0.500", false, 1249, false)]
    [InlineData("1.500", false, 2500, true)]
    [InlineData("1.500", false, 2499, false)]
    [InlineData("1.500", true, 11250, true)]
    [InlineData("1.500", true, 11249, false)]
    public void Directed_hedge_list_reserves_only_the_opening_part_of_each_order(
        string sellSize, bool repeatSell, decimal free, bool approved)
    {
        RiskHarness h = Harness(2500m + free, 2500m, 20m);
        h.Engine.ResolveOrderOms = (_, _, _) => OmsType.Hedging;
        var account = Assert.IsType<MarginAccount>(h.Cache.AccountForVenue(TestIds.Binance));
        account.MarginModel = new TieredMarginModel([new MarginTier(0, .05m, .02m), new MarginTier(100000m, .10m, .03m)]);
        var leg = h.AddPosition(Perp(), OrderSide.Buy, "1.000", "50000.00");
        var add = Buy("ADD", "0.500");
        var sell = TestOrders.Limit("SELL", Perp().Id, OrderSide.Sell, sellSize, "50000.00");
        List<Order> orders = [add, sell];
        if (repeatSell) { orders.Add(TestOrders.Limit("EXTEND", Perp().Id, OrderSide.Sell, sellSize, "50000.00")); }
        OrderList list = new(new OrderListId("OL-HEDGE"), orders);

        // The buy needs 1,250. The sell can close the starting long even if the buy has yet to fill.
        h.Engine.Execute(new SubmitOrderList(add.ModuleHostId, add.StrategyId, list, leg.Id, null, null, Guid.Empty, h.Clock.Timestamp));

        Assert.Equal(approved ? 1 : 0, h.Forwarded.Count);
        Assert.Equal(approved ? 0 : orders.Count, h.Denied.Count);
        Assert.All(h.Denied, d => Assert.StartsWith("INSUFFICIENT_MARGIN", d.Reason, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("50000.00", 7499, false)]
    [InlineData("50000.00", 7500, true)]
    [InlineData("60000.00", 7999, false)]
    [InlineData("60000.00", 8000, true)]
    public void Tier_crossing_prices_the_combined_entry_and_credits_the_margin_already_posted(string price, decimal free, bool approved)
    {
        decimal locked = Bytex.Core.Model.Primitives.Price.Parse(price).Value / 20m;
        RiskHarness h = Harness(locked + free, locked, 20m);
        var account = Assert.IsType<MarginAccount>(h.Cache.AccountForVenue(TestIds.Binance));
        account.MarginModel = new TieredMarginModel([new MarginTier(0, .05m, .02m), new MarginTier(100000m, .10m, .03m)]);
        h.AddPosition(Perp(), OrderSide.Buy, "1.000", price);
        h.Submit(Buy("A", "1.000"));
        Assert.Equal(approved, h.Forwarded.Count == 1);
        Assert.Equal(!approved, h.Denied.Count == 1);
    }

    [Theory]
    [InlineData("0.030", true)]
    [InlineData("0.037", false)]
    public void Exposure_after_a_flip_is_the_remaining_position_at_order_price(string amount, bool approved)
    {
        RiskHarness h = Harness(100000, 0, config: new OrderPolicyConfig
        {
            Limits = new RiskLimits { MaxExposure = RiskLimit.Of(new Money(1000, Currencies.USDT)) },
        });
        h.AddPosition(Perp(), OrderSide.Buy, "0.016", "50000.00");
        h.Cache.AddQuoteTick(new Bytex.Core.Model.Data.QuoteTick(Perp().Id, Bytex.Core.Model.Primitives.Price.Parse("50000.00"), Bytex.Core.Model.Primitives.Price.Parse("50000.00"),
            Quantity.Parse("1.000"), Quantity.Parse("1.000"), TestOrders.T0, TestOrders.T0));
        h.Submit(TestOrders.Limit("A", Perp().Id, OrderSide.Sell, amount, "50000.00"));
        Assert.Equal(approved, h.Forwarded.Count == 1);
        if (!approved)
        {
            Assert.StartsWith("EXPOSURE_LIMIT", Assert.Single(h.Denied).Reason, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("1.000", "10000", "50000.00", true)]
    [InlineData("1000.000", "500", "0.10", false)]
    [InlineData("1000.000", "500", null, false)]
    public void Reducing_quote_orders_compare_converted_size_and_keep_the_original_budget(string size, string budget, string? price, bool approved)
    {
        RiskHarness h = Harness(100000, 0);
        h.Engine.SetTradingState(TradingState.Reducing);
        h.AddPosition(Perp(), OrderSide.Buy, size, price ?? "0.10");
        Order order = price is null ? TestOrders.Market("A", Perp().Id, OrderSide.Sell, budget, quoteQuantity: true)
            : TestOrders.Limit("A", Perp().Id, OrderSide.Sell, budget, price, quoteQuantity: true);
        h.Submit(order);
        Assert.Equal(approved, h.Forwarded.Count == 1);
        Assert.Equal(Quantity.Parse(budget), order.Quantity);
    }

    private static CryptoPerpetual Inverse(bool faceLimits = false) => new(new InstrumentSpec
    {
        Id = TestIds.BtcPerp,
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Swap,
        QuoteCurrency = Currencies.USD,
        BaseCurrency = Currencies.BTC,
        SettlementCurrency = Currencies.BTC,
        IsInverse = true,
        Multiplier = new Quantity(100m, 0),
        PricePrecision = 2,
        SizePrecision = 0,
        PriceIncrement = new Price(.01m, 2),
        SizeIncrement = new Quantity(1m, 0),
        MinNotional = faceLimits ? new Money(200m, Currencies.USD) : null,
        MaxNotional = faceLimits ? new Money(500m, Currencies.USD) : null,
    });

    [Fact]
    public void Inverse_quote_budget_uses_cost_currency_for_order_and_exposure_caps()
    {
        RiskHarness h = new(new OrderPolicyConfig
        {
            MaxNotionalPerOrder = new Dictionary<MarketKey, decimal> { [TestIds.BtcPerp] = .02m },
            Limits = new RiskLimits { MaxExposure = RiskLimit.Of(new Money(.03m, Currencies.BTC)) },
        });
        h.Cache.AddInstrument(Inverse());
        LimitOrder Leg(string id) => TestOrders.Limit(id, TestIds.BtcPerp, OrderSide.Buy, "1000", "50000.00", quoteQuantity: true);
        h.Submit(Leg("A"));
        Assert.Single(h.Forwarded);
        var existing = h.AddAccepted(Leg("B"));
        h.Modify(existing, "1000");
        Assert.Empty(h.ModifyRejected);
        h.SubmitList(Leg("C"), Leg("D"));
        Assert.Equal(2, h.Denied.Count);
        Assert.All(h.Denied, denial => Assert.StartsWith("EXPOSURE_LIMIT", denial.Reason, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("1", false)]
    [InlineData("2", true)]
    [InlineData("5", true)]
    [InlineData("6", false)]
    public void Inverse_contract_face_is_checked_in_the_currency_of_the_venue_bounds(string amount, bool approved)
    {
        RiskHarness h = new();
        h.Cache.AddInstrument(Inverse(true));
        h.Submit(TestOrders.Limit("A", TestIds.BtcPerp, OrderSide.Buy, amount, "50000.00"));
        Assert.Equal(approved, h.Forwarded.Count == 1);
    }
}
