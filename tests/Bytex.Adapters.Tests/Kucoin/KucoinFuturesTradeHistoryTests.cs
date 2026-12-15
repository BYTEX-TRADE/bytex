using Bytex.Adapters.Kucoin;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Adapters;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;

namespace Bytex.Adapters.Tests.Kucoin;

// Why: KucoinFuturesDataClient.FetchTradesAsync previously called TakeLast(request.Limit) even when request.Start was set,
// returning the newest trades in the window instead of the oldest trades anchored at Start.
public sealed class KucoinFuturesTradeHistoryTests
{
    private static readonly MarketKey _perp = MarketKey.Parse("bx-market:v2/KUCOIN/XBTUSDT-PERP");

    private static string FuturesTradesPayload() => KucoinPayloads.Envelope("""
        [{"symbol":"XBTUSDTM","side":"buy","size":4,"price":"84004","tradeId":"t4","ts":1700000004000000000},
         {"symbol":"XBTUSDTM","side":"sell","size":3,"price":"84003","tradeId":"t3","ts":1700000003000000000},
         {"symbol":"XBTUSDTM","side":"buy","size":2,"price":"84002","tradeId":"t2","ts":1700000002000000000},
         {"symbol":"XBTUSDTM","side":"sell","size":1,"price":"84001","tradeId":"t1","ts":1700000001000000000}]
        """);

    [Fact]
    public async Task Trade_limit_takes_oldest_from_start_when_start_is_set_and_newest_when_start_is_null()
    {
        Routes routes = new Routes()
            .On("GET", "/api/v1/contracts/active", KucoinPayloads.FuturesContracts)
            .On("GET", "/api/v1/trade/history", FuturesTradesPayload());

        await using LoopbackServer server = new(routes.Handle);
        using TestTradingRuntime runtime = new();
        KucoinFuturesDataClient client = new(new ClientId("KUCOIN"), new KucoinDataClientConfig
        {
            ProductType = KucoinProductType.Futures,
            BaseUrlHttp = server.HttpBase,
            InstrumentProvider = new InstrumentProviderConfig { LoadAll = true },
        }, runtime.Services);
        RecordingDataSink sink = new();
        client.AttachSink(sink);
        await client.Instruments.LoadAllAsync(CancellationToken.None);

        await client.RequestAsync(
            Commands.RequestTrades(
                _perp,
                start: UnixNanos.FromSeconds(1_700_000_002),
                end: UnixNanos.FromSeconds(1_700_000_004),
                limit: 2),
            CancellationToken.None);

        DataResponse startAnchored = await sink.NextResponseAsync();
        Assert.Equal(["t2", "t3"], startAnchored.Data.Cast<TradeTick>().Select(t => t.TradeId.Value).ToArray());

        await client.RequestAsync(
            Commands.RequestTrades(
                _perp,
                start: null,
                end: UnixNanos.FromSeconds(1_700_000_003),
                limit: 2),
            CancellationToken.None);

        DataResponse endAnchored = await sink.NextResponseAsync();
        Assert.Equal(["t2", "t3"], endAnchored.Data.Cast<TradeTick>().Select(t => t.TradeId.Value).ToArray());
    }
}
