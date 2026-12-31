using Bytex.Core.Caching;
using Bytex.Core.Common;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Tests.Support;
using Bytex.Core.Timing;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bytex.Core.Tests.Model;

public sealed class BatchTwoMarketStateTests
{
    private static readonly CandleSeries Volume = CandleSeries.Parse("bx-candle:v2/BINANCE/BTCUSDT/volume/10/last/computed");

    private static Bar Close(CandleSeries series, long timestamp, string price)
    {
        Price value = Price.Parse(price);
        UnixNanos time = UnixNanos.FromSeconds(timestamp);
        return new Bar(series, value, value, value, value, Quantity.Parse("10"), time, time);
    }

    [Fact]
    public void Issue4547_OverlappingHistoryPreservesIdenticalVolumeBoundaries()
    {
        Cache cache = new();
        Bar recent = Close(Volume, 8, "20");
        Bar previous = Close(Volume, 2, "19");
        cache.AddBar(recent);
        cache.AddBar(recent);
        cache.MergeHistory([previous, recent, recent]);
        cache.MergeHistory([previous, recent, recent]);
        Assert.Equal(new[] { recent, recent, previous }, cache.Bars(Volume));
    }

    [Fact]
    public void Issue5638_MidFallbackFollowsTheLatestTradeOrClose()
    {
        Cache cache = new();
        cache.AddBar(Close(Volume, 2, "19"));
        UnixNanos t = UnixNanos.FromSeconds(4);
        cache.AddTradeTick(new TradeTick(TestIds.BtcUsdt, Price.Parse("24"), Quantity.Parse("1"),
            AggressorSide.Buyer, new TradeId("trade"), t, t));
        Assert.Equal(24m, cache.Price(TestIds.BtcUsdt, PriceType.Mid)?.Value);
        cache.AddBar(Close(Volume, 8, "22"));
        Assert.Equal(22m, cache.Price(TestIds.BtcUsdt, PriceType.Mid)?.Value);
    }

    [Fact]
    public void Issue4750_AQuoteCannotRemoveRealOrdersFromTheL3Book()
    {
        OrderBook book = new(TestIds.BtcUsdt, BookType.L3);
        OrderBookDelta Add(ulong id, string size) => new(TestIds.BtcUsdt, BookAction.Add,
            new BookOrder(OrderSide.Buy, Price.Parse("20"), Quantity.Parse(size), id), RecordFlags.None, id, default, default);
        book.Apply(Add(1, "2"));
        book.Apply(Add(2, "3"));
        book.Apply(new QuoteTick(TestIds.BtcUsdt, Price.Parse("19"), Price.Parse("21"), Quantity.Parse("4"), Quantity.Parse("4"), default, default));
        Assert.Equal(5m, book.BestBidSize?.Value);
        book.Apply(Add(1, "0") with { Action = BookAction.Delete });
        Assert.Equal(3m, book.BestBidSize?.Value);
    }

    private sealed class StopFault() : Component(new ComponentId("disposal-probe"))
    {
        public int Releases { get; private set; }

        protected override void OnStop() => throw new InvalidOperationException("stop failure");
        protected override void OnDispose() => Releases++;
    }

    [Fact]
    public void Issue4055_DisposeReleasesResourcesWhenStoppingFails()
    {
        StopFault component = new();
        component.Initialize(new TestClock(), NullLoggerFactory.Instance);
        component.Start();
        var error = Assert.Throws<InvalidOperationException>(component.Dispose);
        Assert.Equal("stop failure", error.Message);
        Assert.Equal(1, component.Releases);
        component.Dispose();
        Assert.Equal(1, component.Releases);
    }

    private static class DeskA { public sealed class Tick; }
    private static class DeskB { public sealed class Tick; }

    [Fact]
    public void Issue5712_CustomTopicsSeparateTypesAndTheirGenericArguments()
    {
        var labels = new Dictionary<string, string> { ["scope"] = "spot" };
        var equivalentLabels = new Dictionary<string, string>(labels);
        string Topic<T>() => DataType.Of<T>(labels).Topic;
        Assert.NotEqual(Topic<DeskA.Tick>(), Topic<DeskB.Tick>());
        Assert.NotEqual(Topic<List<DeskA.Tick>>(), Topic<List<DeskB.Tick>>());
        Assert.Equal(Topic<List<DeskB.Tick>>(), DataType.Of<List<DeskB.Tick>>(equivalentLabels).Topic);
    }
}
