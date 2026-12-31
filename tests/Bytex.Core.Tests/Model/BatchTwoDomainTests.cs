using System.Reflection;
using Bytex.Core.Caching;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Model.Reports;
using Bytex.Core.Serialization;
using Bytex.Core.Tests.Support;

namespace Bytex.Core.Tests.Model;

public sealed class BatchTwoDomainTests
{
    private static InstrumentSpec Spec() => new()
    {
        Id = TestIds.BtcUsdt, AssetClass = AssetClass.Crypto, InstrumentClass = InstrumentClass.Spot,
        BaseCurrency = Currencies.BTC, QuoteCurrency = Currencies.USD, PricePrecision = 3, SizePrecision = 3,
        PriceIncrement = Price.Parse(".001"), SizeIncrement = Quantity.Parse(".001"),
    };

    [Fact]
    public void Issue3485_FeeUsesTheUnroundedTradeValue()
    {
        var pair = new CurrencyPair(Spec() with { TakerFee = .07m });
        Assert.Equal(.71m, pair.CalculateCommission(Quantity.Parse("1"), Price.Parse("10.074"), LiquiditySide.Taker).Amount);
    }

    [Fact]
    public void Issue5721_InstrumentValidatesFinancialUnitsAndOwnsItsMetadata()
    {
        var spec = Spec();
        foreach (var invalid in new[] { spec with { Multiplier = Quantity.Zero(0) }, spec with { LotSize = Quantity.Zero(0) },
            spec with { MarginInit = .1m, MarginMaint = .2m }, spec with { MarginMaint = -.1m } })
        {
            Assert.ThrowsAny<ArgumentException>(() => new CurrencyPair(invalid));
        }
        var values = new Dictionary<string, string> { ["segment"] = "spot" };
        var accepted = new CurrencyPair(spec with { Info = values });
        values["segment"] = "changed";
        Assert.Equal("spot", accepted.Info["segment"]);
    }

    [Fact]
    public void Issue4829_OnlyBuyAndSellCanBeConstructed()
    {
        foreach (var invalid in new[] { default(OrderSide), (OrderSide)91 })
        {
            Assert.ThrowsAny<ArgumentException>(() => TestOrders.Market("invalid", TestIds.BtcUsdt, invalid, "1"));
        }
        foreach (var valid in new[] { OrderSide.Buy, OrderSide.Sell })
        {
            Assert.Equal(valid, TestOrders.Market("valid", TestIds.BtcUsdt, valid, "1").Side);
        }
    }

    [Fact]
    public void Issue4827_InvalidFillSideLeavesThePositionUntouched()
    {
        var instrument = TestInstruments.BtcUsdt();
        var order = TestOrders.Market("open", instrument.Id, OrderSide.Buy, "2");
        var fill = TestEvents.Filled(order, "first", "1", "25", positionId: new PositionId("leg"));
        var invalid = fill with { OrderSide = (OrderSide)91, TradeId = new TradeId("bad") };
        Assert.ThrowsAny<ArgumentException>(() => new Position(instrument, invalid));
        var held = new Position(instrument, fill);
        Assert.ThrowsAny<ArgumentException>(() => held.Apply(invalid));
        Assert.Equal(1, held.EventCount);
        Assert.Equal(1m, held.SignedQuantity);
    }

    [Fact]
    public void Issue3759_AcknowledgingAPendingChangePreservesPartialExecution()
    {
        foreach (bool cancel in new[] { true, false })
        {
            var order = TestOrders.Limit("partial", TestIds.BtcUsdt, OrderSide.Buy, "4", "25");
            order.Apply(TestEvents.Accepted(order, "99"));
            order.Apply(TestEvents.Filled(order, "one", "1", "25"));
            order.Apply(cancel ? TestEvents.PendingCancel(order) : TestEvents.PendingUpdate(order));
            order.Apply(TestEvents.Accepted(order, "99"));
            Assert.Equal(OrderStatus.PartiallyFilled, order.Status);
            Assert.Equal(1m, order.FilledQuantity.Value);
            Assert.Equal(3m, order.LeavesQuantity.Value);
        }
    }

