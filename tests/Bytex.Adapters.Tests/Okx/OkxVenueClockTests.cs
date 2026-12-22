using System.Globalization;
using Bytex.Adapters.Okx;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;

namespace Bytex.Adapters.Tests.Okx;

// Why: OKX was the one adapter signing with the host clock. Its timestamp is an ISO 8601 string rather than the
// Unix milliseconds every other venue signs, so the guard that keeps adapters on venue time did not see it - and
// a host drifted by a minute could stream OKX public data all day while every signed call was refused.
public sealed class OkxVenueClockTests
{
    private const string BalancePath = "/api/v5/account/balance";

    [Fact]
    public async Task A_signed_request_is_stamped_with_the_venues_time_not_the_hosts()
    {
        // The venue is a minute behind this machine: the ordinary desktop drift the other adapters absorb.
        long venueMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - 60_000;
        Routes routes = new Routes()
            .On("GET", OkxVenue.TimePath, _ => StubResponse.Json(
                $$"""{"code":"0","msg":"","data":[{"ts":"{{venueMs.ToString(CultureInfo.InvariantCulture)}}"}]}"""))
            .On("GET", BalancePath, OkxPayloads.AccountBalance);
        await using LoopbackServer server = new(routes.Handle);
        using OkxHttp http = new(new OkxExecutionClientConfig
        {
            ApiKey = "k",
            ApiSecret = "s",
            ApiPassphrase = "p",
            BaseUrlHttp = server.HttpBase,
        }, requireCredentials: true);

        await http.MeasureClockAsync(CancellationToken.None);
        await http.GetSignedAsync(BalancePath, null, CancellationToken.None);

        string stamped = server.RequestsTo(BalancePath).Single().Header(OkxVenue.HeaderTimestamp)!;
        DateTimeOffset at = DateTimeOffset.ParseExact(
            stamped, OkxVenue.TimestampFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
        long driftMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - at.ToUnixTimeMilliseconds();
        Assert.True(driftMs > 55_000, $"stamp {stamped} was only {driftMs} ms behind the host, not corrected to the venue");
    }

    [Fact]
    public async Task A_failed_time_read_keeps_the_previous_offset_and_signing_continues()
    {
        // The time endpoint being down must not take trading down with it: the offset stays unadjusted
        // (host clock, as before this fix) and the signed request still goes out.
        Routes routes = new Routes()
            .On("GET", OkxVenue.TimePath, _ => StubResponse.Error(500, "time is down"))
            .On("GET", BalancePath, OkxPayloads.AccountBalance);
        await using LoopbackServer server = new(routes.Handle);
        using OkxHttp http = new(new OkxExecutionClientConfig
        {
            ApiKey = "k",
            ApiSecret = "s",
            ApiPassphrase = "p",
            BaseUrlHttp = server.HttpBase,
        }, requireCredentials: true);

        await http.MeasureClockAsync(CancellationToken.None);
        await http.GetSignedAsync(BalancePath, null, CancellationToken.None);

        string stamped = server.RequestsTo(BalancePath).Single().Header(OkxVenue.HeaderTimestamp)!;
        DateTimeOffset at = DateTimeOffset.ParseExact(
            stamped, OkxVenue.TimestampFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
        long driftMs = Math.Abs(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - at.ToUnixTimeMilliseconds());
        Assert.True(driftMs < 5_000, $"stamp {stamped} drifted {driftMs} ms from the host after a failed time read");
    }
}
