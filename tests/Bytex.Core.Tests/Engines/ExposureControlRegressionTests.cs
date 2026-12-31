using Bytex.Core.Caching;
using Bytex.Core.Engines;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Tests.Support;
using Bytex.Core.Trading;

namespace Bytex.Core.Tests.Engines;

public sealed class ExposureControlRegressionTests
{
    private static readonly MarketKey Btc = TestIds.BtcUsdt;
    private static RiskHarness SpotRisk(RiskLimits? limits = null)
    {
        RiskHarness risk = new(new OrderPolicyConfig { Limits = limits ?? new RiskLimits() });
        risk.Cache.AddInstrument(TestInstruments.BtcUsdt());
        return risk;
    }

    [Fact]
    public void Issue3363_ListWithDuplicateClientIdsCannotReachExecution()
    {
        var risk = SpotRisk();
        risk.SubmitList(TestOrders.Limit("same", Btc, OrderSide.Buy, "1.000", "10.00"),
            TestOrders.Limit("same", Btc, OrderSide.Sell, "1.000", "11.00"));
        Assert.Empty(risk.Forwarded);
        Assert.NotEmpty(risk.Denied);
    }

    [Fact]
    public void Issue3707_MinimumNotionalAppliesToAdjustedOrder()
    {
        RiskHarness risk = new(new OrderPolicyConfig());
        risk.Cache.AddInstrument(TestInstruments.BtcUsdt(minNotional: new Money(10m, Currencies.USDT)));
        var order = risk.AddAccepted(TestOrders.Limit("amend", Btc, OrderSide.Buy, "1.000", "12.00"));
        risk.Modify(order, "1.000", "9.99");
        Assert.Empty(risk.Forwarded);
        Assert.Single(risk.ModifyRejected);
        risk.Modify(order, "1.000", "10.00");
        Assert.Single(risk.Forwarded);
    }

    [Fact]
    public void Issue4399_AnUnpricedCashSellStillNeedsDeliverableUnits()
    {
        var risk = SpotRisk();
        risk.Cache.AddAccount(new CashAccount(TestEvents.CashState(TestIds.BinanceAccount, (Currencies.BTC, 1m, 0m))));
        risk.Submit(TestOrders.Market("oversell", Btc, OrderSide.Sell, "2.000"));
        Assert.Empty(risk.Forwarded);
        Assert.Single(risk.Denied);
        risk.Submit(TestOrders.Market("covered", Btc, OrderSide.Sell, "1.000"));
        Assert.Single(risk.Forwarded);
    }

    [Fact]
    public void Issue4474_ListReductionsShareCapacity()
    {
        var risk = SpotRisk();
        risk.AddPosition(TestInstruments.BtcUsdt(), OrderSide.Buy, "5.000", "10.00", positionId: "long-five");
        risk.Engine.SetTradingState(TradingState.Reducing);
        risk.SubmitList(TestOrders.Limit("one", Btc, OrderSide.Sell, "4.000", "10.00"),
            TestOrders.Limit("two", Btc, OrderSide.Sell, "4.000", "10.00"));
        Assert.Empty(risk.Forwarded);
        Assert.NotEmpty(risk.Denied);
    }

    [Theory]
    [InlineData(70, 701, true)]
    [InlineData(69, 701, false)]
    [InlineData(70, 699, false)]
    public void ActiveReversalUsesOnlyTheNewSideForMarginAndExposure_Issue4474(int free, int exposureLimit, bool allowed)
    {
        var instrument = TestInstruments.BtcPerp();
        var risk = new RiskHarness(new OrderPolicyConfig
        {
            Limits = new RiskLimits { MaxExposure = RiskLimit.Of(new Money(exposureLimit, Currencies.USDT)) },
        });
        risk.Cache.AddInstrument(instrument);
        var account = new MarginAccount(TestEvents.MarginState(TestIds.BybitAccount, (Currencies.USDT, 1_000m, 1_000m - free)));
        account.SetDefaultLeverage(10m);
        risk.Cache.AddAccount(account);
        risk.AddPosition(instrument, OrderSide.Buy, "5.000", "100.0");
        Quote(risk, instrument.Id, 100m);

        // Across three sells of four the original five close, then seven new contracts require 70 USDT.
        risk.SubmitList(TestOrders.Limit("reduce-four", instrument.Id, OrderSide.Sell, "4.000", "100.0"),
            TestOrders.Limit("cross-zero", instrument.Id, OrderSide.Sell, "4.000", "100.0"),
            TestOrders.Limit("extend-new-side", instrument.Id, OrderSide.Sell, "4.000", "100.0"));

        if (allowed)
        {
            Assert.Single(risk.Forwarded);
            Assert.Empty(risk.Denied);
        }
        else
        {
            Assert.Empty(risk.Forwarded);
            Assert.All(risk.Denied, denial => Assert.StartsWith(free < 70 ? "INSUFFICIENT_MARGIN" : "EXPOSURE_LIMIT", denial.Reason, StringComparison.Ordinal));
            Assert.Equal(3, risk.Denied.Count);
        }
    }

