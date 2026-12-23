using Bytex.Adapters.Binance;
using Bytex.Adapters.Bitget;
using Bytex.Adapters.Bybit;
using Bytex.Adapters.Kucoin;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Adapters;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Live.Network;

namespace Bytex.Adapters.Tests;

/// <summary>
/// A cancel whose request times out has still failed: the order was marked PendingCancel, and the engine drops every
/// further cancel while it stays there, so the client has to answer with OrderCancelRejected as for any other
/// transport error. The coordinator calls the client with CancellationToken.None, so the cancellation of an HTTP
/// timeout is never the caller's.
/// </summary>
public sealed class CancelTimeoutTests
{
    private static readonly StrategyId _strategy = new("Probe-001");

    public static TheoryData<string> Venues => ["binance", "bitget", "bybit", "kucoin", "kucoin-futures"];

    [Theory]
    [MemberData(nameof(Venues))]
    public async Task A_cancel_that_times_out_is_rejected_rather_than_left_pending(string venue)
    {
        using TestTradingRuntime runtime = new();
        RecordingExecutionSink sink = new();
        (ExecutionClientBase client, object http, string time, MarketKey key) = Create(venue, runtime);
        using (client as IDisposable)
        {
            client.AttachSink(sink);
            HttpClientWrapper wrapper = OfflineVenue.Read<HttpClientWrapper>(http, "_http");
            OfflineVenue offline = OfflineVenue.Attach(wrapper);
            // The last attempt timing out, so no backoff runs here.
            typeof(HttpClientWrapper).GetField("_retry", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .SetValue(wrapper, RetryPolicy.None);
            offline.Respond = (request, _) => request.RequestUri!.AbsolutePath.EndsWith(time.Split('|')[0], StringComparison.Ordinal)
                ? time.Split('|')[1]
                : throw new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout.", new TimeoutException());

            CancelOrder cancel = new(runtime.Services.ModuleHostId, _strategy, key, new ClientOrderId("O-1"), null, null,
                Guid.NewGuid(), TestTradingRuntime.Now);
            Exception? thrown = await Record.ExceptionAsync(() => client.CancelOrderAsync(cancel, CancellationToken.None));

            Assert.Collection(
                sink.AllOrderEvents,
                e => Assert.IsType<OrderPendingCancel>(e),
                e => Assert.IsType<OrderCancelRejected>(e));
            Assert.Null(thrown);
        }
    }

    private static (ExecutionClientBase Client, object Http, string Time, MarketKey Key) Create(string venue, TestTradingRuntime runtime)
    {
        string now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
        switch (venue)
        {
            case "binance":
                {
                    BinanceExecutionClient client = new(new ClientId("SIM"), new BinanceExecutionClientConfig
                    {
                        AccountType = BinanceAccountType.Spot, ApiKey = "fixture", ApiSecret = "fixture", BaseUrlHttp = OfflineVenue.Origin,
                    }, runtime.Services);
                    return (client, OfflineVenue.Read<BinanceHttp>(client, "_http"), "/time|{\"serverTime\":" + now + "}",
                        MarketKey.Parse("bx-market:v2/BINANCE/BTCUSDT"));
                }

            case "bitget":
                {
                    BitgetExecutionClient client = new(new ClientId("SIM"), new BitgetExecutionClientConfig
                    {
                        ProductType = BitgetProductType.Spot, ApiKey = "fixture", ApiSecret = "fixture", ApiPassphrase = "fixture",
                        BaseUrlHttp = OfflineVenue.Origin,
                    }, runtime.Services);
                    return (client, OfflineVenue.Read<BitgetHttp>(client, "_http"),
                        BitgetVenue.TimePath + "|" + BitgetPayloads.Envelope("{\"serverTime\":\"" + now + "\"}"),
                        MarketKey.Parse("bx-market:v2/BITGET/BTCUSDT"));
                }

            case "bybit":
                {
                    BybitExecutionClient client = new(new ClientId("SIM"), new BybitExecutionClientConfig
                    {
                        ProductType = BybitProductType.Linear, ApiKey = "fixture", ApiSecret = "fixture", BaseUrlHttp = OfflineVenue.Origin,
                    }, runtime.Services);
                    return (client, OfflineVenue.Read<BybitHttp>(client, "_http"),
                        BybitVenue.TimePath + "|" + BybitPayloads.Envelope("{\"timeNano\":\"" + now + "000000\"}"),
                        MarketKey.Parse("bx-market:v2/BYBIT/BTCUSDT-PERP"));
                }

            default:
                {
                    bool futures = venue == "kucoin-futures";
                    KucoinExecutionClientConfig config = new()
                    {
                        ProductType = futures ? KucoinProductType.Futures : KucoinProductType.Spot,
                        ApiKey = "fixture", ApiSecret = "fixture", ApiPassphrase = "fixture", ApiKeyVersion = "3",
                        BaseUrlHttp = OfflineVenue.Origin,
                    };
                    ExecutionClientBase client = futures
                        ? new KucoinFuturesExecutionClient(new ClientId("SIM"), config, runtime.Services)
                        : new KucoinExecutionClient(new ClientId("SIM"), config, runtime.Services);
                    return (client, OfflineVenue.Read<KucoinHttp>(client, "_http"),
                        KucoinVenue.TimePath + "|" + KucoinPayloads.Envelope(now),
                        MarketKey.Parse(futures ? "bx-market:v2/KUCOIN/XBTUSDTM-PERP" : "bx-market:v2/KUCOIN/BTC-USDT"));
                }
        }
    }
}
