using Bytex.Adapters.Kraken;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Adapters;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;

namespace Bytex.Adapters.Tests.Kraken;

// Why: KrakenDataClient.TradesAsync previously called TakeLast(request.Limit) even when request.Start was set,
// returning the newest trades in the window instead of the oldest trades anchored at Start.
public sealed class KrakenTradeHistoryTests
{
    private static readonly MarketKey _btc = MarketKey.Parse("bx-market:v2/KRAKEN/BTC-USD");

    private static string TradesPayload() => KrakenPayloads.Envelope("""
        {
          "BTC/USD":[
            ["83930.00000","0.01",1700000001.0,"s","l","",1],
            ["83931.00000","0.01",1700000002.0,"b","m","",2],
            ["83932.00000","0.01",1700000003.0,"b","m","",3],
            ["83933.00000","0.01",1700000004.0,"s","l","",4]
          ],
          "last":"1700000004000000000"
        }
        """);

    [Fact]
    public async Task Trade_limit_takes_oldest_from_start_when_start_is_set_and_newest_when_start_is_null()
    {
        Routes routes = new Routes()
            .On("GET", "/0/public/AssetPairs", KrakenPayloads.AssetPairs)
            .On("GET", "/0/public/Trades", TradesPayload());

        await using LoopbackServer server = new(routes.Handle);
        using TestTradingRuntime runtime = new();
        KrakenDataClient client = new(new ClientId("KRAKEN"), new KrakenDataClientConfig
        {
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
                start: UnixNanos.FromSeconds(1_700_000_002),
                end: UnixNanos.FromSeconds(1_700_000_004),
                limit: 2),
            CancellationToken.None);

        DataResponse startAnchored = await sink.NextResponseAsync();
        Assert.Equal(["2", "3"], startAnchored.Data.Cast<TradeTick>().Select(t => t.TradeId.Value).ToArray());

        await client.RequestAsync(
            Commands.RequestTrades(
                _btc,
                start: null,
                end: UnixNanos.FromSeconds(1_700_000_003),
                limit: 2),
            CancellationToken.None);

        DataResponse endAnchored = await sink.NextResponseAsync();
        Assert.Equal(["2", "3"], endAnchored.Data.Cast<TradeTick>().Select(t => t.TradeId.Value).ToArray());
    }
}
