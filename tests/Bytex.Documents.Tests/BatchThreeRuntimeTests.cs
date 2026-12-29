using System.Reflection;
using System.Text.Json;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Annotations;
using Bytex.Documents.Runtime;

namespace Bytex.Documents.Tests;

public sealed class BatchThreeRuntimeTests
{
    [Fact]
    public void Issue3817_LadderDistributesAllTenLotsAcrossThreeRungs()
    {
        CurrencyPair market = new(new InstrumentSpec
        {
            Id = new MarketKey(new Symbol("LOTS"), Fixtures.Sim),
            AssetClass = AssetClass.Crypto, InstrumentClass = InstrumentClass.Spot,
            BaseCurrency = Currencies.BTC, QuoteCurrency = Currencies.USD,
            PricePrecision = 0, SizePrecision = 0, PriceIncrement = new(1, 0), SizeIncrement = new(1, 0),
        });
        using NodeHarness h = new(market);
        var ladder = h.Create("act.ladder", new { levels = 3 });
        h.Eval(ladder, 1, new() { ["trigger"] = true, ["quantity"] = 10m, ["from"] = 90m, ["to"] = 100m });
        Assert.Equal(3, h.Orders.Count);
        Assert.All(h.Orders, o => Assert.True(o.Quantity.Value is 3m or 4m));
        Assert.Equal(10m, h.Orders.Sum(o => o.Quantity.Value));
    }

    [Fact]
    public void Issue4277_RepeatedStopPriceIsANoopEvenWithoutImprovementFilter()
    {
        using NodeHarness h = new();
        h.OnSubmit = order => Batch1NodeServices.Accept(h, order);
        h.SubmitOrder(h.OrderFactory.StopMarket(h.Market.Id, OrderSide.Sell, h.Market.MakeQuantity(1), h.Market.MakePrice(99), reduceOnly: true));
        var move = h.Create("act.moveStop", new { onlyImprove = false });
        void Request(int frame, decimal price)
        {
            h.Eval(move, frame, new() { ["trigger"] = true, ["price"] = price });
            h.Eval(move, frame + 1, new() { ["trigger"] = false });
        }
        Request(1, 99m);
        Request(3, 99m);
        Assert.Empty(h.Modified);
        Request(5, 98m);
        Assert.Equal(98m, Assert.Single(h.Modified).Trigger?.Value);
    }

    [Fact]
    public void Issue4802_CurrencyScopesValidateAndCanonicalizeCodes()
    {
        var instrument = Fixtures.BtcUsdt();
        Assert.Throws<ArgumentNullException>(() => AnnotationScope.ForCurrency(null!));
        Assert.Throws<ArgumentException>(() => AnnotationScope.ForCurrency(" "));
        var quote = AnnotationScope.ForCurrency("  usdt ", CurrencyRole.Quote);
        Assert.Equal(AnnotationScope.ForCurrency("USDT", CurrencyRole.Quote), quote);
        Assert.True(quote.Matches(instrument));
        Assert.True(new AnnotationScope(ScopeLevel.Currency, " btc ").Matches(instrument));
        Assert.Throws<ArgumentNullException>(() => quote.Matches(null!));
    }

    [Fact]
    public void Issue5024_BookImbalanceScalesBothQuantitiesTogether()
    {
        using NodeHarness h = new();
        var book = new OrderBook(h.Market.Id, BookType.L1);
        h.Store.AddOrderBook(book);
        var node = h.Create("data.book");
        void Check(decimal ask, decimal expected)
        {
            book.Apply(new QuoteTick(h.Market.Id, new(99, 0), new(100, 0), new(6e28m, 0), new(ask, 0), default, default));
            Assert.Equal(expected, h.Eval(node, 1)["imbalance"]);
        }
        Check(6e28m, 0m);
        Check(2e28m, 0.5m);
    }

