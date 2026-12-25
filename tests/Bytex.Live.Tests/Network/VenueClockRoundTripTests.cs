using System.Globalization;
using Bytex.Live.Network;
using Bytex.Live.Tests.Support;

namespace Bytex.Live.Tests.Network;

// Why: every adapter reads its venue's time through the same HttpClientWrapper as its other requests, so the read
// can wait in the rate limiter or behind a retry before it is sent. The clock splits the whole round trip in two,
// so half of that wait was charged to the offset and the host then signed ahead of the venue - and a venue refuses
// a timestamp that runs ahead by more than about a second, however wide its window.
public sealed class VenueClockRoundTripTests
{
    private static StubResponse VenueTime() =>
        StubResponse.Json("{\"serverTime\":" + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture) + "}");

    private static async Task<long> ReadTime(HttpClientWrapper http, CancellationToken ct)
    {
        using var doc = await http.GetJsonAsync("/api/v3/time", ct: ct);
        return doc.RootElement.GetProperty("serverTime").GetInt64();
    }

    [Fact]
    public async Task A_time_read_that_waited_in_the_rate_limiter_does_not_put_the_host_ahead_of_the_venue()
    {
        // The venue and the host agree: the venue answers with the host's own clock.
        await using LoopbackServer server = new(_ => VenueTime());
        RateLimiter limiter = new(1, TimeSpan.FromMilliseconds(1500));
        using HttpClientWrapper http = new(new Uri(server.HttpBase), limiter, RetryPolicy.None);
        await limiter.WaitAsync(); // an earlier request spent the budget
        VenueClock clock = new("TEST");

        await clock.MeasureAsync(ct => ReadTime(http, ct), CancellationToken.None);

        Assert.True(Math.Abs(clock.OffsetMs) < 200, $"offset was {clock.OffsetMs} ms; host and venue agree, so it should be about 0");
    }

    [Fact]
    public async Task A_time_read_retried_after_a_retry_after_does_not_put_the_host_ahead_of_the_venue()
    {
        int calls = 0;
        await using LoopbackServer server = new(_ => Interlocked.Increment(ref calls) == 1
            ? new StubResponse(429, "{\"code\":-1003}", RetryAfter: "2")
            : VenueTime());
        using HttpClientWrapper http = new(new Uri(server.HttpBase));
        VenueClock clock = new("TEST");

        await clock.MeasureAsync(ct => ReadTime(http, ct), CancellationToken.None);

        Assert.Equal(2, server.Requests.Count);
        Assert.True(Math.Abs(clock.OffsetMs) < 200, $"offset was {clock.OffsetMs} ms; host and venue agree, so it should be about 0");
    }
}