    [Fact]
    public void Issue5949_AWorkingOrderReservesVenueExposureUntilCancelled()
    {
        var risk = SpotRisk(new RiskLimits { MaxExposure = RiskLimit.Of(new Money(25m, Currencies.USDT)) });
        var resting = risk.AddAccepted(TestOrders.Limit("held", Btc, OrderSide.Buy, "2.000", "10.00"));
        risk.Submit(TestOrders.Limit("extra", Btc, OrderSide.Buy, "1.000", "10.00"));
        Assert.Empty(risk.Forwarded);
        resting.Apply(TestEvents.Canceled(resting));
        risk.Cache.UpdateOrder(resting);
        risk.Submit(TestOrders.Limit("released", Btc, OrderSide.Buy, "1.000", "10.00"));
        Assert.Single(risk.Forwarded);
    }

    [Fact]
    public void Issue5912_AWorkingEntryReservesAPositionSlot()
    {
        var risk = SpotRisk(new RiskLimits { MaxOpenPositions = 1 });
        risk.Cache.AddInstrument(TestInstruments.EthUsdt());
        var resting = risk.AddAccepted(TestOrders.Limit("reservation", Btc, OrderSide.Buy, "1.000", "10.00"));
        risk.Submit(TestOrders.Limit("eth", TestIds.EthUsdt, OrderSide.Buy, "1.000", "8.00"));
        Assert.Empty(risk.Forwarded);
        resting.Apply(TestEvents.Canceled(resting));
        risk.Cache.UpdateOrder(resting);
        risk.Submit(TestOrders.Limit("eth2", TestIds.EthUsdt, OrderSide.Buy, "1.000", "8.00"));
        Assert.Single(risk.Forwarded);
    }

    [Fact]
    public void Issue5924_EmulatedOrderConsumesWorkingOrderCapacity()
    {
        var risk = SpotRisk(new RiskLimits { MaxWorkingOrders = 1 });
        var held = TestOrders.StopMarket("emulated", Btc, OrderSide.Buy, "1.000", "10.00");
        risk.Cache.AddOrder(held);
        held.Apply(new OrderEmulated(held.ModuleHostId, held.StrategyId, held.MarketKey, held.ClientOrderId,
            Guid.NewGuid(), risk.Clock.Timestamp, risk.Clock.Timestamp));
        risk.Cache.UpdateOrder(held);
        risk.Submit(TestOrders.Limit("next", Btc, OrderSide.Buy, "1.000", "9.00"));
        Assert.Empty(risk.Forwarded);
        Assert.Single(risk.Denied);
    }

    [Fact]
    public void Issue3489_SnapshotDeltaBatchKeepsTheBestL1Levels()
    {
        var book = new OrderBook(Btc, BookType.L1);
        UnixNanos time = TestOrders.T0;
        var deltas = new List<OrderBookDelta> { OrderBookDelta.Clear(Btc, 1, time, time) };
        foreach (var (side, price) in new[] { (OrderSide.Buy, 100m), (OrderSide.Buy, 99m), (OrderSide.Sell, 101m), (OrderSide.Sell, 102m) })
        {
            deltas.Add(new OrderBookDelta(Btc, BookAction.Add, new BookOrder(side, new Price(price, 2),
                Quantity.Parse("1.000"), (ulong)deltas.Count), RecordFlags.None, 1, time, time));
        }

        book.Apply(new OrderBookDeltas(Btc, deltas, RecordFlags.Snapshot | RecordFlags.Last, 1, time, time));
        Assert.Equal(100m, Assert.Single(book.Bids()).Price.Value);
        Assert.Equal(101m, Assert.Single(book.Asks()).Price.Value);
    }

