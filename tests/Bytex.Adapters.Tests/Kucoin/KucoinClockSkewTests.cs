using Bytex.Adapters.Kucoin;
using Bytex.Adapters.Tests.Support;

namespace Bytex.Adapters.Tests.Kucoin;

// Why: KucoinHttp measures its VenueClock once on connect and refreshes every 30 minutes. If KuCoin rejects a signed
// request with 400002 (Invalid KC-API-TIMESTAMP), KucoinHttp must mark the clock stale so the next signed request
// re-measures /api/v1/timestamp instead of continuing to fail for up to 30 minutes.
public sealed class KucoinClockSkewTests
{
    [Fact]
    public async Task Timestamp_refusal_400002_marks_venue_clock_stale_for_the_next_signed_request()
    {
        int timeCalls = 0;
        int accountCalls = 0;
        Routes routes = new Routes()
            .On("GET", KucoinVenue.TimePath, _ =>
            {
                timeCalls++;
                long serverMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                return StubResponse.Json($"{{\"code\":\"200000\",\"data\":{serverMs}}}");
            })
            .On("GET", "/api/v1/accounts", _ =>
            {
                accountCalls++;
                return accountCalls == 1
                    ? StubResponse.Error(400, "{\"code\":\"400002\",\"msg\":\"Invalid KC-API-TIMESTAMP.\"}")
                    : StubResponse.Json("{\"code\":\"200000\",\"data\":[]}");
            });

        await using LoopbackServer server = new(routes.Handle);
        KucoinHttp http = new(new KucoinExecutionClientConfig
        {
            BaseUrlHttp = server.HttpBase,
            ApiKey = "k",
            ApiSecret = "s",
            ApiPassphrase = "p",
        });

        await http.MeasureClockAsync(CancellationToken.None);
        Assert.Equal(1, timeCalls);

        KucoinApiException err = await Assert.ThrowsAsync<KucoinApiException>(() => http.GetSignedAsync("/api/v1/accounts"));
        Assert.Equal("400002", err.Code);

        await http.GetSignedAsync("/api/v1/accounts");
        Assert.Equal(2, timeCalls);
    }
}