    [Fact]
    public void Issue4748_TrailingOffsetsCannotHaveTheOppositeSign()
    {
        var parameters = TestOrders.Params("trailing", TestIds.BtcUsdt, OrderSide.Sell, "1");
        Assert.ThrowsAny<ArgumentException>(() => TrailingStopMarketOrder.Create(parameters, -1m));
        Assert.ThrowsAny<ArgumentException>(() => TrailingStopLimitOrder.Create(parameters, -1m, .5m));
        Assert.ThrowsAny<ArgumentException>(() => TrailingStopLimitOrder.Create(parameters, 1m, -.5m));
        Assert.Equal(1m, TrailingStopMarketOrder.Create(parameters, 1m).TrailingOffset);
        Assert.Equal(.5m, TrailingStopLimitOrder.Create(parameters, 1m, .5m).LimitOffset);
    }

    [Fact]
    public void Issue4997_FlatReportsCannotContributePositiveExposure()
    {
        var flat = new PositionStatusReport(TestIds.BinanceAccount, TestIds.BtcUsdt, PositionSide.Flat, Quantity.Parse("2"),
            TestOrders.T0, TestOrders.T0, Guid.NewGuid());
        Assert.Equal(0m, flat.SignedQuantity);
        Assert.Equal(2m, (flat with { PositionSide = PositionSide.Long }).SignedQuantity);
        Assert.Equal(-2m, (flat with { PositionSide = PositionSide.Short }).SignedQuantity);
    }

    [Fact]
    public void Issue4530_ConflictingAccountUpdateHasNoEffect()
    {
        var cash = new CashAccount(TestEvents.CashState(TestIds.BinanceAccount, (Currencies.USD, 500m, 20m)));
        Assert.ThrowsAny<ArgumentException>(() => cash.Apply(TestEvents.MarginState(cash.Id, (Currencies.USD, 50m, 0m))));
        Assert.Equal(500m, cash.BalanceTotal(Currencies.USD)!.Value.Amount);
        Assert.Equal(1, cash.EventCount);
    }

    [Fact]
    public void Issue5004_AnUnknownAccountKindCannotCreateACashAccount()
    {
        var risk = new RiskHarness();
        var state = TestEvents.CashState(TestIds.BinanceAccount, (Currencies.USD, 10m, 0m));
        Assert.ThrowsAny<ArgumentException>(() => risk.Portfolio.UpdateAccount(state with { AccountType = (AccountType)99 }));
        Assert.Null(risk.Cache.Account(state.AccountId));
        risk.Portfolio.UpdateAccount(state);
        Assert.IsType<CashAccount>(risk.Cache.Account(state.AccountId));
    }

    [Fact]
    public void Issue3989_TheBalanceKeyUsesTheReplacementCurrencyDefinition()
    {
        var coarse = new Currency("B2PREC", 2, 0, "Test", CurrencyType.Crypto);
        var fine = new Currency("B2PREC", 6, 0, "Test", CurrencyType.Crypto);
        var cash = new CashAccount(TestEvents.CashState(TestIds.BinanceAccount, (coarse, 1m, 0m)));
        cash.Apply(TestEvents.CashState(cash.Id, (fine, 1.000001m, 0m)));
        Assert.Equal(6, Assert.Single(cash.Currencies).Precision);
        Assert.Equal(1.000001m, cash.BalanceTotal(coarse)!.Value.Amount);
    }

    [Fact]
    public void Issue4532_FirstUpdateCreatesBothAccountIndexes()
    {
        var cache = new Cache();
        var cash = new CashAccount(TestEvents.CashState(TestIds.BinanceAccount));
        cache.UpdateAccount(cash);
        Assert.Same(cash, cache.Account(cash.Id));
        Assert.Same(cash, cache.AccountForVenue(cash.Id.Venue));
    }

    [Fact]
    public void Issue4628_MoneyJsonRetainsThePrecisionOfTheWrittenCurrency()
    {
        var currency = new Currency("USD", 6, 840, "USD", CurrencyType.Fiat);
        Money value = new(.000001m, currency);
        Money restored = BytexJson.Deserialize<Money>(BytexJson.Serialize(value));
        Assert.Equal(value.Amount, restored.Amount);
        Assert.Equal(6, restored.Currency.Precision);
        Assert.Equal(2, Currencies.USD.Precision);
    }

