using System.Text.Json;
using Bytex.Adapters.Bitget;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Adapters;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;

namespace Bytex.Adapters.Tests.Bitget;

public sealed partial class BitgetDataClientTests
{
    private const string BeforeBook = """
        {"action":"update","arg":{"instType":"SPOT","channel":"books","instId":"BTCUSDT"},
         "data":[{"asks":[["110","2"]],"bids":[["100","3"]],"seq":"5","ts":"1790358780000"}]}
        """;

    [Fact]
    public async Task Issue4265_BatchTwo_ReacquiredBookWaitsForANewSnapshot()
    {
        await using var rig = await new Rig().ConnectAsync();
        await rig.Client.SubscribeAsync(Commands.Book(_spot, 0), default);
        await rig.Session.SendTextAsync(BeforeBook.Replace("update", "snapshot", StringComparison.Ordinal));
        Assert.IsType<OrderBookDeltas>(await rig.Sink.NextDataAsync());
        Assert.IsType<QuoteTick>(await rig.Sink.NextDataAsync());
        await rig.Client.UnsubscribeAsync(new UnsubscribeOrderBookDeltas(_spot, null, Guid.NewGuid(), TestTradingRuntime.Now), default);
        await rig.Client.SubscribeAsync(Commands.Book(_spot, 0), default);
        await rig.Session.SendTextAsync(BeforeBook);
        await rig.Session.SendTextAsync(BeforeBook.Replace("update", "snapshot", StringComparison.Ordinal).Replace("110", "112", StringComparison.Ordinal));
        var book = Assert.IsType<OrderBookDeltas>(await rig.Sink.NextDataAsync());
        Assert.Equal(BookAction.Clear, book.Deltas[0].Action);
        Assert.Equal(112m, Assert.IsType<QuoteTick>(await rig.Sink.NextDataAsync()).Ask.Value);
    }

    [Fact]
    public async Task Futures_books_wait_for_a_fresh_snapshot_after_a_previous_sequence_gap()
    {
        await using var rig = await new Rig(BitgetProductType.UsdtFutures).ConnectAsync();
        await rig.Client.SubscribeAsync(Commands.Book(_perp, 0), default);
        Assert.Equal("subscribe USDT-FUTURES/books/BTCUSDT", await rig.NextControlMessageAsync());
        var read = OfflineVenue.Delegate<Action<string, JsonElement, bool, bool>>(rig.Client, "HandleBook");
        void Push(string data, bool snapshot = false) =>
            read("BTCUSDT", JsonSerializer.Deserialize<JsonElement>(data), snapshot, true);

        Push("""[{"seq":"10","bids":[["100","1"]],"asks":[["110","1"]]}]""", true);
        Assert.Single(rig.Sink.TakeData().OfType<QuoteTick>());
        Push("""[{"seq":"13","pseq":"12","bids":[["105","1"]],"asks":[]}]""");
        Push("""[{"seq":"14","pseq":"13","bids":[["106","1"]],"asks":[]}]""");
        Assert.Empty(rig.Sink.TakeData());
        Assert.Equal("unsubscribe USDT-FUTURES/books/BTCUSDT", await rig.NextControlMessageAsync());
        Assert.Equal("subscribe USDT-FUTURES/books/BTCUSDT", await rig.NextControlMessageAsync());

        Push("""[{"seq":"20","bids":[["101","2"]],"asks":[["108","3"]]}]""", true);
        Push("""[{"seq":"24","pseq":"20","bids":[["102","1"]],"asks":[]}]""");
        var quotes = rig.Sink.TakeData().OfType<QuoteTick>().ToArray();
        Assert.Equal([101m, 102m], quotes.Select(q => q.Bid.Value));
        Assert.All(quotes, q => Assert.Equal(108m, q.Ask.Value));
    }

