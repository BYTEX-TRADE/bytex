using System.Globalization;
using Bytex.Adapters.Bitget;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Adapters;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;
using Bytex.Live.Network;

namespace Bytex.Adapters.Tests.Bitget;

// Recorded answers fed through a stub handler, so no listener is started. The venue's recent-trades
// page is newest first and honours the limit it is sent, exactly as the real endpoint does.
public sealed class BitgetRecordedTests
{
    private static readonly MarketKey _spot = MarketKey.Parse("bx-market:v2/BITGET/BTCUSDT");

    // Five trades, newest first: ids 105..101, one second apart from 1790359841000 ms.
    private static readonly string[] _rows =
    [
        """{"symbol":"BTCUSDT","tradeId":"105","side":"buy","price":"105","size":"1","ts":"1790359845000"}""",
        """{"symbol":"BTCUSDT","tradeId":"104","side":"buy","price":"104","size":"1","ts":"1790359844000"}""",
        """{"symbol":"BTCUSDT","tradeId":"103","side":"buy","price":"103","size":"1","ts":"1790359843000"}""",
        """{"symbol":"BTCUSDT","tradeId":"102","side":"buy","price":"102","size":"1","ts":"1790359842000"}""",
        """{"symbol":"BTCUSDT","tradeId":"101","side":"buy","price":"101","size":"1","ts":"1790359841000"}""",
    ];

    [Fact]
    public async Task Windowed_recent_trades_read_the_full_page_before_trimming()
    {
        using TestTradingRuntime runtime = new();
        BitgetDataClient client = new(new ClientId("BITGET"), new BitgetDataClientConfig
        {
            ProductType = BitgetProductType.Spot,
            BaseUrlHttp = OfflineVenue.Origin,
            InstrumentProvider = new InstrumentProviderConfig { LoadAll = true },
        }, runtime.Services);
        RecordingDataSink sink = new();
        client.AttachSink(sink);
        BitgetHttp http = OfflineVenue.Read<BitgetHttp>(client, "_http");
        OfflineVenue venue = OfflineVenue.Attach(OfflineVenue.Read<HttpClientWrapper>(http, "_http"));
        venue.Reply = request => request.RequestUri!.AbsolutePath switch
        {
            BitgetInstrumentProvider.SpotSymbolsPath => BitgetPayloads.SpotSymbols,
            "/api/v2/spot/market/fills" => BitgetPayloads.Envelope(
                "[" + string.Join(",", _rows.Take(LimitOf(request))) + "]"),
            _ => throw new InvalidOperationException($"Unexpected request to {request.RequestUri.AbsolutePath}."),
        };
        await client.Instruments.LoadAllAsync(CancellationToken.None);

        // Anchored at the oldest trade, the limit counts forward from the start.
        UnixNanos start = UnixNanos.FromMilliseconds(1790359841000);
        await client.RequestAsync(Commands.RequestTrades(_spot, start: start, limit: 2), CancellationToken.None);
        DataResponse anchored = await sink.NextResponseAsync();
        Assert.Equal(["101", "102"], anchored.Data.Cast<TradeTick>().Select(t => t.TradeId.Value));

        // Bounded by an end inside the page, the trades under it are still found.
        UnixNanos end = UnixNanos.FromMilliseconds(1790359842000);
        await client.RequestAsync(Commands.RequestTrades(_spot, end: end, limit: 2), CancellationToken.None);
        DataResponse bounded = await sink.NextResponseAsync();
        Assert.Equal(["101", "102"], bounded.Data.Cast<TradeTick>().Select(t => t.TradeId.Value));

        client.Dispose();
    }

    private static int LimitOf(HttpRequestMessage request)
    {
        foreach (string pair in request.RequestUri!.Query.TrimStart('?').Split('&'))
        {
            string[] parts = pair.Split('=', 2);
            if (parts.Length == 2 && parts[0] == "limit")
            {
                return int.Parse(parts[1], CultureInfo.InvariantCulture);
            }
        }

        return _rows.Length;
    }
}
