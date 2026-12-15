using System.Text.Json;
using Bytex.Adapters.Hyperliquid;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Adapters;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;

namespace Bytex.Adapters.Tests.Hyperliquid;

// Why: HyperliquidDataClient.FetchFundingAsync previously called TakeLast(limit) even when request.Start was set,
// returning the newest settlements at the end of the window instead of the oldest ones anchored at Start.
public sealed class HyperliquidFundingWindowTests
{
    private static readonly MarketKey _btc = MarketKey.Parse("bx-market:v2/HYPERLIQUID/BTC");

    private static string FundingResponse() => """
        [
          {"coin":"BTC","fundingRate":"0.0001","premium":"0.0001","time":1700000000000},
          {"coin":"BTC","fundingRate":"0.0002","premium":"0.0002","time":1700003600000},
          {"coin":"BTC","fundingRate":"0.0003","premium":"0.0003","time":1700007200000},
          {"coin":"BTC","fundingRate":"0.0004","premium":"0.0004","time":1700010800000}
        ]
        """;

    [Fact]
    public async Task Funding_limit_takes_oldest_from_start_when_start_is_set_and_newest_when_start_is_null()
    {
        Routes routes = new Routes().On("POST", "/info", req =>
        {
            using JsonDocument doc = JsonDocument.Parse(req.Body);
            string type = doc.RootElement.GetProperty("type").GetString() ?? string.Empty;
            return type switch
            {
                "meta" => StubResponse.Json(HyperliquidPayloads.Meta),
                "fundingHistory" => StubResponse.Json(FundingResponse()),
                _ => StubResponse.Json("[]"),
            };
        });

        await using LoopbackServer server = new(routes.Handle);
        using TestTradingRuntime runtime = new();
        HyperliquidDataClient client = new(new ClientId("HYPERLIQUID"), new HyperliquidDataClientConfig
        {
            BaseUrlHttp = server.HttpBase,
            BaseUrlWs = server.WsBase,
            InstrumentProvider = new InstrumentProviderConfig { LoadAll = true },
        }, runtime.Services);
        RecordingDataSink sink = new();
        client.AttachSink(sink);
        await client.Instruments.LoadAllAsync(CancellationToken.None);

        // Start + Limit=2 must return the 2 oldest settlements (0.0001, 0.0002).
        await client.RequestAsync(
            new RequestFundingRates(
                _btc,
                UnixNanos.FromMilliseconds(1_700_000_000_000),
                UnixNanos.FromMilliseconds(1_700_010_800_000),
                2,
                null,
                Guid.NewGuid(),
                TestTradingRuntime.Now),
            CancellationToken.None);

        DataResponse startAnchored = await sink.NextResponseAsync();
        Assert.Equal([0.0001m, 0.0002m], startAnchored.Data.Cast<FundingRateUpdate>().Select(r => r.Rate).ToArray());

        // Start == null + Limit=2 must return the 2 newest settlements (0.0003, 0.0004).
        await client.RequestAsync(
            new RequestFundingRates(
                _btc,
                null,
                UnixNanos.FromMilliseconds(1_700_010_800_000),
                2,
                null,
                Guid.NewGuid(),
                TestTradingRuntime.Now),
            CancellationToken.None);

        DataResponse endAnchored = await sink.NextResponseAsync();
        Assert.Equal([0.0003m, 0.0004m], endAnchored.Data.Cast<FundingRateUpdate>().Select(r => r.Rate).ToArray());
    }
}
