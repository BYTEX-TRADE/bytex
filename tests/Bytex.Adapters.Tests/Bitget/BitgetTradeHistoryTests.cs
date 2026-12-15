using Bytex.Adapters.Bitget;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Adapters;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;

namespace Bytex.Adapters.Tests.Bitget;

// Why: Bitget's fills endpoint has no start/end parameters and answers newest-first. FetchTradesAsync previously sent
// request.Limit to the venue even when Start/End were set (so newer out-of-window trades consumed the limit), and did
// not apply Limit (or Start-anchoring) after local filtering.
public sealed class BitgetTradeHistoryTests
{
    private static readonly MarketKey _spot = MarketKey.Parse("bx-market:v2/BITGET/BTCUSDT");

    private static string FillsPayload() => BitgetPayloads.Envelope("""
        [{"symbol":"BTCUSDT","tradeId":"t4","side":"buy","price":"84004","size":"0.01","ts":"1700000004000"},
         {"symbol":"BTCUSDT","tradeId":"t3","side":"sell","price":"84003","size":"0.01","ts":"1700000003000"},
         {"symbol":"BTCUSDT","tradeId":"t2","side":"buy","price":"84002","size":"0.01","ts":"1700000002000"},
         {"symbol":"BTCUSDT","tradeId":"t1","side":"sell","price":"84001","size":"0.01","ts":"1700000001000"}]
        """);

    [Fact]
    public async Task Windowed_trade_request_fetches_full_page_before_filtering_and_anchors_limit()
    {
        Routes routes = new Routes()
            .On("GET", BitgetInstrumentProvider.SpotSymbolsPath, BitgetPayloads.SpotSymbols)
            .On("GET", "/api/v2/spot/market/fills", r =>
            {
                int limit = int.Parse(r.Query("limit")!, System.Globalization.CultureInfo.InvariantCulture);
                return limit < 4
                    ? StubResponse.Json(BitgetPayloads.Envelope("""
                        [{"symbol":"BTCUSDT","tradeId":"t4","side":"buy","price":"84004","size":"0.01","ts":"1700000004000"}]
                        """))
                    : StubResponse.Json(FillsPayload());
            });

        await using LoopbackServer server = new(routes.Handle);
        using TestTradingRuntime runtime = new();
        BitgetDataClient client = new(new ClientId("BITGET"), new BitgetDataClientConfig
        {
            ProductType = BitgetProductType.Spot,
            BaseUrlHttp = server.HttpBase,
            BaseUrlWs = server.WsBase,
            InstrumentProvider = new InstrumentProviderConfig { LoadAll = true },
        }, runtime.Services);
        RecordingDataSink sink = new();
        client.AttachSink(sink);
        await client.Instruments.LoadAllAsync(CancellationToken.None);

        // Start + End + Limit=1 must ask the venue for 100 so t4 does not hide t1..t3, and take oldest (t1).
        await client.RequestAsync(
            Commands.RequestTrades(
                _spot,
                start: UnixNanos.FromMilliseconds(1_700_000_001_000),
                end: UnixNanos.FromMilliseconds(1_700_000_003_000),
                limit: 1),
            CancellationToken.None);

        DataResponse startAnchored = await sink.NextResponseAsync();
        TradeTick[] startTrades = [.. startAnchored.Data.Cast<TradeTick>()];
        Assert.Equal("100", server.RequestsTo("/api/v2/spot/market/fills")[0].Query("limit"));
        Assert.Single(startTrades);
        Assert.Equal("t1", startTrades[0].TradeId.Value);

        // Without Start, End + Limit=2 must take newest 2 within the window (t2, t3).
        await client.RequestAsync(
            Commands.RequestTrades(
                _spot,
                start: null,
                end: UnixNanos.FromMilliseconds(1_700_000_003_000),
                limit: 2),
            CancellationToken.None);

        DataResponse endAnchored = await sink.NextResponseAsync();
        TradeTick[] endTrades = [.. endAnchored.Data.Cast<TradeTick>()];
        Assert.Equal(["t2", "t3"], endTrades.Select(t => t.TradeId.Value).ToArray());
    }
}
