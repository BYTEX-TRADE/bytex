using Bytex.Adapters.Gate;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Adapters;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;

namespace Bytex.Adapters.Tests.Gate;

// Why: GateFuturesDataClient.FetchTradesAsync previously called TakeLast(request.Limit) even when request.Start was set,
// returning the newest trades in the window instead of the oldest trades anchored at Start.
public sealed class GateFuturesTradeHistoryTests
{
    private static readonly MarketKey _perp = MarketKey.Parse("bx-market:v2/GATE/BTC_USDT");

    private const string FuturesTradesPayload = """
        [
          {"id":"t4","create_time_ms":"1700000004.000","size":2,"price":"84004"},
          {"id":"t3","create_time_ms":"1700000003.000","size":-2,"price":"84003"},
          {"id":"t2","create_time_ms":"1700000002.000","size":1,"price":"84002"},
          {"id":"t1","create_time_ms":"1700000001.000","size":-1,"price":"84001"}
        ]
        """;

    [Fact]
    public async Task Trade_limit_takes_oldest_from_start_when_start_is_set_and_newest_when_start_is_null()
    {
        Routes routes = new Routes()
            .On("GET", "/api/v4/futures/usdt/contracts", GatePayloads.FuturesContracts)
            .On("GET", "/api/v4/futures/usdt/trades", FuturesTradesPayload);

        await using LoopbackServer server = new(routes.Handle);
        using TestTradingRuntime runtime = new();
        GateFuturesDataClient client = new(new ClientId("GATE"), new GateDataClientConfig
        {
            ProductType = GateProductType.Futures,
            BaseUrlHttp = server.HttpBase,
            BaseUrlWs = server.WsBase,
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