    [Fact]
    public void Issue3692_BookOnlyMarketOrderUsesTheAskToCheckItsNotional()
    {
        RiskHarness risk = new(new OrderPolicyConfig { MaxNotionalPerOrder = new Dictionary<MarketKey, decimal> { [Btc] = 100m } });
        risk.Cache.AddInstrument(TestInstruments.BtcUsdt());
        var book = risk.Cache.GetOrCreateOrderBook(Btc, BookType.L2);
        book.Apply(new OrderBookDelta(Btc, BookAction.Add, new BookOrder(OrderSide.Sell, Price.Parse("101.00"),
            Quantity.Parse("1.000"), 1), RecordFlags.None, 1, TestOrders.T0, TestOrders.T0));
        risk.Submit(TestOrders.Market("book-price", Btc, OrderSide.Buy, "1.000"));
        Assert.Empty(risk.Forwarded);
        Assert.Contains("NOTIONAL", Assert.Single(risk.Denied).Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Issue3955_ReduceOnlyAmendmentKeepsTheEntryCapExemption()
    {
        RiskHarness risk = new(new OrderPolicyConfig { MaxNotionalPerOrder = new Dictionary<MarketKey, decimal> { [Btc] = 50m } });
        var instrument = TestInstruments.BtcUsdt();
        risk.Cache.AddInstrument(instrument);
        risk.AddPosition(instrument, OrderSide.Buy, "1.000", "100.00");
        var stop = StopMarketOrder.Create(TestOrders.Params("protect", Btc, OrderSide.Sell, "1.000", reduceOnly: true), Price.Parse("90.00"));
        risk.AddAccepted(stop);
        risk.Modify(stop, trigger: "91.00");
        Assert.Empty(risk.ModifyRejected);
        Assert.Single(risk.Forwarded);
    }

    [Fact]
    public void Issue3365_QuoteSizedBracketIsRejectedAtConstruction()
    {
        var risk = SpotRisk();
        var factory = new OrderFactory(TestIds.ModuleHost, TestIds.Strategy, risk.Clock);
        Assert.Throws<ArgumentException>(() => factory.BracketOrder(Btc, OrderSide.Buy, Quantity.Parse("50.00"),
            Price.Parse("90.00"), Price.Parse("110.00"), quoteQuantity: true));
        Assert.Equal(0, factory.OrderIdCount);
    }

    private static void Quote(RiskHarness risk, MarketKey market, decimal price)
    {
        var quote = new QuoteTick(market, new Price(price, 2), new Price(price, 2),
            Quantity.Parse("100.000"), Quantity.Parse("100.000"), risk.Clock.Timestamp, risk.Clock.Timestamp);
        risk.Cache.AddQuoteTick(quote);
    }

    private static RiskLimits LossLimits(LossLimitBreach action = LossLimitBreach.Flatten) => new()
    {
        MaxLossPerPeriod = RiskLimit.Of(new Money(10m, Currencies.USDT)), OnLossLimit = action,
    };

    [Fact]
    public void Issue4418_LossSweepIncludesSubmittedOrders()
    {
        var risk = SpotRisk(LossLimits());
        risk.Cache.AddAccount(new CashAccount(TestEvents.CashState(TestIds.BinanceAccount, (Currencies.USDT, 1_000m, 0m))));
        risk.AddPosition(TestInstruments.BtcUsdt(), OrderSide.Buy, "1.000", "100.00");
        var waiting = TestOrders.Limit("awaiting-ack", TestIds.EthUsdt, OrderSide.Buy, "1.000", "8.00");
        risk.Cache.AddOrder(waiting);
        waiting.Apply(TestEvents.Submitted(waiting));
        risk.Cache.UpdateOrder(waiting);
        Quote(risk, Btc, 80m);
        risk.Engine.WatchOpenLoss();
        Assert.Contains(risk.Forwarded.OfType<CancelAllOrders>(), cancel => cancel.MarketKey == waiting.MarketKey);
    }

    [Fact]
    public void Issue4753_OpenLossIsObservedBeforeAccountMetadata()
    {
        var risk = SpotRisk(LossLimits(LossLimitBreach.StopTrading));
        risk.AddPosition(TestInstruments.BtcUsdt(), OrderSide.Buy, "1.000", "100.00");
        Quote(risk, Btc, 80m);
        risk.Engine.WatchOpenLoss();
        Assert.Equal(TradingState.Reducing, risk.Engine.TradingState);
    }

    [Fact]
    public void Issue4553_VenueLossInUsdtBlocksANewBtcQuotedPair()
    {
        var risk = SpotRisk(LossLimits(LossLimitBreach.DenyAdds));
        risk.Cache.AddInstrument(TestInstruments.EthBtc());
        risk.AddPosition(TestInstruments.BtcUsdt(), OrderSide.Buy, "1.000", "100.00");
        Quote(risk, Btc, 80m);
        risk.Submit(TestOrders.Limit("other-currency", TestIds.EthBtc, OrderSide.Buy, "1.000", "0.01000"));
        Assert.Empty(risk.Forwarded);
        Assert.StartsWith("LOSS_LIMIT", Assert.Single(risk.Denied).Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Issue5862_PricePeakCanAcquireItsPercentageBasisAfterTheAccountArrives()
    {
        var risk = SpotRisk(new RiskLimits
        {
            MaxDrawdown = RiskLimit.PercentOfEquity(5m), DrawdownBaseline = DrawdownBaseline.SinceHigh,
        });
        risk.AddPosition(TestInstruments.BtcUsdt(), OrderSide.Buy, "1.000", "100.00");
        Quote(risk, Btc, 100m);
        risk.Submit(TestOrders.Limit("before-account", Btc, OrderSide.Buy, "0.100", "100.00"));
        risk.Cache.AddAccount(new CashAccount(TestEvents.CashState(TestIds.BinanceAccount, (Currencies.USDT, 200m, 0m))));
        risk.Engine.WatchOpenLoss();
        Quote(risk, Btc, 89m);
        risk.Engine.WatchOpenLoss();
        Assert.Equal(TradingState.Reducing, risk.Engine.TradingState);
    }

    [Fact]
    public void DelayedAccountDoesNotResetOrDoubleChargeARestoredLoss()
    {
        var risk = SpotRisk(LossLimits(LossLimitBreach.StopTrading));
        risk.AddPosition(TestInstruments.BtcUsdt(), OrderSide.Buy, "1.000", "100.00");
        risk.Engine.Start();
        Quote(risk, Btc, 80m);
        risk.Engine.WatchOpenLoss();
        Assert.Equal(TradingState.Active, risk.Engine.TradingState);
        Quote(risk, Btc, 74m);
        risk.Engine.WatchOpenLoss();
        risk.Cache.AddAccount(new CashAccount(TestEvents.CashState(TestIds.BinanceAccount, (Currencies.USDT, 200m, 0m))));
        for (int repeat = 0; repeat < 3; repeat++)
        {
            Quote(risk, Btc, 74m);
            risk.Engine.WatchOpenLoss();
            Assert.Equal(TradingState.Active, risk.Engine.TradingState);
        }

        Quote(risk, Btc, 70m);
        risk.Engine.WatchOpenLoss();
        Assert.Equal(TradingState.Reducing, risk.Engine.TradingState);
    }

    [Fact]
    public void Issue5832_FirstPriceForRestoredPositionIsItsOpeningMark()
    {
        var risk = SpotRisk(LossLimits(LossLimitBreach.StopTrading));
        risk.Cache.AddAccount(new CashAccount(TestEvents.CashState(TestIds.BinanceAccount, (Currencies.USDT, 200m, 0m))));
        risk.AddPosition(TestInstruments.BtcUsdt(), OrderSide.Buy, "1.000", "100.00");
        risk.Engine.Start();
        Quote(risk, Btc, 80m);
        risk.Engine.WatchOpenLoss();
        Assert.Equal(TradingState.Active, risk.Engine.TradingState);
        Quote(risk, Btc, 69m);
        risk.Engine.WatchOpenLoss();
        Assert.Equal(TradingState.Reducing, risk.Engine.TradingState);
    }

    [Fact]
    public void Issue5936_OpeningEquityCompletesWhenSpotInventoryGetsItsFirstQuote()
    {
        var risk = SpotRisk(new RiskLimits { MaxExposure = RiskLimit.PercentOfEquity(50m) });
        risk.Cache.AddAccount(new CashAccount(TestEvents.CashState(TestIds.BinanceAccount,
            (Currencies.USDT, 100m, 0m), (Currencies.BTC, 1m, 0m))));
        risk.Engine.Start();
        Quote(risk, Btc, 100m);
        risk.Submit(TestOrders.Limit("75-of-200", Btc, OrderSide.Buy, "0.750", "100.00"));
        Assert.Empty(risk.Denied);
        Assert.Single(risk.Forwarded);
    }

    private static CurrencyPair FiveUnitSpot() => new(new InstrumentSpec
    {
        Id = Btc, AssetClass = AssetClass.Crypto, InstrumentClass = InstrumentClass.Spot,
        BaseCurrency = Currencies.BTC, QuoteCurrency = Currencies.USDT,
        PricePrecision = 2, SizePrecision = 3, PriceIncrement = Price.Parse("0.01"),
        SizeIncrement = Quantity.Parse("0.001"), Multiplier = Quantity.Parse("5"),
    });

    [Fact]
    public void Issue3554_SpotSellableBaseIsConvertedBackToContracts()
    {
        RiskHarness risk = new();
        var instrument = FiveUnitSpot();
        risk.Cache.AddInstrument(instrument);
        risk.Cache.AddAccount(new CashAccount(TestEvents.CashState(TestIds.BinanceAccount, (Currencies.BTC, 4.9m, 0m))));
        var position = risk.AddPosition(instrument, OrderSide.Buy, "1.000", "100.00");
        risk.Engine.SetTradingState(TradingState.Reducing);
        var sell = TestOrders.Market("spot-close", Btc, OrderSide.Sell, "1.000", reduceOnly: true);
        risk.Engine.Execute(new SubmitOrder(sell.ModuleHostId, sell.StrategyId, sell, position.Id, null, null, Guid.NewGuid(), risk.Clock.Timestamp));
        Assert.Single(risk.Forwarded);
        Assert.Equal(0.980m, sell.Quantity.Value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InversePositionCapAdmitsExactlyOneBaseUnitWithoutRoundingDown(bool alreadyHolding)
    {
        var instrument = new CryptoPerpetual(new InstrumentSpec
        {
            Id = TestIds.BtcPerp, AssetClass = AssetClass.Crypto, InstrumentClass = InstrumentClass.Swap,
            IsInverse = true, BaseCurrency = Currencies.BTC, SettlementCurrency = Currencies.BTC, QuoteCurrency = Currencies.USD,
            Multiplier = Quantity.Parse("100"), PricePrecision = 2, SizePrecision = 0,
            PriceIncrement = Price.Parse("0.01"), SizeIncrement = Quantity.Parse("1"),
        });
        var risk = new RiskHarness(new OrderPolicyConfig { Limits = new RiskLimits
        {
            MaxPositionBase = new Dictionary<string, decimal> { [instrument.Id.Value] = 1m },
        } });
        risk.Cache.AddInstrument(instrument);
        if (alreadyHolding) { risk.AddPosition(instrument, OrderSide.Buy, "200", "60000.00"); }

        // 600 contracts of USD 100 at USD 60,000 per BTC are exactly one BTC.
        risk.Submit(TestOrders.Limit("at-cap", instrument.Id, OrderSide.Buy, alreadyHolding ? "400" : "600", "60000.00"));
        Assert.Empty(risk.Denied);
        Assert.Single(risk.Forwarded);
        risk.Submit(TestOrders.Limit("above-cap", instrument.Id, OrderSide.Buy, alreadyHolding ? "401" : "601", "60000.00"));
        Assert.StartsWith("MAX_POSITION", Assert.Single(risk.Denied).Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Issue5636_ContractMultiplierConsumesTheBaseUnitLimit()
    {
        var risk = new RiskHarness(new OrderPolicyConfig { Limits = new RiskLimits
        { MaxPositionBase = new Dictionary<string, decimal> { [Btc.Value] = 5m } } });
        risk.Cache.AddInstrument(FiveUnitSpot());
        risk.Submit(TestOrders.Limit("boundary", Btc, OrderSide.Buy, "1.000", "10.00"));
        risk.Submit(TestOrders.Limit("over", Btc, OrderSide.Buy, "1.001", "10.00"));
        Assert.Single(risk.Forwarded);
        Assert.Single(risk.Denied);
    }

    [Fact]
    public void Issue5906_BaseCurrencyCommissionLeavesOnlyDeliverableSpotQuantity()
    {
        PositionId id = new("net-of-fee");
        var buy = TestOrders.Market("gross", Btc, OrderSide.Buy, "1.000");
        var fill = TestEvents.Filled(buy, "first", "1.000", "100.00", positionId: id)
            with { Commission = new Money(0.01m, Currencies.BTC) };
        var position = new Position(TestInstruments.BtcUsdt(), fill);
        Assert.Equal(0.99m, position.Quantity.Value);
        var sell = TestOrders.Market("deliverable", Btc, OrderSide.Sell, "0.990");
        position.Apply(TestEvents.Filled(sell, "last", "0.990", "100.00", positionId: id));
        Assert.True(position.IsClosed);
        Assert.Equal(0.01m, position.Commissions[Currencies.BTC].Amount);
    }

    [Fact]
    public void Issue5415_TargetedSpotBuyToCoverUsesTheShortLeg()
    {
        var risk = SpotRisk();
        risk.Cache.AddAccount(new CashAccount(TestEvents.CashState(TestIds.BinanceAccount,
            (Currencies.USDT, 1_000m, 0m), (Currencies.BTC, 0.001m, 0m))));
        risk.AddPosition(TestInstruments.BtcUsdt(), OrderSide.Buy, "1.000", "100.00", positionId: "long");
        var shortLeg = risk.AddPosition(TestInstruments.BtcUsdt(), OrderSide.Sell, "1.000", "100.00", positionId: "short");
        risk.Engine.SetTradingState(TradingState.Reducing);
        var cover = TestOrders.Market("cover", Btc, OrderSide.Buy, "1.000", reduceOnly: true);
        risk.Engine.Execute(new SubmitOrder(cover.ModuleHostId, cover.StrategyId, cover, shortLeg.Id, null, null, Guid.NewGuid(), risk.Clock.Timestamp));
        Assert.Single(risk.Forwarded);
        Assert.Equal(1m, cover.Quantity.Value);
    }

    [Fact]
    public void Issue5359_CrossMarketTriggerCannotSupplyOrderNotionalPrice()
    {
        RiskHarness risk = new(new OrderPolicyConfig { MaxNotionalPerOrder = new Dictionary<MarketKey, decimal> { [Btc] = 100m } });
        risk.Cache.AddInstrument(TestInstruments.BtcUsdt());
        risk.Cache.AddInstrument(TestInstruments.EthUsdt());
        Quote(risk, Btc, 10m);
        var factory = new OrderFactory(TestIds.ModuleHost, TestIds.Strategy, risk.Clock);
        var stop = factory.StopMarket(Btc, OrderSide.Buy, Quantity.Parse("1.000"), Price.Parse("500.00"), triggerMarketKey: TestIds.EthUsdt);
        risk.Submit(stop);
        Assert.Single(risk.Forwarded);
        Assert.Empty(risk.Denied);
    }

    [Fact]
    public void Issue5852_PartiallyFilledQuoteOrderAmendmentIsMeasuredInContracts()
    {
        RiskHarness risk = new(new OrderPolicyConfig { MaxNotionalPerOrder = new Dictionary<MarketKey, decimal> { [Btc] = 100m } });
        risk.Cache.AddInstrument(TestInstruments.BtcUsdt());
        var order = risk.AddAccepted(TestOrders.Limit("quoted", Btc, OrderSide.Buy, "100.00", "10.00", quoteQuantity: true));
        order.Apply(TestEvents.Updated(order, "10.000", "10.00"));
        order.Apply(TestEvents.Filled(order, "first", "1.000", "10.00"));
        risk.Cache.UpdateOrder(order);
        risk.Modify(order, "12.000", "10.00");
        Assert.Empty(risk.Forwarded);
        Assert.Single(risk.ModifyRejected);
    }

    [Fact]
    public void Issue5886_InitialMarginTierIncludesHoldingsOfOtherStrategiesInTheSameAccount()
    {
        var instrument = TestInstruments.BtcPerp();
        RiskHarness risk = new();
        risk.Cache.AddInstrument(instrument);
        var account = new MarginAccount(TestEvents.MarginState(TestIds.BybitAccount, (Currencies.USDT, 9_000m, 4_000m)));
        account.SetDefaultLeverage(20m);
        account.MarginModel = new TieredMarginModel([new MarginTier(0, .05m, .02m), new MarginTier(100_000m, .10m, .03m)]);
        risk.Cache.AddAccount(account);
        var previous = TestOrders.Market("other-owner", instrument.Id, OrderSide.Buy, "1.000", TestIds.OtherStrategy);
        risk.Cache.AddPosition(new Position(instrument, TestEvents.Filled(previous, "first", "1.000", "50000.0", positionId: new PositionId("other-position"))));
        risk.Submit(TestOrders.Limit("cross-tier", instrument.Id, OrderSide.Buy, "1.000", "50000.0"));
        Assert.Empty(risk.Forwarded);
        Assert.StartsWith("INSUFFICIENT_MARGIN", Assert.Single(risk.Denied).Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Issue5963_InverseMarginUsesCombinedSettlementNotionalAtDifferentEntryPrices()
    {
        var instrument = new CryptoPerpetual(new InstrumentSpec
        {
            Id = TestIds.BtcPerp, AssetClass = AssetClass.Crypto, InstrumentClass = InstrumentClass.Swap,
            IsInverse = true, BaseCurrency = Currencies.BTC, SettlementCurrency = Currencies.BTC, QuoteCurrency = Currencies.USD,
            Multiplier = new Quantity(100m, 0), PricePrecision = 2, SizePrecision = 0,
            PriceIncrement = Price.Parse(".01"), SizeIncrement = Quantity.Parse("1"),
        });
        RiskHarness risk = new();
        risk.Cache.AddInstrument(instrument);
        var account = new MarginAccount(TestEvents.MarginState(TestIds.BybitAccount, (Currencies.BTC, .10m, .05m)));
        account.SetDefaultLeverage(20m);
        account.MarginModel = new TieredMarginModel([new MarginTier(0m, .05m, .02m), new MarginTier(1.4m, .10m, .03m)]);
        risk.Cache.AddAccount(account);
        risk.AddPosition(instrument, OrderSide.Buy, "1", "100.00");
        risk.Submit(TestOrders.Limit("half-btc", instrument.Id, OrderSide.Buy, "1", "200.00"));
        Assert.Empty(risk.Forwarded);
        Assert.StartsWith("INSUFFICIENT_MARGIN", Assert.Single(risk.Denied).Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Issue5959_SpotBracketAlternativesReserveOneDeliverableQuantity()
    {
        var risk = SpotRisk();
        risk.Cache.AddAccount(new CashAccount(TestEvents.CashState(TestIds.BinanceAccount, (Currencies.BTC, 1m, 0m))));
        var factory = new OrderFactory(TestIds.ModuleHost, TestIds.Strategy, risk.Clock);
        var bracket = factory.BracketOrder(Btc, OrderSide.Buy, Quantity.Parse("1.000"), Price.Parse("90.00"), Price.Parse("110.00"));
        risk.AddAccepted(bracket.Orders[1]);
        risk.AddAccepted(bracket.Orders[2]);
        Assert.Equal(1m, risk.Portfolio.BalancesLocked(TestIds.Binance)[Currencies.BTC].Amount);
    }

    [Fact]
    public void Issue5345_EachStrategyWithSharedOrderTagGetsItsOwnFlattenOrderId()
    {
        var risk = SpotRisk(LossLimits());
        risk.Cache.AddAccount(new CashAccount(TestEvents.CashState(TestIds.BinanceAccount, (Currencies.USDT, 100m, 0m), (Currencies.BTC, 2m, 0m))));
        foreach (var owner in new[] { new StrategyId("First-XYZ"), new StrategyId("Second-XYZ") })
        {
            var order = TestOrders.Market("entry-" + owner.Value, Btc, OrderSide.Buy, "1.000", owner);
            risk.Cache.AddPosition(new Position(TestInstruments.BtcUsdt(), TestEvents.Filled(order, "fill-" + owner.Value, "1.000", "100.00", positionId: new PositionId(owner.Value))));
        }
        Quote(risk, Btc, 80m);
        risk.Engine.WatchOpenLoss();
        var closes = risk.Forwarded.OfType<SubmitOrder>().ToList();
        Assert.Equal(2, closes.Count);
        Assert.Equal(2, closes.Select(c => c.Order.ClientOrderId).Distinct().Count());
    }

    private sealed class SecondAccount : Bytex.Core.Adapters.ExecutionClientBase
    {
        public SecondAccount(Bytex.Core.Adapters.TradingRuntimeServices services) :
            base(new ClientId("SECOND"), TestIds.Binance, new AccountId("BINANCE-002"), AccountType.Cash, null, OmsType.Netting, services)
        {
        }

        public List<TradingCommand> Received { get; } = [];

        public override Task ModifyOrderAsync(ModifyOrder command, CancellationToken ct)
        {
            Received.Add(command);
            return Task.CompletedTask;
        }

        public override Task SubmitOrderAsync(SubmitOrder command, CancellationToken ct)
        {
            Received.Add(command);
            return Task.CompletedTask;
        }

        public override Task CancelAllOrdersAsync(CancelAllOrders command, CancellationToken ct)
        {
            Received.Add(command);
            return Task.CompletedTask;
        }

        public override Task CancelOrderAsync(CancelOrder command, CancellationToken ct)
        {
            Received.Add(command);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public void Issue3682_ExplicitClientUsesItsOwnCashForAdmission()
    {
        using TradingRuntimeHarness harness = new();
        var second = new SecondAccount(harness.TradingRuntime.Services);
        harness.TradingRuntime.AddExecutionClient(second);
        harness.Cache.AddAccount(new CashAccount(TestEvents.CashState(second.AccountId, (Currencies.USDT, 15m, 0m))));
        harness.Cache.AddAccount(new CashAccount(TestEvents.CashState(TestIds.BinanceAccount, (Currencies.USDT, 1_000m, 0m))));
        var order = TestOrders.Limit("second-cannot-afford", Btc, OrderSide.Buy, "1.000", "20.00");
        harness.Cache.AddOrder(order);
        harness.TradingRuntime.OrderPolicy.Execute(new SubmitOrder(order.ModuleHostId, order.StrategyId, order, null, null, second.ClientId, Guid.NewGuid(), harness.Clock.Timestamp));
        Assert.Empty(second.Received);
        Assert.Equal(OrderStatus.Denied, order.Status);
    }

    [Fact]
    public void Issue4057_IndependentHedgeOpeningDoesNotSpendTheMarginOfTheOppositeLeg()
    {
        using TradingRuntimeHarness harness = new(clientOms: OmsType.Hedging);
        var account = new MarginAccount(TestEvents.MarginState(TestIds.BinanceAccount, (Currencies.USDT, 1m, 0m)));
        account.SetDefaultLeverage(10m);
        harness.Cache.AddAccount(account);
        var entry = TestOrders.Market("long", Btc, OrderSide.Buy, "1.000");
        harness.Cache.AddPosition(new Position(TestInstruments.BtcUsdt(), TestEvents.Filled(entry, "t", "1.000", "100.00", positionId: new PositionId("hedge-long"))));
        var order = TestOrders.Limit("independent-short", Btc, OrderSide.Sell, "1.000", "100.00");
        harness.Cache.AddOrder(order);
        harness.TradingRuntime.OrderPolicy.Execute(new SubmitOrder(order.ModuleHostId, order.StrategyId, order, null, null, null, Guid.NewGuid(), harness.Clock.Timestamp));
        Assert.Empty(harness.Client.Received<SubmitOrder>());
        Assert.Equal(OrderStatus.Denied, order.Status);
    }

    private static SecondAccount SetUpLossFlatten(TradingRuntimeHarness h)
    {
        var second = new SecondAccount(h.TradingRuntime.Services);
        h.TradingRuntime.AddExecutionClient(second);
        h.Cache.AddAccount(new CashAccount(TestEvents.CashState(TestIds.BinanceAccount, (Currencies.USDT, 100m, 0m), (Currencies.BTC, 1m, 0m))));
        h.Cache.AddAccount(new CashAccount(TestEvents.CashState(second.AccountId, (Currencies.USDT, 100m, 0m), (Currencies.BTC, 1m, 0m))));
        foreach (var account in new[] { TestIds.BinanceAccount, second.AccountId })
        {
            var entry = TestOrders.Market("entry-" + account.Value, Btc, OrderSide.Buy, "1.000");
            var position = new Position(TestInstruments.BtcUsdt(), TestEvents.Filled(entry, "t-" + account.Value,
                "1.000", "100.00", positionId: new PositionId("p-" + account.Value)) with { AccountId = account });
            h.Cache.AddPosition(position);
            var order = TestOrders.Limit("open-" + account.Value, Btc, OrderSide.Buy, "0.001", "70.00");
            h.Cache.AddOrder(order);
            order.Apply(TestEvents.Submitted(order) with { AccountId = account });
            order.Apply(TestEvents.Accepted(order, "venue-" + account.Value) with { AccountId = account });
            h.Cache.UpdateOrder(order);
        }

        h.Cache.AddQuoteTick(new QuoteTick(Btc, Price.Parse("80.00"), Price.Parse("80.00"), Quantity.Parse("5"), Quantity.Parse("5"), h.Clock.Timestamp, h.Clock.Timestamp));
        h.TradingRuntime.OrderPolicy.WatchOpenLoss();
        return second;
    }

    [Fact]
    public void Issue3676_LossCloseRoutesToClientForThePositionAccount()
    {
        using TradingRuntimeHarness h = new(new OrderPolicyConfig { Limits = LossLimits() });
        var second = SetUpLossFlatten(h);
        var firstClose = Assert.Single(h.Client.Received<SubmitOrder>());
        var secondClose = Assert.Single(second.Received.OfType<SubmitOrder>());
        Assert.Equal(new PositionId("p-" + TestIds.BinanceAccount.Value), firstClose.PositionId);
        Assert.Equal(new PositionId("p-" + second.AccountId.Value), secondClose.PositionId);
    }

    [Fact]
    public void Issue3680_LossCancellationReachesSecondAccountOnTheSameVenue()
    {
        using TradingRuntimeHarness h = new(new OrderPolicyConfig { Limits = LossLimits() });
        var second = SetUpLossFlatten(h);
        Assert.Contains(second.Received, command => command is CancelAllOrders or CancelOrder);
    }
}