    [Fact]
    public void Issue5026_WarmupRejectsBadCountAndUnrepresentableDeadlineBeforeRequests()
    {
        var config = new DocumentStrategyConfig { Document = Fixtures.Example("ema-cross") };
        Assert.Throws<ArgumentOutOfRangeException>(() => new DocumentStrategy(config with { WarmupBars = -1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DocumentStrategy(config with { WarmupTimeout = TimeSpan.MaxValue }));
        Assert.Empty(new DocumentStrategy(config with { WarmupBars = 0 }).Warmup);
    }

    [Fact]
    public void Issue5028_ExtremeOppositeSignsStayOutsideOrdinaryTolerance()
    {
        using NodeHarness h = new();
        foreach (var op in new[] { "eq", "neq" })
        {
            var node = h.Create("cond.compare", new { op, tolerance = 0.01m });
            Assert.Equal(op == "neq", h.Eval(node, 1, new() { ["a"] = decimal.MaxValue, ["b"] = decimal.MinValue })["out"]);
            Assert.Equal(op == "eq", h.Eval(node, 2, new() { ["a"] = -0.005m, ["b"] = 0.005m })["out"]);
        }
    }

    private static void Fund(NodeHarness h, Currency currency, decimal free)
    {
        var balance = AccountBalance.Of(new Money(free, currency), Money.Zero(currency));
        var state = new AccountState(new AccountId("SIM-001"), AccountType.Cash, null, true, [balance], [],
            new Dictionary<string, string>(StringComparer.Ordinal), Guid.NewGuid(), default, default);
        h.Store.AddAccount(new CashAccount(state));
    }

    [Fact]
    public void Issue5034_NegativeFreeInventoryCannotProduceASpotSale()
    {
        using NodeHarness h = new();
        Fund(h, Currencies.BTC, -1m);
        Assert.Equal(-1m, h.Cache.AccountForVenue(Fixtures.Sim)!.BalanceFree(Currencies.BTC)!.Value.Amount);
        Assert.Null(Sizing.Compute(h, h.Market, new NodeParams(null, new Dictionary<string, decimal>()), 10m, null, side: OrderSide.Sell));
    }

    [Fact]
    public void Issue5169_RepresentableTypicalAndMidpointSurviveLargeSums()
    {
        using NodeHarness h = new();
        var high = new Price(decimal.MaxValue, 0);
        var bar = h.Candle(1, 100) with { Open = high, Low = high, Close = high, High = high };
        Assert.Equal(high.Value, BarMath.Typical(bar));
        var quote = new QuoteTick(h.Market.Id, high, high, new(1, 0), new(1, 0), default, default);
        var frame = new Frame { Bar = bar, Trigger = FrameTrigger.Quote, Quote = quote };
        Assert.Equal(high.Value, new EvalContext(frame, "probe", new Dictionary<string, string>(), h).Last);
        h.Store.AddQuoteTick(quote);
        Assert.Equal(high.Value, h.Eval(h.Create("data.quotes"), 2)["mid"]);
    }

    [Fact]
    public void Issue5176_LossGateTripsExactlyAtLargePercentageLimit()
    {
        using NodeHarness h = new();
        Fund(h, Currencies.USDT, 6e28m);
        var gate = h.Create("risk.dailyLoss", new { unit = "percentOfBalance", limit = 2m });
        foreach (var pnl in new[] { -1.2e27m + 1m, -1.2e27m })
        {
            ((IStatefulNode)gate).LoadState(JsonSerializer.SerializeToElement(new { day = "1970-01-01", pnl }));
            var output = h.Eval(gate, 1);
            Assert.Equal(pnl, output["todayPnl"]);
            Assert.Equal(pnl > -1.2e27m, output["ok"]);
        }
    }

    [Fact]
    public void Issue5182_LargeBalanceSupportsPercentageSizingAndCeiling()
    {
        using NodeHarness h = new();
        Fund(h, Currencies.USDT, 6e28m);
        foreach (string mode in new[] { "percentOfBalance", "riskPercent" })
        {
            var settings = JsonSerializer.SerializeToElement(new { mode, value = 5, maxPercentOfBalance = 2 });
            var sizing = new NodeParams(settings, new Dictionary<string, decimal>());
            Assert.Equal(6e26m, Sizing.Compute(h, h.Market, sizing, 2m, 1m)?.Value);
        }
    }

    [Fact]
    public void Issue5413_InvalidAnnotationWindowsAreRejectedBeforeEventRetention()
    {
        var config = new DocumentStrategyConfig { Document = Fixtures.Example("ema-cross") };
        Assert.Throws<ArgumentOutOfRangeException>(() => new DocumentStrategy(config with { AnnotationWindow = TimeSpan.FromTicks(-1) }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DocumentStrategy(config with { AnnotationWindow = TimeSpan.MaxValue }));
        using var engine = new BacktestEngine(new BacktestEngineConfig { RunId = "annotations" });
        engine.AddInstrument(Fixtures.BtcUsdt());
        var strategy = new DocumentStrategy(config with { AnnotationWindow = TimeSpan.FromSeconds(1) });
        engine.AddStrategy(strategy);
        var now = engine.TradingRuntime.Clock.Timestamp;
        Annotation active = new(Guid.NewGuid(), now, now, null, [AnnotationScope.Global],
            "event", AnnotationSeverity.Critical, "active", null, null, "fixture");
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var receive = typeof(DocumentStrategy).GetMethod("OnData", flags)!;
        receive.Invoke(strategy, [active]);
        receive.Invoke(strategy, [active with { Id = Guid.NewGuid(), EventTime = now.AddNanos(-2_000_000_000) }]);
        var events = (List<Annotation>)typeof(DocumentStrategy).GetField("_annotations", flags)!.GetValue(strategy)!;
        Assert.Equal(active.Id, Assert.Single(events).Id);
    }
}
