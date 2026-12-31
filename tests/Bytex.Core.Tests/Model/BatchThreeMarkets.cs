using Bytex.Core.Adapters;
using Bytex.Core.Engines;
using Bytex.Core.Messaging;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Tests.Support;
using Bytex.Core.Timing;
using Bytex.Core.Trading;

namespace Bytex.Core.Tests.Model;

public sealed class BatchThreeMarkets
{
    private static readonly UnixNanos Now = TestOrders.T0;
    private static readonly MarketKey Market = TestIds.BtcUsdt;
    private static readonly QuoteTick Quote = new(Market, Price.Parse("90"), Price.Parse("91"),
        Quantity.Parse("7"), Quantity.Parse("2"), Now, Now);
    private static readonly InstrumentSpec Spec = new()
    {
        Id = TestIds.BtcPerp, AssetClass = AssetClass.Crypto, InstrumentClass = InstrumentClass.Future,
        BaseCurrency = Currencies.BTC, QuoteCurrency = Currencies.USDT,
        PricePrecision = 2, PriceIncrement = Price.Parse("0.01"),
        SizePrecision = 0, SizeIncrement = Quantity.Parse("1"),
    };

    [Fact]
    public void Issue4505_AllVenueInstrumentCommandsUseTheSameLiveTopic()
    {
        var subscribe = new SubscribeInstruments(null, null, Guid.NewGuid(), Now);
        var unsubscribe = new UnsubscribeInstruments(null, null, Guid.NewGuid(), Now);
        var bus = new MessageBus(TestIds.ModuleHost);
        List<object> received = [];
        bus.Subscribe(subscribe.Topic, received.Add);
        bus.Publish(Topics.Instrument(Market), Market);
        bus.Publish(Topics.Instrument(TestIds.BtcPerp), TestIds.BtcPerp);
        bus.Unsubscribe(unsubscribe.Topic, received.Add);
        bus.Publish(Topics.Instrument(Market), Market);
        Assert.Equal(new object[] { Market, TestIds.BtcPerp }, received);
    }

    [Fact]
    public void Issue4549_AccountIdValidatesVenueDuringConstruction()
    {
        Assert.Throws<ArgumentException>(() => new AccountId("BRO.KER-001"));
        Assert.Throws<ArgumentException>(() => new AccountId("  -001"));
        Assert.Equal(TestIds.Binance, new AccountId("BINANCE-123").Venue);
    }

    [Fact]
    public void Issue4626_NegativeMakerRebateAllowedButNegativeTakerRejected()
    {
        var fees = new VenueFees(-0.002m, 0m);
        Assert.Equal(-0.002m, fees.Maker);
        Assert.Equal(0m, fees.Taker);
        Assert.Throws<ArgumentOutOfRangeException>(() => new VenueFees(0m, -0.001m));
        Assert.Throws<ArgumentOutOfRangeException>(() => fees with { Taker = -0.001m });
    }

    [Fact]
    public void Issue4737_BracketOnlyKeepsPostOnlyOnRestingLegs()
    {
        var factory = new OrderFactory(TestIds.ModuleHost, TestIds.Strategy, new TestClock(Now));
        OrderList Build(OrderType entry, OrderType target) => factory.BracketOrder(Market, OrderSide.Buy,
            Quantity.Parse("1"), Price.Parse("85"), Price.Parse("105"), entryPrice: Price.Parse("90"),
            entryTriggerPrice: Price.Parse("90"), entryType: entry, takeProfitType: target,
            entryPostOnly: true, takeProfitPostOnly: true);
        Assert.All(Build(OrderType.Market, OrderType.MarketIfTouched).Orders, leg => Assert.False(leg.IsPostOnly));
        Assert.False(Build(OrderType.MarketIfTouched, OrderType.Limit).First.IsPostOnly);
        var resting = Build(OrderType.Limit, OrderType.Limit);
        Assert.True(resting.First.IsPostOnly);
        Assert.True(resting.Orders[2].IsPostOnly);
    }

    [Fact]
    public void Issue4741_ConsumptionNeverInflatesDepthAhead()
    {
        var book = new OrderBook(Market, BookType.L2);
        book.Apply(Quote);
        var queue = new OwnOrderBook();
        var buy = TestOrders.Limit("maker", Market, OrderSide.Buy, "1", "90");
        queue.Joined(buy, 90m, book, Now);
        Assert.Throws<ArgumentOutOfRangeException>(() => queue.Consume(Market, buy.Side, 90m, -2m));
        Assert.Equal(7m, queue.SizeAhead(buy.ClientOrderId));
        queue.Consume(Market, buy.Side, 90m, 4m);
        Assert.Equal(3m, queue.SizeAhead(buy.ClientOrderId));
    }

    [Fact]
    public void Issue4825_InvalidSidesCannotReadOrChangeLiquidity()
    {
        var book = new OrderBook(Market, BookType.L2);
        book.Apply(Quote);
        const OrderSide unknown = (OrderSide)73;
        var bad = new OrderBookDelta(Market, BookAction.Add, new BookOrder(unknown, Quote.Ask, Quote.BidSize, 3),
            RecordFlags.None, 1, Now, Now);
        Assert.Throws<ArgumentOutOfRangeException>(() => book.Apply(bad));
        Assert.Throws<ArgumentOutOfRangeException>(() => book.SizeAt(unknown, 91));
        Assert.Throws<ArgumentOutOfRangeException>(() => book.SimulateAveragePrice(unknown, Quote.AskSize));
        Assert.Throws<ArgumentOutOfRangeException>(() => book.SimulateFills(unknown, Quote.AskSize));
        Assert.Equal(Quote.AskSize, book.BestAskSize);
        Assert.Equal(Quote.BidSize, book.BestBidSize);
        Assert.Equal(Quote.Ask, book.SimulateAveragePrice(OrderSide.Buy, Quote.AskSize));
    }

