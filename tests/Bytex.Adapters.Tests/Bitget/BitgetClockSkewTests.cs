using Bytex.Adapters.Bitget;
using Bytex.Adapters.Tests.Support;

namespace Bytex.Adapters.Tests.Bitget;

// Why: BitgetHttp measures its VenueClock once on connect and refreshes every 30 minutes. If the host clock drifts
// or the initial measurement goes stale and Bitget rejects a signed request with 40005/40008 (timestamp skew),
// BitgetHttp must mark the clock stale so the next signed request re-syncs against /api/v2/public/time.
public sealed class BitgetClockSkewTests
{
    private const string AssetsPath = "/api/v2/spot/account/assets";

    [Theory]
    [InlineData("40005")]
    [InlineData("40008")]
    public async Task Timestamp_refusal_marks_venue_clock_stale_for_the_next_signed_request(string skewCode)
    {
        int timeCalls = 0;
        int accountCalls = 0;
        Routes routes = new Routes()
            .On("GET", BitgetVenue.TimePath, _ =>
            {
                timeCalls++;
                long serverMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                return StubResponse.Json($"{{\"code\":\"00000\",\"msg\":\"success\",\"data\":{{\"serverTime\":\"{serverMs}\"}}}}");
            })
            .On("GET", AssetsPath, _ =>
            {
                accountCalls++;
                return accountCalls == 1
                    ? StubResponse.Error(400, $"{{\"code\":\"{skewCode}\",\"msg\":\"Request timestamp expired\"}}")
                    : StubResponse.Json("{\"code\":\"00000\",\"msg\":\"success\",\"data\":[]}");
            });

        await using LoopbackServer server = new(routes.Handle);
        BitgetHttp http = new(new BitgetExecutionClientConfig
        {
            BaseUrlHttp = server.HttpBase,
            ApiKey = "k",
            ApiSecret = "s",
            ApiPassphrase = "p",
        });

        await http.MeasureClockAsync(CancellationToken.None);
        Assert.Equal(1, timeCalls);

        BitgetApiException err = await Assert.ThrowsAsync<BitgetApiException>(() => http.GetSignedAsync(AssetsPath));
        Assert.Equal(skewCode, err.Code);

        await http.GetSignedAsync(AssetsPath);
        Assert.Equal(2, timeCalls);
    }
}
