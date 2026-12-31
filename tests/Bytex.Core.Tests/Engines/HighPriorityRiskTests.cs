using Bytex.Core.Engines;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Tests.Support;
using Bytex.Core.Timing;
using Bytex.Core.Trading;

namespace Bytex.Core.Tests.Engines;

public sealed class HighPriorityRiskTests
{
    private static MarketKey Spot => TestIds.BtcUsdt;

    private static RiskHarness Cash(decimal cap, decimal btc = 0m, decimal usdt = 100000m)
    {
        RiskHarness h = new(new OrderPolicyConfig
        {
            CheckCashBalance = true,
            Limits = new RiskLimits { MaxPositionBase = new Dictionary<string, decimal> { [Spot.Value] = cap } },
        });
        h.Cache.AddInstrument(TestInstruments.BtcUsdt());
        h.Cache.AddAccount(new CashAccount(TestEvents.CashState(TestIds.BinanceAccount, (Currencies.USDT, usdt, 0m), (Currencies.BTC, btc, 0m))));
        return h;
    }

    private static void Quote(RiskHarness h) =>
        h.Cache.AddQuoteTick(new QuoteTick(Spot, Price.Parse("50000.00"), Price.Parse("50000.00"),
            Quantity.Parse("1.000"), Quantity.Parse("1.000"), TestOrders.T0, TestOrders.T0));

    [Theory]
    [InlineData("1.000", true)]
    [InlineData("2.000", false)]
    public void Issue2861_AmendmentReplacesTheOrderWithoutBypassingTheCap(string size, bool allowed)
    {
        RiskHarness h = Cash(1m);
        var order = h.AddAccepted(TestOrders.Limit("rest", Spot, OrderSide.Buy, "0.500", "100.00"));
        h.Modify(order, size);
        Assert.Equal(allowed, h.Forwarded.Count == 1);
        Assert.Equal(0.5m, order.Quantity.Value);
        Assert.Equal(0m, h.Portfolio.NetPosition(Spot));
        if (!allowed) { Assert.StartsWith("MAX_POSITION", Assert.Single(h.ModifyRejected).Reason, StringComparison.Ordinal); }
    }

    [Theory]
    [InlineData("1.500", true)]
    [InlineData("1.600", false)]
    public void Issue2861_AmendedExposureReplacesWorkingCostOnce(string size, bool allowed)
    {
        RiskHarness h = new(new OrderPolicyConfig
        {
            Limits = new RiskLimits { MaxExposure = RiskLimit.Of(new Money(150m, Currencies.USDT)), MaxWorkingOrders = 1 },
        });
        h.Cache.AddInstrument(TestInstruments.BtcUsdt());
        var order = h.AddAccepted(TestOrders.Limit("rest", Spot, OrderSide.Buy, "1.000", "100.00"));
        h.Modify(order, size);
        Assert.Equal(allowed, h.Forwarded.Count == 1);
        if (!allowed) { Assert.StartsWith("EXPOSURE_LIMIT", Assert.Single(h.ModifyRejected).Reason, StringComparison.Ordinal); }
    }

    [Fact]
    public void Issue2861_AmendedMarginCannotExceedAvailableCollateral()
    {
        RiskHarness h = new(new OrderPolicyConfig { CheckMargin = true });
        Instrument perp = TestInstruments.BtcPerp();
        h.Cache.AddInstrument(perp);
        var account = new MarginAccount(TestEvents.MarginState(TestIds.BybitAccount, (Currencies.USDT, 15m, 0m)));
        account.SetDefaultLeverage(10m);
        h.Cache.AddAccount(account);
        var order = h.AddAccepted(TestOrders.Limit("rest", perp.Id, OrderSide.Buy, "1.000", "100.0"));
        h.Modify(order, "2.000");
        Assert.StartsWith("INSUFFICIENT_MARGIN", Assert.Single(h.ModifyRejected).Reason, StringComparison.Ordinal);
        Assert.Empty(h.Forwarded);
    }

    [Theory]
    [InlineData(TradingState.Halted)]
    [InlineData(TradingState.Reducing)]
    [InlineData(TradingState.Active)]
    public void Issue2861_AmendmentCannotGrowWhileHaltedReducingOrUnfunded(TradingState trading)
    {
        RiskHarness h = Cash(10m, usdt: trading == TradingState.Active ? 150m : 1000m);
        var order = h.AddAccepted(TestOrders.Limit("rest", Spot, OrderSide.Buy, "1.000", "100.00"));
        h.Engine.SetTradingState(trading);
        h.Modify(order, "2.000");
        Assert.Empty(h.Forwarded);
        Assert.Single(h.ModifyRejected);
        h.Modify(order, "0.500");
        Assert.Single(h.Forwarded);
    }