    [Fact]
    public void Issue3987_APersistenceFailureDoesNotMarkCurrencySaved()
    {
        var database = DispatchProxy.Create<ICacheDatabase, FailingCurrencyStore>();
        var recorder = (FailingCurrencyStore)(object)database;
        var cache = new Cache(new CacheConfig { Persist = true }, database);
        var instrument = new CurrencyPair(Spec());
        Assert.Throws<IOException>(() => cache.AddInstrument(instrument));
        cache.AddInstrument(instrument);
        Assert.Equal(2, recorder.QuoteAttempts);
        Assert.True(recorder.InstrumentSavedAfterCurrency);
    }

    public class FailingCurrencyStore : DispatchProxy
    {
        public int QuoteAttempts { get; private set; }
        public bool InstrumentSavedAfterCurrency { get; private set; }
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method?.Name == nameof(ICacheDatabase.AddCurrency) && args?[0] is Currency currency && currency == Currencies.USD)
            {
                if (++QuoteAttempts == 1) { throw new IOException("unavailable"); }
            }
            if (method?.Name == nameof(ICacheDatabase.AddInstrument)) { InstrumentSavedAfterCurrency = QuoteAttempts == 2; }
            return null;
        }
    }

    [Fact]
    public void Issue4223_InvalidDirectPriceCannotHideAValidBridge()
    {
        var cache = new Cache();
        var direct = TestInstruments.EthBtc();
        var eth = TestInstruments.EthUsdt();
        var btc = TestInstruments.BtcUsdt();
        foreach (var (market, price) in new (Instrument, decimal)[] { (direct, 0m), (eth, 50m), (btc, 100m) })
        {
            cache.AddInstrument(market);
            var px = Price.FromDecimal(price);
            cache.AddQuoteTick(new QuoteTick(market.Id, px, px, Quantity.Parse("1"), Quantity.Parse("1"), TestOrders.T0, TestOrders.T0));
        }
        Assert.Equal(.5m, cache.ExchangeRate(Currencies.ETH, Currencies.BTC));
    }

    [Fact]
    public void Issue3369_IcebergDisplayMustFitWithinTheOrder()
    {
        var risk = new RiskHarness();
        risk.Cache.AddInstrument(TestInstruments.BtcUsdt());
        foreach (var (id, displayed) in new[] { ("zero", "0.000"), ("big", "2.000"), ("valid", ".500") })
        {
            risk.Submit(LimitOrder.Create(TestOrders.Params(id, TestIds.BtcUsdt, OrderSide.Buy, "1.000"), Price.Parse("20.00"),
                displayQuantity: Quantity.Parse(displayed)));
        }
        Assert.Single(risk.Forwarded);
        Assert.Equal(2, risk.Denied.Count);
    }

    [Fact]
    public void Issue4060_TrailingActivationPriceIsValidatedBeforeRouting()
    {
        var risk = new RiskHarness();
        risk.Cache.AddInstrument(TestInstruments.BtcUsdt(priceIncrement: .05m));
        foreach (var (id, activation) in new[] { ("invalid", "25.03"), ("valid", "25.05") })
        {
            risk.Submit(TrailingStopMarketOrder.Create(TestOrders.Params(id, TestIds.BtcUsdt, OrderSide.Sell, "1.000"),
                1m, activationPrice: Price.Parse(activation)));
        }
        Assert.Single(risk.Forwarded);
        Assert.Single(risk.Denied);
    }

    [Fact]
    public void Issue5932_CrossMarketStopUsesTheWatchedTickSize()
    {
        var risk = new RiskHarness();
        risk.Cache.AddInstrument(TestInstruments.BtcUsdt(priceIncrement: .1m));
        risk.Cache.AddInstrument(TestInstruments.EthUsdt());
        var parameters = TestOrders.Params("cross", TestIds.BtcUsdt, OrderSide.Buy, "1.000") with { TriggerMarketKey = TestIds.EthUsdt };
        risk.Submit(StopMarketOrder.Create(parameters, Price.Parse("20.01")));
        Assert.Single(risk.Forwarded);
        Assert.Empty(risk.Denied);
    }
}
