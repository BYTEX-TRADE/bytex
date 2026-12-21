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

// Why: risk.md - "Modifications are checked for precision and limits on the new values"; a refused
// modification must come back as OrderModifyRejected (never OrderDenied) and must not reach the venue.
public class OrderPolicyModifyOrderTests
{
    private static CurrencyPair Limited() => TestInstruments.BtcUsdt(
        minQuantity: Quantity.Parse("0.010"),
        maxQuantity: Quantity.Parse("100.000"),
        minPrice: Price.Parse("1.00"),
        maxPrice: Price.Parse("500000.00"));

    private static RiskHarness Harness()
    {
        RiskHarness h = new();
        h.Cache.AddInstrument(Limited());
        return h;
    }

    private static void AssertRejected(RiskHarness h, string reasonPrefix)
    {
        Assert.Empty(h.Forwarded);
        Assert.Empty(h.Denied);
        OrderModifyRejected rejected = Assert.Single(h.ModifyRejected);
        Assert.StartsWith(reasonPrefix, rejected.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Valid_modification_of_an_open_order_is_forwarded()
    {
        RiskHarness h = Harness();
        LimitOrder order = h.AddAccepted(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));

        ModifyOrder command = h.Modify(order, quantity: "2.000", price: "49000.00");

        Assert.Same(command, Assert.Single(h.Forwarded));
        Assert.Empty(h.Events);
    }

    [Fact]
    public void Modification_of_an_order_still_in_flight_is_forwarded()
    {
        RiskHarness h = Harness();
        LimitOrder order = TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00");
        h.Cache.AddOrder(order);
        order.Apply(TestEvents.Submitted(order));

        ModifyOrder command = h.Modify(order, price: "49000.00");

        Assert.Same(command, Assert.Single(h.Forwarded));
    }

    [Fact]
    public void Modification_of_an_order_unknown_to_the_cache_is_dropped_without_an_event()
    {
        RiskHarness h = Harness();
        LimitOrder neverCached = TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00");

        h.Modify(neverCached, price: "49000.00");

        Assert.Empty(h.Forwarded);
        Assert.Empty(h.Events);
    }

    [Fact]
    public void Modification_of_a_closed_order_is_rejected()
    {
        RiskHarness h = Harness();
        LimitOrder order = h.AddAccepted(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));
        order.Apply(TestEvents.Canceled(order));

        h.Modify(order, price: "49000.00");

        AssertRejected(h, "order already closed");
    }

    [Fact]
    public void Modification_while_a_previous_update_is_pending_is_rejected()
    {
        RiskHarness h = Harness();
        LimitOrder order = h.AddAccepted(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));
        order.Apply(TestEvents.PendingUpdate(order));

        h.Modify(order, price: "49000.00");

