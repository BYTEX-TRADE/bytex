using Bytex.Adapters.Gate;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Adapters;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;

namespace Bytex.Adapters.Tests.Gate;

// Why: GateDataClient.FetchTradesAsync previously called TakeLast(request.Limit) even when request.Start was set,
// returning the newest trades in the window instead of the oldest trades anchored at Start.
public sealed class GateSpotTradeHistoryTests
{
    private static readonly MarketKey _btc = MarketKey.Parse("bx-market:v2/GATE/BTC_USDT");

    private const string SpotTradesPayload = """
        [
          {"id":"t4","create_time_ms":"1700000004000","side":"buy","amount":"0.01","price":"84004"},
          {"id":"t3","create_time_ms":"1700000003000","side":"sell","amount":"0.01","price":"84003"},
          {"id":"t2","create_time_ms":"1700000002000","side":"buy","amount":"0.01","price":"84002"},
          {"id":"t1","create_time_ms":"1700000001000","side":"sell","amount":"0.01","price":"84001"}
        ]
        """;

    [Fact]
    public async Task Trade_limit_takes_oldest_from_start_when_start_is_set_and_newest_when_start_is_null()
    {
        Routes routes = new Routes()
            .On("GET", "/api/v4/spot/currency_pairs", GatePayloads.CurrencyPairs)
            .On("GET", "/api/v4/spot/trades", SpotTradesPayload);

        await using LoopbackServer server = new(routes.Handle);
        using TestTradingRuntime runtime = new();
        GateDataClient client = new(new ClientId("GATE"), new GateDataClientConfig
        {
            ProductType = GateProductType.Spot,
            BaseUrlHttp = server.HttpBase,
            BaseUrlWs = server.WsBase,
            InstrumentProvider = new InstrumentProviderConfig { LoadAll = true },
        }, runtime.Services);
        RecordingDataSink sink = new();
        client.AttachSink(sink);
        await client.Instruments.LoadAllAsync(CancellationToken.None);

        await client.RequestAsync(
            Commands.RequestTrades(
                _btc,
                start: UnixNanos.FromMilliseconds(1_700_000_002_000),
                end: UnixNanos.FromMilliseconds(1_700_000_004_000),
                limit: 2),
            CancellationToken.None);

        DataResponse startAnchored = await sink.NextResponseAsync();
        Assert.Equal(["t2", "t3"], startAnchored.Data.Cast<TradeTick>().Select(t => t.TradeId.Value).ToArray());

        await client.RequestAsync(
            Commands.RequestTrades(
                _btc,
                start: null,
                end: UnixNanos.FromMilliseconds(1_700_000_003_000),
                limit: 2),
            CancellationToken.None);

        DataResponse endAnchored = await sink.NextResponseAsync();
        Assert.Equal(["t2", "t3"], endAnchored.Data.Cast<TradeTick>().Select(t => t.TradeId.Value).ToArray());
    }
}
