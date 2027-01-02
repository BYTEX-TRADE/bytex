using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;

namespace Bytex.Adapters.Tests.Hyperliquid;

/// <summary>
/// The book, over the venue's <c>l2</c> channel: a snapshot and then the changes to it. The older <c>l2Book</c>
/// channel sends the whole book each time, but measured on 2 January 2027 it does so only every 18 seconds.
/// </summary>
public sealed partial class HyperliquidDataClientTests
{
    private const string BookSnapshot = """
        {"channel":"l2","data":{"s":{"coin":"BTC","time":1790358575700,"levels":[
        [{"px":"100","sz":"1","n":1},{"px":"99","sz":"2","n":1},{"px":"97","sz":"3","n":2}],
        [{"px":"101","sz":"4","n":1},{"px":"102","sz":"5","n":1},{"px":"104","sz":"6","n":3}]]}}}
        """;

    // Drops bid 100 and ask 104, resizes bid 99, and adds bid 98 and ask 103.
    private const string BookChange =
        """{"c":"BTC","t":1790358576200,"l":[[{"p":"98","s":"7"},{"p":"99","s":"8"}],[{"p":"103","s":"9"}]],"r":[[0],[2]]}""";

    private static string Compressed(string change)
    {
        using MemoryStream packed = new();
        using (DeflateStream deflate = new(packed, CompressionLevel.Optimal, leaveOpen: true))
        {
            deflate.Write(Encoding.UTF8.GetBytes(change));
        }

        return """{"channel":"l2","data":{"c":"<packed>"}}""".Replace("<packed>", Convert.ToBase64String(packed.ToArray()), StringComparison.Ordinal);
    }

    private static string Plain(string change) => """{"channel":"l2","data":{"u":<change>}}""".Replace("<change>", change, StringComparison.Ordinal);

    private static async Task<(decimal Price, decimal Size)[]> NextBookAsync(Rig rig)
    {
        QuoteTick quote = Assert.IsType<QuoteTick>(await rig.Sink.NextDataAsync());
        OrderBookDeltas book = Assert.IsType<OrderBookDeltas>(await rig.Sink.NextDataAsync());
        Assert.Equal(book.EventTime, quote.EventTime);
        Assert.Equal(RecordFlags.Snapshot | RecordFlags.Last, book.Flags);
        Assert.Equal(BookAction.Clear, book.Deltas[0].Action);
        return book.Deltas.Skip(1).Select(d => (d.Order.Price.Value, d.Order.Size.Value)).ToArray();
    }

    private static async Task<Rig> BookRigAsync()
    {
        Rig rig = await new Rig().ConnectAsync();
        await rig.Client.SubscribeAsync(Commands.Book(rig.Btc), CancellationToken.None);
        AssertBookRequest("subscribe", await rig.NextSubscriptionAsync());
        return rig;
    }

    private static void AssertBookRequest(string method, JsonElement sent)
    {
        Assert.Equal(method, sent.GetProperty("method").GetString());
        Assert.Equal("""{"type":"l2","c":"BTC"}""", sent.GetProperty("subscription").GetRawText());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_book_change_is_applied_and_the_complete_book_is_published(bool compressed)
    {
        await using Rig rig = await BookRigAsync();

        await rig.Session.SendTextAsync(BookSnapshot);
        Assert.Equal([(100m, 1m), (99m, 2m), (97m, 3m), (101m, 4m), (102m, 5m), (104m, 6m)], await NextBookAsync(rig));

        await rig.Session.SendTextAsync(compressed ? Compressed(BookChange) : Plain(BookChange));
        Assert.Equal([(99m, 8m), (98m, 7m), (97m, 3m), (101m, 4m), (102m, 5m), (103m, 9m)], await NextBookAsync(rig));
    }

    [Theory]
    [InlineData("""{"channel":"l2","data":{"u":{"c":"BTC","t":1790358576200,"l":[[],[]],"r":[[3],[]]}}}""")]
    [InlineData("""{"channel":"l2","data":{"c":"bm90IGRlZmxhdGU="}}""")]
    public async Task A_book_change_that_cannot_be_applied_starts_the_book_again(string broken)
    {
        await using Rig rig = await BookRigAsync();
        await rig.Session.SendTextAsync(BookSnapshot);
        await NextBookAsync(rig);

        await rig.Session.SendTextAsync(broken);
        AssertBookRequest("unsubscribe", await rig.NextSubscriptionAsync());
        AssertBookRequest("subscribe", await rig.NextSubscriptionAsync());

        // Still on its way from before the restart: there is no book for it to change.
        await rig.Session.SendTextAsync(Plain(BookChange));
        await rig.Session.SendTextAsync(BookSnapshot);
        Assert.Equal((100m, 1m), (await NextBookAsync(rig))[0]);
    }

    [Fact]
    public async Task A_book_change_after_the_unsubscribe_is_not_published()
    {
        await using Rig rig = await BookRigAsync();
        await rig.Session.SendTextAsync(BookSnapshot);
        await NextBookAsync(rig);

        await rig.Client.UnsubscribeAsync(
            new UnsubscribeOrderBookDeltas(rig.Btc, null, Guid.NewGuid(), TestTradingRuntime.Now), CancellationToken.None);
        AssertBookRequest("unsubscribe", await rig.NextSubscriptionAsync());

        await rig.Session.SendTextAsync(Plain(BookChange));
        await rig.Session.SendTextAsync(Fixtures.HyperliquidPayloads.BboChannel);
        Assert.Equal(83757m, Assert.IsType<QuoteTick>(await rig.Sink.NextDataAsync()).Bid.Value);
    }
}
