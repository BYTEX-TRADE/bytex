using Bytex.Adapters.Bybit;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Adapters;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;

namespace Bytex.Adapters.Tests.Bybit;

// Why: Bybit's recent-trade endpoint takes only symbol/category/limit and returns newest-first without start/end
// parameters. FetchTradesAsync previously ignored Start/End completely and forwarded request.Limit to the venue,
// letting out-of-window newer trades consume the limit.
public sealed class BybitTradeHistoryTests
{
    private static readonly MarketKey _perp = MarketKey.Parse("bx-market:v2/BYBIT/BTCUSDT-PERP");

    private static string RecentTradesPayload() => BybitPayloads.Envelope("""
        {"category":"linear","list":[
          {"execId":"t4","symbol":"BTCUSDT","price":"50004","size":"0.1","side":"Buy","time":"1700000004000","isBlockTrade":false},
          {"execId":"t3","symbol":"BTCUSDT","price":"50003","size":"0.1","side":"Sell","time":"1700000003000","isBlockTrade":false},
          {"execId":"t2","symbol":"BTCUSDT","price":"50002","size":"0.1","side":"Buy","time":"1700000002000","isBlockTrade":false},
          {"execId":"t1","symbol":"BTCUSDT","price":"50001","size":"0.1","side":"Sell","time":"1700000001000","isBlockTrade":false}]}
        """);

    private static BybitDataClient CreateClient(LoopbackServer server, TestTradingRuntime runtime)
    {
        return new BybitDataClient(new ClientId("BYBIT"), new BybitDataClientConfig
        {
            ProductType = BybitProductType.Linear,
            BaseUrlHttp = server.HttpBase,
            BaseUrlWs = server.WsBase,
            InstrumentProvider = new InstrumentProviderConfig { LoadAll = true },
        }, runtime.Services);
    }

    [Fact]
    public async Task Windowed_trade_request_filters_bounds_fetches_full_page_and_anchors_limit_on_start()
    {
        string instruments = BybitPayloads.LinearInstrumentsPage1.Replace("cursor-page-2", string.Empty, StringComparison.Ordinal);
        Routes routes = new Routes()
            .On("GET", "/v5/market/instruments-info", instruments)
            .On("GET", "/v5/market/recent-trade", r =>
            {
                int limit = int.Parse(r.Query("limit")!, System.Globalization.CultureInfo.InvariantCulture);
                return limit < 4
                    ? StubResponse.Json(BybitPayloads.Envelope("""
                        {"category":"linear","list":[
                          {"execId":"t4","symbol":"BTCUSDT","price":"50004","size":"0.1","side":"Buy","time":"1700000004000","isBlockTrade":false}]}
                        """))
                    : StubResponse.Json(RecentTradesPayload());
            });

        await using LoopbackServer server = new(routes.Handle);
        using TestTradingRuntime runtime = new();
        BybitDataClient client = CreateClient(server, runtime);
        RecordingDataSink sink = new();
        client.AttachSink(sink);
        await client.Instruments.LoadAllAsync(CancellationToken.None);

        // Window [t1..t3] with Limit=1 and Start set must ask venue for full page so t4 does not crowd out t1..t3,
        // and must return t1 (oldest inside the Start-anchored window), not t3 or t4.
        await client.RequestAsync(
            Commands.RequestTrades(
                _perp,
                start: UnixNanos.FromMilliseconds(1_700_000_001_000),
                end: UnixNanos.FromMilliseconds(1_700_000_003_000),
                limit: 1),
            CancellationToken.None);

        DataResponse response = await sink.NextResponseAsync();
        TradeTick[] trades = [.. response.Data.Cast<TradeTick>()];

        Assert.Equal("1000", server.RequestsTo("/v5/market/recent-trade")[0].Query("limit"));
        Assert.Single(trades);
        Assert.Equal("t1", trades[0].TradeId.Value);
    }

    [Fact]
    public async Task Unbounded_start_with_end_bound_takes_newest_matching_trades_up_to_limit()
    {
        string instruments = BybitPayloads.LinearInstrumentsPage1.Replace("cursor-page-2", string.Empty, StringComparison.Ordinal);
        Routes routes = new Routes()
            .On("GET", "/v5/market/instruments-info", instruments)
            .On("GET", "/v5/market/recent-trade", RecentTradesPayload());

        await using LoopbackServer server = new(routes.Handle);
        using TestTradingRuntime runtime = new();
        BybitDataClient client = CreateClient(server, runtime);
        RecordingDataSink sink = new();
        client.AttachSink(sink);
        await client.Instruments.LoadAllAsync(CancellationToken.None);

        await client.RequestAsync(
            Commands.RequestTrades(_perp, start: null, end: UnixNanos.FromMilliseconds(1_700_000_003_000), limit: 2),
            CancellationToken.None);

        DataResponse response = await sink.NextResponseAsync();
        TradeTick[] trades = [.. response.Data.Cast<TradeTick>()];

        Assert.Equal(["t2", "t3"], trades.Select(t => t.TradeId.Value).ToArray());
    }
}
