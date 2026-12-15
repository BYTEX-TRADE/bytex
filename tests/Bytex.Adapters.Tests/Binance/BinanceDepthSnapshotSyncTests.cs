using Bytex.Adapters.Binance;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;

namespace Bytex.Adapters.Tests.Binance;

// Why: a Binance book is a REST snapshot followed by depth diffs, and the two only meet through their update ids. The
// snapshot is the book as of lastUpdateId; a diff covers the updates U through u. A diff whose final update id u is at
// or below the snapshot's lastUpdateId describes changes the snapshot already contains, so applying it after the
// snapshot puts back sizes and levels the venue has since replaced.
public sealed class BinanceDepthSnapshotSyncTests
{
    private static readonly MarketKey _spotBtc = MarketKey.Parse("bx-market:v2/BINANCE/BTCUSDT");

    /// <summary>A diff that starts right after the fixture snapshot's lastUpdateId of 1027024.</summary>
    private const string DepthUpdateAfterSnapshot = """
        {"stream":"btcusdt@depth@100ms","data":{"e":"depthUpdate","E":1672515783136,"s":"BTCUSDT","U":1027025,"u":1027030,"b":[["25000.00","3.00000"]],"a":[["25000.02","11.00000"]]}}
        """;

    [Fact(Skip = "BUG: #843 - BinanceDataClient applies depth diffs the REST snapshot already contains")]
    public async Task A_depth_diff_the_snapshot_already_contains_is_not_published_after_the_snapshot()
    {
        Routes routes = new Routes()
            .On("GET", "/api/v3/exchangeInfo", BinancePayloads.SpotExchangeInfo)
            .On("GET", "/api/v3/depth", BinancePayloads.DepthSnapshot);
        await using LoopbackServer server = new(routes.Handle);
        using TestTradingRuntime tradingRuntime = new();
        BinanceDataClientConfig config = new()
        {
            AccountType = BinanceAccountType.Spot,
            BaseUrlHttp = server.HttpBase,
            BaseUrlWs = server.WsBase,
            InstrumentProvider = new Core.Adapters.InstrumentProviderConfig { LoadAll = true },
        };
        BinanceDataClient client = new(new ClientId("BINANCE"), config, tradingRuntime.Services);
        try
        {
            RecordingDataSink sink = new();
            client.AttachSink(sink);
            await client.ConnectAsync(CancellationToken.None).WaitAsync(Wait.Timeout);
            WsSession session = await server.NextSessionAsync();

            await client.SubscribeAsync(Commands.Book(_spotBtc), CancellationToken.None);
            OrderBookDeltas snapshot = Assert.IsType<OrderBookDeltas>(await sink.NextDataAsync());
            Assert.True(snapshot.IsSnapshot);
            Assert.Equal(1_027_024UL, snapshot.Sequence);

            // Arrives after the snapshot was published, but its updates (157..160) are older than the snapshot (1027024).
            await session.SendTextAsync(BinancePayloads.DepthUpdate);
            await session.SendTextAsync(DepthUpdateAfterSnapshot);

            // The stale diff must not reach the book: if it did, 25000.00 would go back to 1.5 and 25000.01 would
            // reappear although the snapshot has neither.
            OrderBookDeltas next = Assert.IsType<OrderBookDeltas>(await sink.NextDataAsync());
            Assert.False(next.IsSnapshot);
            Assert.Equal(1_027_030UL, next.Sequence);

            OrderBook book = new(_spotBtc, BookType.L2);
            book.Apply(snapshot);
            book.Apply(next);
            Assert.Equal(new Price(25_000.00m, 2), book.BestBidPrice);
            Assert.Equal(3m, book.BestBidSize!.Value.Value);
            Assert.Equal(new Price(25_000.02m, 2), book.BestAskPrice);
            Assert.Equal(11m, book.BestAskSize!.Value.Value);
        }
        finally
        {
            client.Dispose();
        }
    }
}
