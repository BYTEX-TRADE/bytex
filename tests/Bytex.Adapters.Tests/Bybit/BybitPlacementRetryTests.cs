using Bytex.Adapters.Bybit;
using Bytex.Adapters.Tests.Support;
using Bytex.Live.Network;

namespace Bytex.Adapters.Tests.Bybit;

// Why: a 5xx can arrive after the venue accepted the order. Replaying the identical signed placement then
// earns a refusal that reads as Rejected for an order that is live, and a strategy that believes it may
// resubmit and double its exposure. Placements are sent once; other signed posts keep their retries.
public sealed class BybitPlacementRetryTests
{
    private static StubResponse Route(RecordedRequest request) =>
        request.Path == "/v5/market/time"
            ? StubResponse.Json("""{"retCode":0,"retMsg":"OK","result":{"timeSecond":"1700000000","timeNano":"1700000000000000000"}}""")
            : StubResponse.Error(500, """{"retCode":10006,"retMsg":"busy"}""");

    [Fact]
    public async Task A_placement_that_hits_a_server_error_is_sent_exactly_once()
    {
        await using LoopbackServer server = new(Route);
        using BybitHttp http = new(new BybitDataClientConfig
        {
            ProductType = BybitProductType.Linear,
            BaseUrlHttp = server.HttpBase,
            ApiKey = "fixture",
            ApiSecret = "fixture",
        });

        await Assert.ThrowsAsync<VenueHttpException>(() =>
            http.PostSignedAsync("/v5/order/create", new { category = "linear", symbol = "BTCUSDT" }));

        Assert.Single(server.RequestsTo("/v5/order/create"));
    }

    [Fact]
    public async Task A_non_placement_signed_post_still_retries_a_server_error()
    {
        await using LoopbackServer server = new(Route);
        using BybitHttp http = new(new BybitDataClientConfig
        {
            ProductType = BybitProductType.Linear,
            BaseUrlHttp = server.HttpBase,
            ApiKey = "fixture",
            ApiSecret = "fixture",
        });

        await Assert.ThrowsAsync<VenueHttpException>(() =>
            http.PostSignedAsync("/v5/order/cancel", new { category = "linear", symbol = "BTCUSDT" }));

        Assert.Equal(3, server.RequestsTo("/v5/order/cancel").Count);
    }
}
