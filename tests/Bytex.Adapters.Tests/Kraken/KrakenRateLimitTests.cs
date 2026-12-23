using System.Text.Json;
using Bytex.Adapters.Kraken;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;

namespace Bytex.Adapters.Tests.Kraken;

// Why: Kraken spot answers a rate refusal with HTTP 200 and "EAPI:Rate limit exceeded" in its error array, so no
// transport sees a 429 and nothing waits for one. The refusal means the request did not happen rather than that it
// failed, which is why it is repeated - and the wait is injectable so the decision is tested without a sleep.
public sealed class KrakenRateLimitTests
{
    private const string TimePath = "/0/public/Time";

    private const string TimeBody = """{"error":[],"result":{"unixtime":1766000000,"rfc1123":"Thu, 18 Dec 2026 00:00:00 +0000"}}""";

    [Fact]
    public async Task A_rate_refusal_is_waited_out_and_the_request_repeated()
    {
        int attempts = 0;
        await using LoopbackServer server = new(new Routes()
            .On("GET", TimePath, _ =>
            {
                attempts++;
                return attempts == 1
                    ? StubResponse.Json(KrakenPayloads.Error(KrakenVenue.ErrorRateLimit))
                    : StubResponse.Json(TimeBody);
            })
            .Handle);

        using KrakenHttp http = new(
            new KrakenDataClientConfig { BaseUrlHttp = server.HttpBase },
            logger: null,
            rateLimitBackoff: TimeSpan.Zero);

        JsonElement result = await http.GetPublicAsync(TimePath);

        Assert.Equal(2, attempts);
        Assert.Equal(1766000000, result.GetProperty("unixtime").GetInt64());
    }

    [Fact]
    public async Task A_refusal_that_is_not_about_rate_is_reported_rather_than_repeated()
    {
        int attempts = 0;
        await using LoopbackServer server = new(new Routes()
            .On("GET", TimePath, _ =>
            {
                attempts++;
                return StubResponse.Json(KrakenPayloads.Error("EQuery:Unknown asset pair"));
            })
            .Handle);

        using KrakenHttp http = new(
            new KrakenDataClientConfig { BaseUrlHttp = server.HttpBase },
            logger: null,
            rateLimitBackoff: TimeSpan.Zero);

        KrakenApiException error = await Assert.ThrowsAsync<KrakenApiException>(() => http.GetPublicAsync(TimePath));

        Assert.Equal("EQuery:Unknown asset pair", error.Code);
        Assert.Equal(1, attempts);
    }
}