    [Theory]
    [InlineData("1.000", true)]
    [InlineData("2.000", true)]
    [InlineData("3.000", false)]
    public void Issue2769_OnlyOpeningPortionOfReversalConsumesOppositeCap(string sell, bool allowed)
    {
        RiskHarness h = new(new OrderPolicyConfig
        {
            Limits = new RiskLimits { MaxPositionBase = new Dictionary<string, decimal> { [Spot.Value] = 1m } },
        });
        h.Cache.AddInstrument(TestInstruments.BtcUsdt());
        h.AddPosition(TestInstruments.BtcUsdt(), OrderSide.Buy, "1.000", "100.00");
        h.Submit(TestOrders.Limit("reverse", Spot, OrderSide.Sell, sell, "100.00"));
        Assert.Equal(allowed, h.Forwarded.Count == 1);
        if (!allowed) { Assert.StartsWith("MAX_POSITION", Assert.Single(h.Denied).Reason, StringComparison.Ordinal); }
    }

    [Theory]
    [InlineData("0.400", true)]
    [InlineData("0.600", false)]
    public void Issue2893_SameDirectionListLegsConsumeOneMarketCap(string second, bool allowed)
    {
        RiskHarness h = Cash(1m);
        h.SubmitList(TestOrders.Limit("A", Spot, OrderSide.Buy, "0.600", "100.00"),
            TestOrders.Limit("B", Spot, OrderSide.Buy, second, "100.00"));
        Assert.Equal(allowed, h.Forwarded.Count == 1);
        Assert.Equal(allowed ? 0 : 2, h.Denied.Count);
    }

