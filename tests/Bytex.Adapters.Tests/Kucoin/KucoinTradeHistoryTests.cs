using Bytex.Adapters.Kucoin;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Adapters;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;

namespace Bytex.Adapters.Tests.Kucoin;

// Why: KucoinDataClient.FetchTradesAsync previously ignored Start/End completely and always called TakeLast even when
// Start was set, returning out-of-window trades and the newest end of a Start-anchored window.
public sealed class KucoinTradeHistoryTests
{
    private static readonly MarketKey _btc = MarketKey.Parse("bx-market:v2/KUCOIN/BTC-USDT");

    private static string HistoriesPayload() => KucoinPayloads.Envelope("""
        [{"sequence":"1","price":"67001","size":"0.01","side":"buy","time":1700000001000000000},
         {"sequence":"2","price":"67002","size":"0.01","side":"sell","time":1700000002000000000},
         {"sequence":"3","price":"67003","size":"0.01","side":"buy","time":1700000003000000000},
         {"sequence":"4","price":"67004","size":"0.01","side":"sell","time":1700000004000000000}]
        """);

    [Fact]
    public async Task Windowed_trade_request_filters_bounds_and_anchors_limit_on_start()
    {
        Routes routes = new Routes()
            .On("GET", "/api/v2/symbols", KucoinPayloads.Symbols)
            .On("GET", "/api/v1/market/histories", HistoriesPayload());

        await using LoopbackServer server = new(routes.Handle);
        using TestTradingRuntime runtime = new();
        KucoinDataClient client = new(new ClientId("KUCOIN"), new KucoinDataClientConfig
        {
            BaseUrlHttp = server.HttpBase,
            InstrumentProvider = new InstrumentProviderConfig { LoadAll = true },
        }, runtime.Services);
        RecordingDataSink sink = new();
        client.AttachSink(sink);
        await client.Instruments.LoadAllAsync(CancellationToken.None);

        await client.RequestAsync(
            Commands.RequestTrades(
                _btc,
                start: UnixNanos.FromSeconds(1_700_000_002),
                end: UnixNanos.FromSeconds(1_700_000_003),
                limit: 1),
            CancellationToken.None);

        DataResponse response = await sink.NextResponseAsync();
        TradeTick[] trades = [.. response.Data.Cast<TradeTick>()];

        Assert.Single(trades);
        Assert.Equal("2", trades[0].TradeId.Value);

        // Without Start, Limit takes the newest matching trades within End.
        await client.RequestAsync(
            Commands.RequestTrades(
                _btc,
                start: null,
                end: UnixNanos.FromSeconds(1_700_000_003),
                limit: 2),
            CancellationToken.None);

        DataResponse tailResponse = await sink.NextResponseAsync();
        TradeTick[] tailTrades = [.. tailResponse.Data.Cast<TradeTick>()];
        Assert.Equal(["2", "3"], tailTrades.Select(t => t.TradeId.Value).ToArray());
    }
}
