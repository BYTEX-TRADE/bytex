using Bytex.Adapters.Binance;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;

namespace Bytex.Adapters.Tests.Binance;

// Why: a Binance book is only a REST snapshot plus every depth diff after it. A dropped socket loses the diffs that
// were sent while it was down, and the venue does not replay them, so a book that carries on from the diffs after a
// reconnect is missing every change made during the gap - permanently, for any level that is not touched again. The
// only way back to a correct book is a fresh snapshot, which is what the subscription did the first time.
public sealed class BinanceBookReconnectTests
{
    private static readonly MarketKey _spotBtc = MarketKey.Parse("bx-market:v2/BINANCE/BTCUSDT");

    [Fact(Skip = "BUG: #844 - BinanceDataClient resumes depth diffs after a reconnect without a new book snapshot")]
    public async Task After_the_socket_reconnects_a_book_subscription_is_seeded_again_from_a_fresh_snapshot()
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
            WsSession first = await server.NextSessionAsync();

            await client.SubscribeAsync(Commands.Book(_spotBtc), CancellationToken.None);
            OrderBookDeltas seeded = Assert.IsType<OrderBookDeltas>(await sink.NextDataAsync());
            Assert.True(seeded.IsSnapshot);
            Assert.Single(server.RequestsTo("/api/v3/depth"));

            first.Drop();
            WsSession second = await server.NextSessionAsync();
            Assert.Contains("btcusdt@depth@100ms", await second.ReceiveTextAsync());

            // Whatever the book held before the drop is no longer known to be true, so the next thing published for
            // it has to be a new snapshot rather than the next diff.
            OrderBookDeltas reseeded = Assert.IsType<OrderBookDeltas>(await sink.NextDataAsync());
            Assert.True(reseeded.IsSnapshot);
            Assert.Equal(_spotBtc, reseeded.MarketKey);
            Assert.Equal(BookAction.Clear, reseeded.Deltas[0].Action);
            Assert.Equal(2, server.RequestsTo("/api/v3/depth").Count);
        }
        finally
        {
            client.Dispose();
        }
    }
}