        AssertRejected(h, "order already PendingUpdate");
    }

    [Fact]
    public void Modification_while_a_cancel_is_pending_is_rejected()
    {
        RiskHarness h = Harness();
        LimitOrder order = h.AddAccepted(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));
        order.Apply(TestEvents.PendingCancel(order));

        h.Modify(order, price: "49000.00");

        AssertRejected(h, "order already PendingCancel");
    }

    [Theory]
    [InlineData("1.0001", "QUANTITY_PRECISION")]
    [InlineData("0.000", "QUANTITY_ZERO")]
    [InlineData("100.001", "QUANTITY_EXCEEDS_MAX")]
    [InlineData("0.009", "QUANTITY_LESS_THAN_MIN")]
    public void New_quantity_is_checked_like_an_order_quantity(string quantity, string expectedReason)
    {
        RiskHarness h = Harness();
        LimitOrder order = h.AddAccepted(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));

        h.Modify(order, quantity: quantity);

        AssertRejected(h, expectedReason);
    }

    [Theory]
    [InlineData("100.000")]
    [InlineData("0.010")]
    public void New_quantity_on_a_limit_is_accepted(string quantity)
    {
        RiskHarness h = Harness();
        LimitOrder order = h.AddAccepted(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));

        ModifyOrder command = h.Modify(order, quantity: quantity);

        Assert.Same(command, Assert.Single(h.Forwarded));
    }

    [Theory]
    [InlineData("50000.001", "PRICE_PRECISION")]
    [InlineData("0.00", "PRICE_NOT_POSITIVE")]
    [InlineData("500000.01", "PRICE_EXCEEDS_MAX")]
    [InlineData("0.99", "PRICE_LESS_THAN_MIN")]
    public void New_price_is_checked_like_an_order_price(string price, string expectedReason)
    {
        RiskHarness h = Harness();
        LimitOrder order = h.AddAccepted(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));

        h.Modify(order, price: price);

        AssertRejected(h, expectedReason);
    }

    [Theory]
    [InlineData("50000.001", "PRICE_PRECISION")]
    [InlineData("-5.00", "PRICE_NOT_POSITIVE")]
    [InlineData("500000.01", "PRICE_EXCEEDS_MAX")]
    public void New_trigger_price_is_checked_like_an_order_price(string trigger, string expectedReason)
    {
        RiskHarness h = Harness();
        StopMarketOrder order = h.AddAccepted(TestOrders.StopMarket("O-1", TestIds.BtcUsdt, OrderSide.Sell, "1.000", "45000.00"));

        h.Modify(order, trigger: trigger);

        AssertRejected(h, expectedReason);
    }

    [Fact]
    public void Rejection_event_carries_the_order_identity_venue_id_and_account()
    {
        RiskHarness h = Harness();
        LimitOrder order = h.AddAccepted(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));

        h.Modify(order, quantity: "1000.000");

        OrderModifyRejected rejected = Assert.Single(h.ModifyRejected);
        Assert.Equal(order.ClientOrderId, rejected.ClientOrderId);
        Assert.Equal(new VenueOrderId("V-O-1"), rejected.VenueOrderId);
        Assert.Equal(TestIds.BinanceAccount, rejected.AccountId);
        Assert.Equal(TestIds.Strategy, rejected.StrategyId);
        Assert.Equal(h.Clock.Timestamp, rejected.EventTime);
        Assert.Equal(1, h.Engine.DeniedCount);
    }

    [Fact]
    public void Rejection_leaves_the_order_open_when_applied()
    {
        RiskHarness h = Harness();
        LimitOrder order = h.AddAccepted(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));
        h.Modify(order, quantity: "1000.000");

        order.Apply(Assert.Single(h.ModifyRejected));

        Assert.Equal(OrderStatus.Accepted, order.Status);
        Assert.Equal(Quantity.Parse("1.000"), order.Quantity);
    }

    [Theory]
    [InlineData("1000.00", true)]
    [InlineData("3.00", false)]
    public void Quote_amendments_keep_quote_units_and_enforce_the_quote_minimum(string amount, bool allowed)
    {
        RiskHarness h = new();
        h.Cache.AddInstrument(TestInstruments.BtcUsdt(maxQuantity: Quantity.Parse("1.000"), minNotional: new Money(5m, Currencies.USDT)));
        var order = h.AddAccepted(TestOrders.Limit("A", TestIds.BtcUsdt, OrderSide.Buy, "500.00", "50000.00", quoteQuantity: true));
        h.Modify(order, amount);
        Assert.Equal(allowed, h.Forwarded.Count == 1);
        Assert.Equal(!allowed, h.ModifyRejected.Count == 1);
    }

    [Fact]
    public void Replacement_total_below_executed_quantity_never_reaches_the_venue()
    {
        RiskHarness h = new();
        h.Cache.AddInstrument(TestInstruments.BtcUsdt());
        var order = h.AddAccepted(TestOrders.Limit("A", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));
        order.Apply(TestEvents.Filled(order, "F", "0.600", "50000.00"));
        h.Cache.UpdateOrder(order);
        h.Modify(order, "0.500");
        Assert.Empty(h.Forwarded);
        Assert.Single(h.ModifyRejected);
        Assert.Equal(.4m, order.LeavesQuantity.Value);
    }

    // An amendment is a new order wearing an old order's id: every check a submit faces - trading state,
    // position cap, free cash, margin, exposure, loss limit - has to face the amended size too, or the
    // smallest order that passes can be amended into the largest one the instrument allows.

    private static RiskHarness CashHarness(decimal usdtTotal, decimal usdtLocked = 0m, OrderPolicyConfig? config = null)
    {
        RiskHarness h = new(config);
        h.Cache.AddInstrument(Limited());
        h.Cache.AddAccount(new CashAccount(TestEvents.CashState(TestIds.BinanceAccount, (Currencies.USDT, usdtTotal, usdtLocked), (Currencies.BTC, 0m, 0m))));
        return h;
    }

    [Fact]
    public void ModifyOrder_that_grows_while_halted_is_rejected()
    {
        RiskHarness h = Harness();
        LimitOrder order = h.AddAccepted(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "0.100", "50000.00"));
        h.Engine.SetTradingState(TradingState.Halted);

        h.Modify(order, quantity: "1.000");

        AssertRejected(h, "TRADING_HALTED");
    }

    [Fact]
    public void ModifyOrder_that_grows_past_max_position_is_rejected()
    {
        RiskHarness h = CashHarness(1_000_000m, config: new OrderPolicyConfig
        {
            Limits = new RiskLimits { MaxPositionBase = new Dictionary<string, decimal> { [TestIds.BtcUsdt.Value] = 0.500m } },
        });
        LimitOrder order = h.AddAccepted(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "0.100", "50000.00"));

        h.Modify(order, quantity: "1.000");

        AssertRejected(h, "MAX_POSITION");
    }

    [Fact]
    public void ModifyOrder_that_grows_beyond_the_free_cash_is_rejected()
    {
        // 0.100 at 50,000 costs 5,000 of the 10,000 free; amending to 1.000 needs 45,000 more.
        RiskHarness h = CashHarness(10_000m);
        LimitOrder order = h.AddAccepted(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "0.100", "50000.00"));

        h.Modify(order, quantity: "1.000");

        AssertRejected(h, "INSUFFICIENT_BALANCE");
    }

    [Fact]
    public void ModifyOrder_growth_the_free_cash_covers_is_forwarded()
    {
        // The working order already holds 5,000 of the 15,000 (locked), leaving 10,000 free. Amending
        // 0.100 to 0.300 at 50,000 needs exactly that 10,000 more - the growth is judged, not the whole
        // amended order against a balance its own reservation already shrank.
        RiskHarness h = CashHarness(15_000m, usdtLocked: 5_000m);
        LimitOrder order = h.AddAccepted(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "0.100", "50000.00"));

        ModifyOrder command = h.Modify(order, quantity: "0.300");

        Assert.Same(command, Assert.Single(h.Forwarded));
        Assert.Empty(h.Events);
    }

    [Fact]
    public void ModifyOrder_that_grows_beyond_the_free_margin_is_rejected()
    {
        CryptoPerpetual perp = new(new InstrumentSpec
        {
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
        RiskHarness h = new();
        h.Cache.AddInstrument(perp);
        MarginAccount account = new(TestEvents.MarginState(TestIds.BinanceAccount, (Currencies.USDT, 1_000m, 0m)));
        account.SetDefaultLeverage(10m);
        h.Cache.AddAccount(account);
        // 0.100 at 50,000 posts 500 of margin at 10x; 1.000 would post 5,000.
        LimitOrder order = h.AddAccepted(TestOrders.Limit("O-1", perp.Id, OrderSide.Buy, "0.100", "50000.00"));

        h.Modify(order, quantity: "1.000");

        AssertRejected(h, "INSUFFICIENT_MARGIN");
    }

    [Fact]
    public void ModifyOrder_that_grows_past_max_exposure_is_rejected()
    {
        RiskHarness h = CashHarness(1_000_000m, config: new OrderPolicyConfig
        {
            Limits = new RiskLimits { MaxExposure = RiskLimit.Of(new Money(1_000m, Currencies.USDT)) },
        });
        LimitOrder order = h.AddAccepted(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "0.010", "50000.00"));

        h.Modify(order, quantity: "0.100");

        AssertRejected(h, "EXPOSURE_LIMIT");
    }

    [Fact]
    public void ModifyOrder_growth_after_the_loss_limit_is_rejected()
    {
        RiskHarness h = CashHarness(1_000_000m, config: new OrderPolicyConfig
        {
            Limits = new RiskLimits
            {
                MaxLossPerPeriod = RiskLimit.Of(new Money(1_000m, Currencies.USDT)),
                OnLossLimit = LossLimitBreach.DenyAdds,
            },
        });
        // A closed round trip that lost exactly the 1,000 the period allows.
        CurrencyPair instrument = TestInstruments.BtcUsdt();
        MarketOrder opening = TestOrders.Market("O-OPEN", instrument.Id, OrderSide.Buy, "1.000");
        MarketOrder closing = TestOrders.Market("O-CLOSE", instrument.Id, OrderSide.Sell, "1.000");
        var position = new Bytex.Core.Model.Positions.Position(instrument,
            TestEvents.Filled(opening, "T-OPEN", "1.000", "50000.00", positionId: new PositionId("P-1")));
        position.Apply(TestEvents.Filled(closing, "T-CLOSE", "1.000", "49000.00", positionId: new PositionId("P-1")));
        h.Cache.AddPosition(position);
        LimitOrder order = h.AddAccepted(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "0.010", "50000.00"));

        h.Modify(order, quantity: "0.100");

        AssertRejected(h, "LOSS_LIMIT");
    }

    [Fact]
    public void ModifyOrder_quantity_increase_while_reducing_is_rejected()
    {
        RiskHarness h = Harness();
        LimitOrder order = h.AddAccepted(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "0.100", "50000.00"));
        h.Engine.SetTradingState(TradingState.Reducing);

        h.Modify(order, quantity: "1.000");

        AssertRejected(h, "TRADING_REDUCING");
    }

    [Fact]
    public void ModifyOrder_that_shrinks_while_reducing_is_forwarded()
    {
        RiskHarness h = Harness();
        LimitOrder order = h.AddAccepted(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));
        h.Engine.SetTradingState(TradingState.Reducing);

        ModifyOrder command = h.Modify(order, quantity: "0.100");

        Assert.Same(command, Assert.Single(h.Forwarded));
        Assert.Empty(h.Events);
    }
}