    [Fact]
    public async Task Issue4715_BatchTwo_NoZeroSizeTickerOrUnseededDelta()
    {
        await using var rig = await new Rig().ConnectAsync();
        await rig.Client.SubscribeAsync(Commands.Book(_spot, 0), default);
        await rig.Session.SendTextAsync("""
            {"action":"update","arg":{"channel":"ticker","instId":"BTCUSDT"},"data":[
            {"instId":"BTCUSDT","bidPr":"100","askPr":"103","bidSz":"1","askSz":"0"}]}
            """);
        await rig.Session.SendTextAsync(BeforeBook);
        await rig.Session.SendTextAsync(BeforeBook.Replace("update", "snapshot", StringComparison.Ordinal));
        await rig.Session.SendTextAsync(BeforeBook.Replace("\"100\"", "\"102\"", StringComparison.Ordinal));
        Assert.Equal(BookAction.Clear, Assert.IsType<OrderBookDeltas>(await rig.Sink.NextDataAsync()).Deltas[0].Action);
        Assert.Equal(100m, Assert.IsType<QuoteTick>(await rig.Sink.NextDataAsync()).Bid.Value);
        Assert.IsType<OrderBookDeltas>(await rig.Sink.NextDataAsync());
        Assert.Equal(102m, Assert.IsType<QuoteTick>(await rig.Sink.NextDataAsync()).Bid.Value);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Issue4874_BatchTwo_LiveAndRecentTradesRequirePositiveAmounts(bool socket)
    {
        const string trades = """
            [{"tradeId":"3","price":"102","size":"2","ts":"1790359841571","side":"buy"},
             {"tradeId":"2","price":"101","size":"0","ts":"1790359841570","side":"buy"},
             {"tradeId":"1","price":"0","size":"1","ts":"1790359841500","side":"sell"}]
            """;
        await using var rig = await new Rig(trades: trades).ConnectAsync();
        TradeTick tick;
        if (socket)
        {
            await rig.Session.SendTextAsync($$"""
                {"action":"update","arg":{"instType":"SPOT","channel":"trade","instId":"BTCUSDT"},"data":{{trades}}}
                """);
            tick = Assert.IsType<TradeTick>(await rig.Sink.NextDataAsync());
        }
        else
        {
            await rig.Client.RequestAsync(Commands.RequestTrades(_spot), default);
            tick = Assert.IsType<TradeTick>(Assert.Single((await rig.Sink.NextResponseAsync()).Data));
        }
        Assert.Equal(("3", 102m, 2m), (tick.TradeId.Value, tick.Price.Value, tick.Size.Value));
    }

    [Fact]
    public async Task Issue4880_BatchTwo_ZeroReferencesNeverReachSubscribers()
    {
        await using var rig = await new Rig(BitgetProductType.UsdtFutures).ConnectAsync();
        await rig.Session.SendTextAsync("""
            {"action":"update","arg":{"channel":"ticker","instId":"BTCUSDT"},"data":[
            {"instId":"BTCUSDT","markPrice":"0","indexPrice":"0"},
            {"instId":"BTCUSDT","markPrice":"","indexPrice":""},
            {"instId":"BTCUSDT","markPrice":"100","indexPrice":"102"}]}
            """);
        Assert.Equal(100m, Assert.IsType<MarkPriceUpdate>(await rig.Sink.NextDataAsync()).Value.Value);
        Assert.Equal(102m, Assert.IsType<IndexPriceUpdate>(await rig.Sink.NextDataAsync()).Value.Value);
    }

    [Fact]
    public async Task Issue5048_BatchTwo_InvalidUpdateCannotOverwriteAGoodCandle()
    {
        await using var rig = await new Rig().ConnectAsync();
        await rig.Client.SubscribeAsync(Commands.Bars(_spotBars), default);
        await rig.NextControlMessageAsync();
        await rig.Session.SendTextAsync(BitgetPayloads.CandleUpdate("1790358780000", "83720", "2"));
        await rig.Session.SendTextAsync(BitgetPayloads.CandleUpdate("1790358780000", "83701", "5"));
        await rig.Session.SendTextAsync(BitgetPayloads.CandleUpdate("1790358840000", "83721", "1"));
        var bar = Assert.IsType<Bar>(await rig.Sink.NextDataAsync());
        Assert.Equal((83720m, 2m), (bar.Close.Value, bar.Volume.Value));
    }
}
