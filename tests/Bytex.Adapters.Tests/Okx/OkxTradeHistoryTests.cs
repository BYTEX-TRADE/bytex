using Bytex.Adapters.Okx;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Adapters;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;

namespace Bytex.Adapters.Tests.Okx;

// Why: OKX's /api/v5/market/trades endpoint has no time bounds and returns newest-first. FetchTradesAsync previously
// sent request.Limit to OKX even when Start/End were set (letting newer out-of-window trades consume the limit) and
// omitted Take/TakeLast limiting after local filtering.
public sealed class OkxTradeHistoryTests
{
    private static readonly MarketKey _pair = MarketKey.Parse("bx-market:v2/OKX/BTC-USDT");

    private static string TradesPayload() => """
        {"code":"0","msg":"","data":[
          {"instId":"BTC-USDT","tradeId":"t4","px":"84004","sz":"0.01","side":"buy","ts":"1700000004000"},
          {"instId":"BTC-USDT","tradeId":"t3","px":"84003","sz":"0.01","side":"sell","ts":"1700000003000"},
          {"instId":"BTC-USDT","tradeId":"t2","px":"84002","sz":"0.01","side":"buy","ts":"1700000002000"},
          {"instId":"BTC-USDT","tradeId":"t1","px":"84001","sz":"0.01","side":"sell","ts":"1700000001000"}]}
        """;

    [Fact]
    public async Task Windowed_trade_request_fetches_full_page_before_filtering_and_anchors_limit()
    {
        Routes routes = new Routes()
            .On("GET", "/api/v5/public/instruments", OkxPayloads.SpotInstruments)
            .On("GET", "/api/v5/market/trades", r =>
            {
                int limit = int.Parse(r.Query("limit")!, System.Globalization.CultureInfo.InvariantCulture);
                return limit < 4
                    ? StubResponse.Json("""
                        {"code":"0","msg":"","data":[
                          {"instId":"BTC-USDT","tradeId":"t4","px":"84004","sz":"0.01","side":"buy","ts":"1700000004000"}]}
                        """)
                    : StubResponse.Json(TradesPayload());
            });

        await using LoopbackServer server = new(routes.Handle);
        using TestTradingRuntime runtime = new();
        OkxDataClient client = new(new ClientId("OKX"), new OkxDataClientConfig
        {
            InstrumentType = OkxInstrumentType.Spot,
            BaseUrlHttp = server.HttpBase,
            BaseUrlWs = server.WsBase,
            InstrumentProvider = new InstrumentProviderConfig { LoadAll = true },
        }, runtime.Services);
        RecordingDataSink sink = new();
        client.AttachSink(sink);
        await client.Instruments.LoadAllAsync(CancellationToken.None);

        // Start + End + Limit=1 must ask OKX for 500 so t4 does not hide t1..t3, and return oldest (t1).
        await client.RequestAsync(
            Commands.RequestTrades(
                _pair,
                start: UnixNanos.FromMilliseconds(1_700_000_001_000),
                end: UnixNanos.FromMilliseconds(1_700_000_003_000),
                limit: 1),
            CancellationToken.None);

        DataResponse startAnchored = await sink.NextResponseAsync();
        TradeTick[] startTrades = [.. startAnchored.Data.Cast<TradeTick>()];
        Assert.Equal("500", server.RequestsTo("/api/v5/market/trades")[0].Query("limit"));
        Assert.Single(startTrades);
        Assert.Equal("t1", startTrades[0].TradeId.Value);

        // Without Start, End + Limit=2 must take newest 2 within the window (t2, t3).
        await client.RequestAsync(
            Commands.RequestTrades(
                _pair,
                start: null,
                end: UnixNanos.FromMilliseconds(1_700_000_003_000),
                limit: 2),
            CancellationToken.None);

        DataResponse endAnchored = await sink.NextResponseAsync();
        TradeTick[] endTrades = [.. endAnchored.Data.Cast<TradeTick>()];
        Assert.Equal(["t2", "t3"], endTrades.Select(t => t.TradeId.Value).ToArray());
    }
}
