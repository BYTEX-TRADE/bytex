using Bytex.Adapters.Kucoin;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;
using Bytex.Live.Network;

namespace Bytex.Adapters.Tests.Kucoin;

// Recorded answers fed through a stub handler, so no listener is started. The futures client
// already bounds its recent trades by the requested window; the spot client must do the same.
public sealed class KucoinRecordedTests
{
    private static readonly MarketKey _btc = MarketKey.Parse("bx-market:v2/KUCOIN/BTC-USDT");

    [Fact]
    public async Task Spot_recent_trades_are_bounded_by_the_requested_window()
    {
        using TestTradingRuntime runtime = new();
        KucoinDataClient client = new(new ClientId("KUCOIN"), new KucoinDataClientConfig
        {
            BaseUrlHttp = OfflineVenue.Origin,
        }, runtime.Services);
        RecordingDataSink sink = new();
        client.AttachSink(sink);
        KucoinHttp http = OfflineVenue.Read<KucoinHttp>(client, "_http");
        OfflineVenue venue = OfflineVenue.Attach(OfflineVenue.Read<HttpClientWrapper>(http, "_http"));
        venue.Reply = request => request.RequestUri!.AbsolutePath switch
        {
            "/api/v2/symbols" => KucoinPayloads.Symbols,
            "/api/v1/market/histories" => KucoinPayloads.Envelope("""
                [{"sequence":"2","price":"67122.9","size":"0.01792257","side":"sell","time":1729177117878000000},
                 {"sequence":"1","price":"67122","size":"0.000025","side":"buy","time":1729177117877000000}]
                """),
            _ => throw new InvalidOperationException($"Unexpected request to {request.RequestUri.AbsolutePath}."),
        };
        await client.Instruments.LoadAllAsync(CancellationToken.None);

        UnixNanos at = new(1_729_177_117_877_000_000);
        await client.RequestAsync(Commands.RequestTrades(_btc, at, at, limit: 1), CancellationToken.None);
        DataResponse response = await sink.NextResponseAsync();

        Assert.Equal(["1"], response.Data.Cast<TradeTick>().Select(t => t.TradeId.Value));
        client.Dispose();
    }
}