    [Theory]
    [InlineData("1000", true, false)]
    [InlineData("0.020", false, false)]
    [InlineData("50", true, true)]
    [InlineData("0.001", false, true)]
    public void Issue3026_QuoteAndBaseMarketOrdersShareTheBaseCap(string size, bool quote, bool allowed)
    {
        RiskHarness h = Cash(0.001m);
        Quote(h);
        h.Submit(TestOrders.Market("buy", Spot, OrderSide.Buy, size, quoteQuantity: quote));
        Assert.Equal(allowed, h.Forwarded.Count == 1);
        if (!allowed) { Assert.StartsWith("MAX_POSITION", Assert.Single(h.Denied).Reason, StringComparison.Ordinal); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Issue3034_PreExistingWalletIsIncludedEvenWithABookedPosition(bool booked)
    {
        RiskHarness h = Cash(1m, btc: 0.900m);
        if (booked) { h.AddPosition(TestInstruments.BtcUsdt(), OrderSide.Buy, "0.200", "100.00"); }
        h.Submit(TestOrders.Limit("buy", Spot, OrderSide.Buy, "0.101", "100.00"));
        Assert.StartsWith("MAX_POSITION", Assert.Single(h.Denied).Reason, StringComparison.Ordinal);
        h.Submit(TestOrders.Limit("sell", Spot, OrderSide.Sell, "0.100", "100.00"));
        Assert.Single(h.Forwarded);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void Issue2865_OnlyOneExecutableSellCanClaimALong(bool list, bool cancel)
    {
        RiskHarness h = new(new OrderPolicyConfig { CheckMargin = true });
        Instrument perp = TestInstruments.BtcPerp();
        h.Cache.AddInstrument(perp);
        var account = new MarginAccount(TestEvents.MarginState(TestIds.BybitAccount, (Currencies.USDT, 1000m, 997m)));
        account.SetDefaultLeverage(10m);
        h.Cache.AddAccount(account);
        h.AddPosition(perp, OrderSide.Buy, "1.000", "100.0");
        var first = TestOrders.Limit("A", perp.Id, OrderSide.Sell, "1.200", "100.0");
        var second = TestOrders.Limit("B", perp.Id, OrderSide.Sell, "1.200", "100.0");
        if (list)
        {
            h.SubmitList(first, second);
            Assert.Empty(h.Forwarded);
            Assert.Equal(2, h.Denied.Count);
        }
        else
        {
            h.Submit(first);
            Assert.Single(h.Forwarded);
            h.AddAccepted(first);
            if (cancel)
            {
                first.Apply(TestEvents.Canceled(first));
                h.Cache.UpdateOrder(first);
            }
            h.Submit(second);
            Assert.Equal(cancel ? 2 : 1, h.Forwarded.Count);
            if (!cancel) { Assert.StartsWith("INSUFFICIENT_MARGIN", Assert.Single(h.Denied).Reason, StringComparison.Ordinal); }
        }
    }

    [Theory]
    [InlineData(DrawdownBaseline.SinceHigh, false)]
    [InlineData(DrawdownBaseline.SinceHigh, true)]
    [InlineData(DrawdownBaseline.SinceStart, false)]
    public void Issue2771_OpeningEquityIsAPeakBeforeTheFirstLoss(DrawdownBaseline baseline, bool observe)
    {
        RiskHarness h = new(new OrderPolicyConfig
        {
            Limits = new RiskLimits { DrawdownBaseline = baseline, MaxDrawdown = RiskLimit.Of(new Money(10m, Currencies.USDT)) },
        });
        h.Cache.AddInstrument(TestInstruments.BtcUsdt());
        h.Cache.AddAccount(new CashAccount(TestEvents.CashState(TestIds.BinanceAccount, (Currencies.USDT, 1000m, 0m))));
        h.Engine.Start();
        if (observe)
        {
            h.Submit(TestOrders.Limit("observe", Spot, OrderSide.Buy, "1.000", "100.00"));
            Assert.Single(h.Forwarded);
            h.Forwarded.Clear();
        }
        var position = h.AddPosition(TestInstruments.BtcUsdt(), OrderSide.Buy, "1.000", "100.00");
        var sell = TestOrders.Market("close", Spot, OrderSide.Sell, "1.000");
        position.Apply(TestEvents.Filled(sell, "fill", "1.000", "88.00", positionId: position.Id));
        h.Cache.UpdatePosition(position);
        h.Submit(TestOrders.Limit("next", Spot, OrderSide.Buy, "1.000", "88.00"));
        Assert.StartsWith("DRAWDOWN_LIMIT", Assert.Single(h.Denied).Reason, StringComparison.Ordinal);
        Assert.Empty(h.Forwarded);
    }

    [Fact]
    public void Issue3174_CommaCannotInflateAPercentageLimit()
    {
        Assert.Throws<FormatException>(() => RiskLimit.Parse("0,1%"));
        Assert.Equal(0.1m, RiskLimit.Parse("0.1%").Percent);
    }

    [Fact]
    public void Issue3240_PrimitiveInputsNeverTreatDecimalCommaAsAGroupingSeparator()
    {
        Assert.Equal(1000.5m, Price.Parse("1,000.5").Value);
        Assert.Equal(1000.5m, Quantity.Parse("1,000.5").Value);
        Assert.Equal(1000.5m, Money.Parse("1,000.5 USDT").Amount);
        Assert.False(Price.TryParse("0,125", out _));
        Assert.False(Price.TryParse("1,25.00", out _));
        Assert.False(Price.TryParse("0,05", out _));
        Assert.False(Quantity.TryParse("1,25", out _));
        Assert.Throws<FormatException>(() => Price.Parse("0,05"));
        Assert.Throws<FormatException>(() => Quantity.Parse("1,25"));
        Assert.Throws<FormatException>(() => Money.Parse("1,25 USDT"));
        Assert.Equal(1.25m, Money.Parse(new Money(1.25m, Currencies.USDT).ToString()).Amount);
    }

    [Fact]
    public void Issue3258_FactoryRejectsTrailingBracketWithoutOffsetAndAllowsFixedStop()
    {
        OrderFactory factory = new(TestIds.ModuleHost, TestIds.Strategy, new TestClock(TestOrders.T0));
        OrderList Build(OrderType type) => factory.BracketOrder(Spot, OrderSide.Buy, Quantity.Parse("1.000"),
            Price.Parse("95.00"), Price.Parse("110.00"), stopLossType: type);
        Assert.Throws<ArgumentException>(() => Build(OrderType.TrailingStopMarket));
        Assert.Contains(Build(OrderType.StopMarket).Orders, o => o.Type == OrderType.StopMarket && o.TriggerPrice?.Value == 95m);
    }

    [Fact]
    public void Issue3196_ReplayedIntermediateCloseCannotIncreaseFiveMinuteVolume()
    {
        static UnixNanos Minute(int i) => UnixNanos.FromSeconds(i * 60L);
        static Bar Aggregate(int[] closes)
        {
            var clock = new TestClock();
            List<Bar> bars = [];
            CandleSeries source = new(Spot, new SamplingRule(1, SamplingMethod.Minute, PriceType.Last), CandleOrigin.Provider);
            CandleSeries target = new(Spot, new SamplingRule(5, SamplingMethod.Minute, PriceType.Last), CandleOrigin.Computed);
            TimeBarAggregator builder = new(TestInstruments.BtcUsdt(), target, bars.Add, clock);
            builder.Start();
            foreach (int i in closes)
            {
                Price px = new(100 + i, 2);
                builder.HandleBar(new Bar(source, px, px, px, px, new Quantity(i, 3), Minute(i), Minute(i)));
            }
            clock.AdvanceAndRun(Minute(5));
            return Assert.Single(bars);
        }
        var expected = Aggregate([1, 2, 3, 4, 5]);
        var actual = Aggregate([1, 2, 3, 3, 4, 5]);
        Assert.Equal((expected.Open, expected.High, expected.Low, expected.Close, expected.Volume),
            (actual.Open, actual.High, actual.Low, actual.Close, actual.Volume));
        Assert.Equal(15m, actual.Volume.Value);
    }

    [Theory]
    [InlineData("3", true)]
    [InlineData("4", false)]
    [InlineData("empty", false)]
    [InlineData("missing", true)]
    [InlineData("list", false)]
    public void Issue2970_EquitySaleRespectsReportedFreeShares(string scenario, bool allowed)
    {
        MarketKey id = new(new Symbol("ACME"), TestIds.Binance);
        var equity = new Equity(new InstrumentSpec
        {
            Id = id, AssetClass = AssetClass.Equity, InstrumentClass = InstrumentClass.Spot,
            QuoteCurrency = Currencies.USD, PricePrecision = 2, SizePrecision = 0,
            PriceIncrement = Price.Parse("0.01"), SizeIncrement = Quantity.Parse("1"),
        });
        RiskHarness h = new(new OrderPolicyConfig { CheckCashBalance = true });
        h.Cache.AddInstrument(equity);
        h.Cache.AddAccount(new CashAccount(TestEvents.CashState(TestIds.BinanceAccount, (Currencies.USD, 5000m, 0m)) with
        {
            Securities = scenario switch { "missing" => null, "empty" => [], _ => [new SecurityBalance(id, 5m, 2m)] },
        }));
        Order Sell(string name, string size) => TestOrders.Limit(name, id, OrderSide.Sell, size, "100.00");
        if (scenario == "list") { h.SubmitList(Sell("A", "2"), Sell("B", "2")); }
        else { h.Submit(Sell("A", scenario == "4" ? "4" : "3")); }
        Assert.Equal(allowed, h.Forwarded.Count == 1);
        if (!allowed) { Assert.All(h.Denied, e => Assert.StartsWith("INSUFFICIENT_SHARES", e.Reason, StringComparison.Ordinal)); }
    }

    [Fact]
    public void Issue2891_ReducingTrimIsRetainedByEventReplay()
    {
        RiskHarness h = Cash(1m, btc: 1m);
        h.AddPosition(TestInstruments.BtcUsdt(), OrderSide.Buy, "1.000", "100.00");
        h.Engine.SetTradingState(TradingState.Reducing);
        Order sell = TestOrders.Limit("trim", Spot, OrderSide.Sell, "1.001", "100.00");
        h.Submit(sell);
        Assert.Single(h.Forwarded);
        sell.Apply(TestEvents.Submitted(sell));
        sell.Apply(TestEvents.Accepted(sell, "v"));
        sell.Apply(TestEvents.Filled(sell, "fill", "1.000", "100.00"));
        var replay = OrderUnpacker.FromEvents(sell.Events);
        foreach (var order in new[] { sell, replay })
        {
            Assert.Equal(1m, order.Quantity.Value);
            Assert.Equal(OrderStatus.Filled, order.Status);
            Assert.Equal(0m, order.LeavesQuantity.Value);
        }
    }

    [Theory]
    [InlineData(OrderSide.Buy, "0.0006", 20)]
    [InlineData(OrderSide.Sell, "0.0006", 20)]
    [InlineData(OrderSide.Buy, "0.001", 0)]
    public void Issue2962_FractionalResidualRetainsItsExecutionPrecision(OrderSide side, string size, int expected)
    {
        var h = Cash(1m);
        Quote(h);
        Position position = h.AddPosition(TestInstruments.BtcUsdt(), side, "0.001", "50000.00");
        var close = TestOrders.Market("close", Spot, side == OrderSide.Buy ? OrderSide.Sell : OrderSide.Buy, size);
        position.Apply(TestEvents.Filled(close, "partial", size, "50000.00", positionId: position.Id));
        h.Cache.UpdatePosition(position);
        Assert.Equal((decimal)expected / 50000m, Math.Abs(h.Portfolio.NetPosition(Spot)));
        Assert.Equal((decimal)expected, h.Portfolio.NetExposure(Spot)?.Amount);
        Assert.Equal((decimal)expected, h.Portfolio.NetExposures(Spot.Venue).GetValueOrDefault(Currencies.USDT).Amount);
    }

    [Fact]
    public void Issue3242_MarkOnlyPositionIsIncludedInExposureAndPolicy()
    {
        RiskHarness h = new(new OrderPolicyConfig
        {
            Limits = new RiskLimits { MaxExposure = RiskLimit.Of(new Money(110m, Currencies.USDT)) },
        });
        h.Cache.AddInstrument(TestInstruments.BtcUsdt());
        h.AddPosition(TestInstruments.BtcUsdt(), OrderSide.Buy, "1.000", "100.00");
        h.Cache.AddMarkPrice(new MarkPriceUpdate(Spot, Price.Parse("100.00"), TestOrders.T0, TestOrders.T0));
        Assert.Equal(100m, h.Portfolio.NetExposure(Spot)?.Amount);
        Assert.Equal(100m, h.Portfolio.NetExposures(Spot.Venue)[Currencies.USDT].Amount);
        h.Submit(TestOrders.Limit("more", Spot, OrderSide.Buy, "0.200", "100.00"));
        Assert.StartsWith("EXPOSURE_LIMIT", Assert.Single(h.Denied).Reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("0.000000000000000001", "0.000000000000000002", "0.000000000000000004", "0.000000000000000003")]
    [InlineData("1000000000000000", "2000000000000000", "4000000000000000", "3000000000000000")]
    public void Issue3227_AverageRemainsRepresentableAcrossExtremeFills(string qty, string a, string b, string expected)
    {
        string total = Quantity.FromDecimal(Quantity.Parse(qty).Value * 2m).ToString();
        Order order = TestOrders.Market("extreme", Spot, OrderSide.Buy, total);
        order.Apply(TestEvents.Submitted(order));
        order.Apply(TestEvents.Accepted(order, "venue"));
        order.Apply(TestEvents.Filled(order, "A", qty, a));
        Assert.Equal(OrderStatus.PartiallyFilled, order.Status);
        Assert.Equal(Price.Parse(a).Value, order.AvgPx);
        order.Apply(TestEvents.Filled(order, "B", qty, b));
        Assert.Equal(OrderStatus.Filled, order.Status);
        Assert.Equal(Price.Parse(expected).Value, order.AvgPx);
        Assert.Equal(Quantity.Parse(total), order.FilledQuantity);
    }

    [Theory]
    [InlineData(false, "0.000000000000000001", "0.000000000000000002", "0.000000000000000004", "0.000000000000000003")]
    [InlineData(false, "1000000000000000", "2000000000000000", "4000000000000000", "3000000000000000")]
    [InlineData(true, "0.000000000000000001", "2000000000000000", "6000000000000000", "3000000000000000")]
    public void Issue3238_LinearAndInverseAveragesSurvivePartialClose(bool inverse, string qty, string a, string b, string expected)
    {
        Instrument perp = new CryptoPerpetual(new InstrumentSpec
        {
            Id = TestIds.BtcPerp, AssetClass = AssetClass.Crypto, InstrumentClass = InstrumentClass.Swap,
            QuoteCurrency = Currencies.USDT, BaseCurrency = Currencies.BTC, SettlementCurrency = inverse ? Currencies.BTC : Currencies.USDT,
            IsInverse = inverse, PricePrecision = 1, SizePrecision = 3,
            PriceIncrement = Price.Parse("0.1"), SizeIncrement = Quantity.Parse("0.001"),
        });
        OrderFilled Fill(string id, OrderSide side, string price) => TestEvents.Filled(
            TestOrders.Market(id, perp.Id, side, qty), id, qty, price, positionId: new PositionId("P"));
        Position p = new(perp, Fill("A", OrderSide.Buy, a));
        p.Apply(Fill("B", OrderSide.Buy, b));
        Assert.Equal(Price.Parse(expected).Value, p.AvgPxOpen);
        p.Apply(Fill("C", OrderSide.Sell, expected));
        Assert.Equal(0m, p.RealizedPnl.Amount);
        Assert.Equal(Quantity.Parse(qty).Value, p.Quantity.Value);
        Assert.Equal(Price.Parse(expected).Value, p.AvgPxClose);
    }
}
