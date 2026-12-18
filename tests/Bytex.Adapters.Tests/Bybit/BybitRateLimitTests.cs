using Bytex.Adapters.Bybit;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model.Instruments;

namespace Bytex.Adapters.Tests.Bybit;

// Why: run with BYTEX_LIVE_VENUE_TESTS=1, the bybit-linear history check failed with
// "Bybit error 10006: Too many visits. Exceeded the API Rate Limit." This venue says "slow down" with a retCode in a
// 200 body, which the transport never reads as a rate limit, so one refused page threw away the whole read. OKX's
// equivalent (50011) is already waited out and repeated; these pin the same behaviour for Bybit's reads.
public sealed class BybitRateLimitTests
{
    private const string InstrumentsPath = "/v5/market/instruments-info";

    private static string TooManyVisits() => BybitPayloads.Error(BybitVenue.TooManyVisitsCode, "Too many visits. Exceeded the API Rate Limit.");

    private static BybitHttp Http(LoopbackServer server) => new(new BybitDataClientConfig { ProductType = BybitProductType.Spot, BaseUrlHttp = server.HttpBase });

    [Fact]
    public async Task A_read_refused_for_rate_is_waited_out_and_repeated()
    {
        int attempts = 0;
        await using LoopbackServer server = new(new Routes()
            .On("GET", InstrumentsPath, _ => Interlocked.Increment(ref attempts) == 1
                ? StubResponse.Json(TooManyVisits())
                : StubResponse.Json(BybitPayloads.SpotInstruments))
            .Handle);
        using BybitHttp http = Http(server);
        BybitInstrumentProvider provider = new(http, BybitProductType.Spot);

        await provider.LoadAllAsync(CancellationToken.None);

        Assert.Equal(2, attempts);
        Assert.IsType<CurrencyPair>(Assert.Single(provider.GetAll()));
    }

    [Fact]
    public async Task A_venue_that_keeps_refusing_is_given_up_on_after_the_last_attempt()
    {
        int attempts = 0;
        await using LoopbackServer server = new(new Routes()
            .On("GET", InstrumentsPath, _ =>
            {
                Interlocked.Increment(ref attempts);
                return StubResponse.Json(TooManyVisits());
            })
            .Handle);
        using BybitHttp http = Http(server);

        BybitApiException e = await Assert.ThrowsAsync<BybitApiException>(() => http.GetPublicAsync(InstrumentsPath));

        Assert.Equal(BybitVenue.TooManyVisitsCode, e.Code);
        Assert.Equal(BybitVenue.TooManyVisitsAttempts, attempts);
    }

    [Fact]
    public async Task Any_other_venue_error_is_thrown_at_once()
    {
        int attempts = 0;
        await using LoopbackServer server = new(new Routes()
            .On("GET", InstrumentsPath, _ =>
            {
                Interlocked.Increment(ref attempts);
                return StubResponse.Json(BybitPayloads.Error(10001, "params error"));
            })
            .Handle);
        using BybitHttp http = Http(server);

        BybitApiException e = await Assert.ThrowsAsync<BybitApiException>(() => http.GetPublicAsync(InstrumentsPath));

        Assert.Equal(10001, e.Code);
        Assert.Equal(1, attempts);
    }
}