    [Fact]
    public void Issue4964_UnsupportedQuotesDoNotSupplyMidpointVolume()
    {
        Assert.Equal(7m, Quote.ExtractSize(PriceType.Bid).Value);
        Assert.Equal(2m, Quote.ExtractSize(PriceType.Ask).Value);
        Assert.Equal(4.5m, Quote.ExtractSize(PriceType.Mid).Value);
        Assert.Throws<ArgumentOutOfRangeException>(() => Quote.ExtractSize(PriceType.Mark));
        Assert.Throws<ArgumentOutOfRangeException>(() => Quote.ExtractSize((PriceType)77));
    }

    [Fact]
    public void Issue4992_InverseSettlementRequiresAPositivePrice()
    {
        var inverse = new CryptoPerpetual(Spec with { IsInverse = true, SettlementCurrency = Currencies.BTC });
        Quantity lots = Quantity.Parse("3");
        Assert.Throws<ArgumentOutOfRangeException>(() => inverse.NotionalValue(lots, Price.Parse("0")));
        Assert.Throws<ArgumentOutOfRangeException>(() => inverse.NotionalValue(lots, Price.Parse("-1")));
        Assert.Equal(new Money(0.03m, Currencies.BTC), inverse.NotionalValue(lots, Price.Parse("100")));
    }

    [Fact]
    public void Issue4994_ExpiryMustNotPrecedeActivation()
    {
        var later = Now + TimeSpan.FromDays(1);
        Price strike = Price.Parse("100");
        Assert.ThrowsAny<ArgumentException>(() => new CryptoFuture(Spec, Currencies.BTC, later, Now));
        Assert.ThrowsAny<ArgumentException>(() => new FuturesContract(Spec, "BTC", later, Now));
        Assert.ThrowsAny<ArgumentException>(() => new OptionContract(Spec, "BTC", OptionKind.Call, strike, later, Now));
        Assert.Equal(later, new CryptoFuture(Spec, Currencies.BTC, Now, later).Expiration);
        Assert.Equal(later, new FuturesContract(Spec, "BTC", Now, later).Expiration);
        Assert.Equal(later, new OptionContract(Spec, "BTC", OptionKind.Call, strike, Now, later).Expiration);
    }

    [Fact]
    public void Issue5001_RejectNegativeSequencesWithoutMovingTheNextId()
    {
        var clock = new TestClock(Now);
        var host = TestIds.ModuleHost;
        var owner = TestIds.Strategy;
        Assert.Throws<ArgumentOutOfRangeException>(() => new ClientOrderIdGenerator(host, owner, clock, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new OrderListIdGenerator(host, owner, clock, -1));
        var factory = new OrderFactory(host, owner, clock, 4, 7);
        Assert.Throws<ArgumentOutOfRangeException>(() => factory.SetOrderIdCount(-2));
        Assert.Throws<ArgumentOutOfRangeException>(() => factory.SetListIdCount(-2));
        Assert.EndsWith("-5", factory.GenerateClientOrderId().Value, StringComparison.Ordinal);
        Assert.EndsWith("-8", factory.GenerateOrderListId().Value, StringComparison.Ordinal);
    }

    [Fact]
    public void Issue5141_RejectEmptyOrderTags()
    {
        Assert.Throws<ArgumentException>(() => new StrategyId("strategy-"));
        Assert.Throws<ArgumentException>(() => new ModuleHostId("host-"));
        Assert.Equal("42", new StrategyId("strategy-42").Tag);
        Assert.Equal("21", new ModuleHostId("host-21").Tag);
    }

    [Fact]
    public void Issue5284_AValidBarMustSeedCarryForward()
    {
        var series = CandleSeries.Parse("bx-candle:v2/BINANCE/BTCUSDT/minute/1/last/provider");
        Assert.Throws<ArgumentOutOfRangeException>(() => new BarBuilder(series, 19, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BarBuilder(series, 2, 19));
        var builder = new BarBuilder(series, 2, 2);
        Assert.Throws<InvalidOperationException>(() => builder.BuildFromLastClose(Now, Now));
        builder.Update(Quote.Bid, Quote.BidSize, Now);
        var first = builder.Build(Now, Now);
        var later = Now + TimeSpan.FromMinutes(1);
        var next = builder.BuildFromLastClose(later, later);
        Assert.Equal(first.Close, next.Open);
        Assert.Equal(first.Close, next.Close);
        Assert.True(next.Volume.IsZero);
    }

    [Fact]
    public void Issue5704_ExtremeDeclaredPrecisionCannotWrapToUnitStep()
    {
        Assert.Equal(1000m, VenuePrecision.FromDeclaredPlaces(-3).Increment);
        Assert.Equal(1e28m, VenuePrecision.FromDeclaredPlaces(long.MinValue).Increment);
    }

    [Fact]
    public void Issue5745_FeeDescriptionsKeepNotesAndIdentifyUnknownModes()
    {
        var venue = new FeeSettings { Note = " preferred tier " };
        Assert.Equal("venue rates (preferred tier)", venue.Describe());
        Assert.EndsWith("(preferred tier)", venue.Describe(TestInstruments.BtcUsdt()), StringComparison.Ordinal);
        Assert.Contains("rogue", (venue with { Mode = "rogue" }).Describe(), StringComparison.Ordinal);
        Assert.Equal("custom 0.1% / 0.2%", new FeeSettings { Mode = "custom", Maker = 0.001m, Taker = 0.002m }.Describe());
    }
}
