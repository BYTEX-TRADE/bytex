using System.Globalization;
using Bytex.Adapters.Bitget;
using Bytex.Adapters.Gate;
using Bytex.Adapters.Kucoin;
using Bytex.Adapters.Tests.Support;

namespace Bytex.Adapters.Tests;

// A venue refuses a request whose timestamp is too old when it arrives: KuCoin after five seconds. The rate limiter
// holds a burst back for longer than that, so the timestamp has to be taken when the request leaves the queue, and
// again for every retry.
public sealed class SignedTimestampAtDispatchTests
{
    private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    [Fact]
    public async Task KuCoin_requests_queued_behind_the_limiter_are_still_inside_the_venue_window()
    {
        await using LoopbackServer server = new(request =>
        {
            if (request.Path == KucoinVenue.TimePath)
            {
                return StubResponse.Json($$"""{"code":"200000","data":{{Now()}}}""");
            }

            long age = Now() - long.Parse(request.Header("KC-API-TIMESTAMP")!, CultureInfo.InvariantCulture);
            return age > 5_000
                ? StubResponse.Error(400, """{"code":"400002","msg":"Invalid KC-API-TIMESTAMP"}""")
                : StubResponse.Json("""{"code":"200000","data":{}}""");
        });
        using KucoinHttp http = new(new KucoinDataClientConfig
        {
            ApiKey = "fixture", ApiSecret = "fixture", ApiPassphrase = "fixture", ApiKeyVersion = "3", BaseUrlHttp = server.HttpBase,
        });

        // Two full windows of requests ahead of the last one: it leaves about six seconds after it was asked for.
        await Task.WhenAll(Enumerable.Range(0, (2 * KucoinVenue.RequestsPerWindow) + 1)
            .Select(i => http.PostSignedAsync("/api/v1/hf/orders", new { clientOid = i.ToString(CultureInfo.InvariantCulture) })));
    }

    [Fact]
    public async Task Gate_requests_queued_behind_the_limiter_carry_the_time_they_left()
    {
        List<long> ages = [];
        await using LoopbackServer server = new(request =>
        {
            if (request.Path == GateVenue.ApiPrefix + GateVenue.TimePath)
            {
                return StubResponse.Json($$"""{"server_time":{{Now()}}}""");
            }

            lock (ages)
            {
                ages.Add(Now() - (long.Parse(request.Header("Timestamp")!, CultureInfo.InvariantCulture) * 1_000));
            }

            return StubResponse.Json("{}");
        });
        using GateHttp http = new(new GateDataClientConfig { ApiKey = "fixture", ApiSecret = "fixture", BaseUrlHttp = server.HttpBase });

        await Task.WhenAll(Enumerable.Range(0, GateVenue.RequestsPerWindow + 1)
            .Select(_ => http.GetSignedAsync("/spot/accounts")));

        // The stamp is in whole seconds, so up to one second of age is rounding; a queued stamp is a window old.
        Assert.True(ages.Max() < 5_000, $"oldest timestamp was {ages.Max()} ms old");
    }

    [Fact]
    public async Task Bitget_requests_queued_behind_the_limiter_carry_the_time_they_left()
    {
        List<long> ages = [];
        await using LoopbackServer server = new(request =>
        {
            if (request.Path == BitgetVenue.TimePath)
            {
                return StubResponse.Json($$$"""{"code":"00000","data":{"serverTime":"{{{Now()}}}"}}""");
            }

            lock (ages)
            {
                ages.Add(Now() - long.Parse(request.Header(BitgetVenue.TimestampHeader)!, CultureInfo.InvariantCulture));
            }

            return StubResponse.Json("""{"code":"00000","data":{}}""");
        });
        using BitgetHttp http = new(new BitgetDataClientConfig
        {
            ApiKey = "fixture", ApiSecret = "fixture", ApiPassphrase = "fixture", BaseUrlHttp = server.HttpBase,
        });

        await Task.WhenAll(Enumerable.Range(0, (3 * BitgetVenue.RequestsPerWindow) + 1)
            .Select(_ => http.GetSignedAsync("/api/v2/spot/account/assets")));

        Assert.True(ages.Max() < 2_000, $"oldest timestamp was {ages.Max()} ms old");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task KuCoin_retry_is_signed_again_except_for_a_post(bool post)
    {
        List<(string Timestamp, string Signature)> attempts = [];
        await using LoopbackServer server = new(request =>
        {
            if (request.Path == KucoinVenue.TimePath)
            {
                return StubResponse.Json($$"""{"code":"200000","data":{{Now()}}}""");
            }

            lock (attempts)
            {
                attempts.Add((request.Header("KC-API-TIMESTAMP")!, request.Header("KC-API-SIGN")!));
                return attempts.Count == 1
                    ? StubResponse.Error(503, "{}")
                    : StubResponse.Json("""{"code":"200000","data":{}}""");
            }
        });
        using KucoinHttp http = new(new KucoinDataClientConfig
        {
            ApiKey = "fixture", ApiSecret = "fixture", ApiPassphrase = "fixture", ApiKeyVersion = "3", BaseUrlHttp = server.HttpBase,
        });

        await (post ? http.PostSignedAsync("/api/v1/hf/orders", new { clientOid = "1" }) : http.GetSignedAsync("/api/v1/accounts"));

        Assert.Equal(2, attempts.Count);

        // A replayed placement the venue would accept could place the order twice, so it goes out as first signed.
        Assert.Equal(post, attempts[0] == attempts[1]);
    }
}
