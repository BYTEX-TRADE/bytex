using System.Reflection;
using Bytex.Adapters.Binance;
using Bytex.Adapters.Bitget;
using Bytex.Adapters.Bybit;
using Bytex.Adapters.Gate;
using Bytex.Adapters.Hyperliquid;
using Bytex.Adapters.Kraken;
using Bytex.Adapters.Kucoin;
using Bytex.Adapters.Okx;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Adapters;
using Bytex.Core.Model.Identifiers;
using Bytex.Live.Network;

namespace Bytex.Adapters.Tests;

/// <summary>
/// Connecting logs an account state it could not load and carries on. A request that timed out is such a failure,
/// although it arrives as a cancellation; only the caller's own cancellation stops the connect.
/// </summary>
public sealed class AccountStateTimeoutTests
{
    private const string Secret = "Zml4dHVyZS1zZWNyZXQ=";

    public static TheoryData<string> Venues =>
    [
        "Binance", "Bitget", "Bybit", "Gate", "Hyperliquid", "Kraken", "KrakenFutures", "Kucoin", "KucoinFutures", "Okx",
    ];

    [Theory]
    [MemberData(nameof(Venues))]
    public async Task An_account_state_request_that_times_out_does_not_abort_the_connect(string venue)
    {
        using TestTradingRuntime runtime = new();
        ExecutionClientBase client = Client(venue, runtime.Services);
        int asked = 0;
        Attach(client).Reply = _ =>
        {
            asked++;
            throw new TaskCanceledException("synthetic transport timeout");
        };

        await Publish(client)(CancellationToken.None);

        Assert.NotEqual(0, asked);
        client.Dispose();
    }

    [Theory]
    [MemberData(nameof(Venues))]
    public async Task Cancelling_the_connect_still_stops_the_account_state_request(string venue)
    {
        using TestTradingRuntime runtime = new();
        ExecutionClientBase client = Client(venue, runtime.Services);
        using CancellationTokenSource stop = new();
        Attach(client).Reply = _ =>
        {
            stop.Cancel();
            throw new TaskCanceledException("the caller gave up");
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Publish(client)(stop.Token));
        client.Dispose();
    }

    private static Func<CancellationToken, Task> Publish(ExecutionClientBase client) =>
        OfflineVenue.Delegate<Func<CancellationToken, Task>>(client, "PublishAccountStateAsync");

    private static OfflineVenue Attach(ExecutionClientBase client)
    {
        HttpClientWrapper wrapper = OfflineVenue.Read<HttpClientWrapper>(OfflineVenue.Read<object>(client, "_http"), "_http");

        // One attempt, so the test does not wait out the backoff between attempts.
        typeof(HttpClientWrapper).GetField("_retry", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(wrapper, RetryPolicy.None);
        return OfflineVenue.Attach(wrapper);
    }

    private static ExecutionClientBase Client(string venue, TradingRuntimeServices services)
    {
        ClientId id = new("SIM");
        return venue switch
        {
            "Binance" => new BinanceExecutionClient(id, new BinanceExecutionClientConfig
            {
                AccountType = BinanceAccountType.UsdMFutures, ApiKey = "fixture", ApiSecret = Secret, BaseUrlHttp = OfflineVenue.Origin,
            }, services),
            "Bitget" => new BitgetExecutionClient(id, new BitgetExecutionClientConfig
            {
                ProductType = BitgetProductType.UsdtFutures, ApiKey = "fixture", ApiSecret = Secret, ApiPassphrase = "fixture",
                BaseUrlHttp = OfflineVenue.Origin,
            }, services),
            "Bybit" => new BybitExecutionClient(id, new BybitExecutionClientConfig
            {
                ProductType = BybitProductType.Linear, ApiKey = "fixture", ApiSecret = Secret, BaseUrlHttp = OfflineVenue.Origin,
            }, services),
            "Gate" => new GateExecutionClient(id, new GateExecutionClientConfig
            {
                ProductType = GateProductType.Spot, ApiKey = "fixture", ApiSecret = Secret, BaseUrlHttp = OfflineVenue.Origin,
            }, services),
            "Hyperliquid" => new HyperliquidExecutionClient(id, new HyperliquidExecutionClientConfig
            {
                PrivateKey = "0x1111111111111111111111111111111111111111111111111111111111111112",
                BaseUrlHttp = OfflineVenue.Origin,
            }, services),
            "Kraken" => new KrakenExecutionClient(id, new KrakenExecutionClientConfig
            {
                ProductType = KrakenProductType.Spot, ApiKey = "fixture", ApiSecret = Secret, BaseUrlHttp = OfflineVenue.Origin,
            }, services),
            "KrakenFutures" => new KrakenFuturesExecutionClient(id, new KrakenExecutionClientConfig
            {
                ProductType = KrakenProductType.Futures, ApiKey = "fixture", ApiSecret = Secret, BaseUrlHttp = OfflineVenue.Origin,
            }, services),
            "Kucoin" => new KucoinExecutionClient(id, new KucoinExecutionClientConfig
            {
                ProductType = KucoinProductType.Spot, ApiKey = "fixture", ApiSecret = Secret, ApiPassphrase = "fixture",
                BaseUrlHttp = OfflineVenue.Origin,
            }, services),
            "KucoinFutures" => new KucoinFuturesExecutionClient(id, new KucoinExecutionClientConfig
            {
                ProductType = KucoinProductType.Futures, ApiKey = "fixture", ApiSecret = Secret, ApiPassphrase = "fixture",
                BaseUrlHttp = OfflineVenue.Origin,
            }, services),
            "Okx" => new OkxExecutionClient(id, new OkxExecutionClientConfig
            {
                InstrumentType = OkxInstrumentType.Swap, ApiKey = "fixture", ApiSecret = Secret, ApiPassphrase = "fixture",
                BaseUrlHttp = OfflineVenue.Origin,
            }, services),
            _ => throw new ArgumentOutOfRangeException(nameof(venue), venue, null),
        };
    }
}
