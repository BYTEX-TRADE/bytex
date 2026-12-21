using Bytex.Adapters.Binance;
using Bytex.Adapters.Gate;
using Bytex.Adapters.Kucoin;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Live.Network;

namespace Bytex.Adapters.Tests;

public sealed class SignedRequestRecoveryTests
{
    [Fact]
    public async Task Binance_refusal_invalidates_time_without_mutating_the_query()
    {
        int calls = 0;
        await using LoopbackServer server = new(r => r.Path == "/api/v3/time"
            ? StubResponse.Json("""{"serverTime":1700000000000}""")
            : ++calls == 1 ? StubResponse.Error(400, """{"code":-1021}""") : StubResponse.Json("{}"));
        using BinanceHttp http = new(new BinanceDataClientConfig { BaseUrlHttp = server.HttpBase, ApiKey = "fixture", ApiSecret = "fixture" });
        await http.MeasureClockAsync(CancellationToken.None);
        Dictionary<string, string> query = new() { ["symbol"] = "BTCUSDT" };
        await Assert.ThrowsAsync<VenueHttpException>(() => http.GetSignedAsync("/api/v3/account", query));
        Assert.Equal("symbol", Assert.Single(query).Key);
        using var response = await http.GetSignedAsync("/api/v3/account", query);
        Assert.Equal(2, server.RequestsTo("/api/v3/time").Count);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Gate_refusal_invalidates_the_measured_offset()
    {
        int calls = 0;
        await using LoopbackServer server = new(r => r.Path == "/api/v4/spot/time"
            ? StubResponse.Json("""{"server_time":1700000000000}""")
            : ++calls == 1 ? StubResponse.Error(400, """{"label":"REQUEST_EXPIRED"}""") : StubResponse.Json("[]"));
        using GateHttp http = new(new GateDataClientConfig { BaseUrlHttp = server.HttpBase, ApiKey = "fixture", ApiSecret = "fixture" });
        await http.MeasureClockAsync(CancellationToken.None);
        await Assert.ThrowsAsync<GateApiException>(() => http.GetSignedAsync("/spot/accounts"));
        await http.GetSignedAsync("/spot/accounts");
        Assert.Equal(2, server.RequestsTo("/api/v4/spot/time").Count);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task A_refused_Kucoin_fallback_is_not_saved()
    {
        int calls = 0;
        await using LoopbackServer server = new(r => StubResponse.Json(++calls == 1
            ? KucoinPayloads.Error("500000", "unavailable")
            : r.Header("KC-API-KEY-VERSION") == "3" ? KucoinPayloads.Accounts : KucoinPayloads.Error("400004", "wrong version")));
        using KucoinHttp http = new(new KucoinDataClientConfig
        {
            BaseUrlHttp = server.HttpBase, ApiKey = "fixture", ApiSecret = "fixture", ApiPassphrase = "fixture",
        }, requireCredentials: true);
        await Assert.ThrowsAsync<KucoinApiException>(() => http.GetSignedAsync("/api/v1/accounts"));
        Assert.Equal("3", http.KeyVersion);
        await http.GetSignedAsync("/api/v1/accounts");
        Assert.Equal(new[] { "3", "2", "3" }, server.Requests.Select(r => r.Header("KC-API-KEY-VERSION")));
    }
}
