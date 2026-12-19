using System.Net;
using System.Text;
using Bytex.Live.Network;

namespace Bytex.Live.Tests.Network;

// Why: what the wrapper does with a refusal is the difference between a client a venue tolerates and one it bans.
// A scripted transport is the only way to produce a 429, a 5xx or a 404 without a venue, so these are the cases that
// pin the decision end to end: which answers are repeated, which are not, and how long the retry waits.
public sealed class HttpClientWrapperRetryTests
{
    private static readonly Uri Base = new("https://venue.test");

    private static HttpClientWrapper Client(ScriptedHandler handler) => new(
        Base,
        retry: new RetryPolicy(MaxAttempts: 2, InitialDelay: TimeSpan.Zero, MaxDelay: TimeSpan.Zero),
        handler: handler);

    [Fact]
    public async Task A_rate_refusal_is_repeated_and_the_second_answer_is_the_one_returned()
    {
        ScriptedHandler handler = new(
            (HttpStatusCode.TooManyRequests, "{}", TimeSpan.Zero),
            (HttpStatusCode.OK, """{"ok":true}""", null));

        using HttpClientWrapper client = Client(handler);
        string body = await client.GetAsync("/ping");

        Assert.Equal("""{"ok":true}""", body);
        Assert.Equal(2, handler.Attempts);
    }

    [Fact]
    public async Task A_server_fault_is_repeated()
    {
        ScriptedHandler handler = new(
            (HttpStatusCode.BadGateway, "upstream", null),
            (HttpStatusCode.OK, "fine", null));

        using HttpClientWrapper client = Client(handler);

        Assert.Equal("fine", await client.GetAsync("/ping"));
        Assert.Equal(2, handler.Attempts);
    }

    [Fact]
    public async Task A_refusal_that_is_not_about_rate_or_the_server_is_thrown_at_once()
    {
        ScriptedHandler handler = new((HttpStatusCode.NotFound, "no such path", null));

        using HttpClientWrapper client = Client(handler);

        VenueHttpException error = await Assert.ThrowsAsync<VenueHttpException>(() => client.GetAsync("/ping"));

        Assert.Equal(HttpStatusCode.NotFound, error.StatusCode);
        Assert.Equal(1, handler.Attempts);
    }

    [Fact]
    public async Task The_last_attempts_refusal_is_what_the_caller_sees()
    {
        ScriptedHandler handler = new(
            (HttpStatusCode.TooManyRequests, "{}", TimeSpan.Zero),
            (HttpStatusCode.TooManyRequests, "{}", TimeSpan.Zero));

        using HttpClientWrapper client = Client(handler);

        VenueHttpException error = await Assert.ThrowsAsync<VenueHttpException>(() => client.GetAsync("/ping"));

        Assert.True(error.IsRateLimited);
        Assert.Equal(2, handler.Attempts);
    }

    private sealed class ScriptedHandler(params (HttpStatusCode Status, string Body, TimeSpan? RetryAfter)[] responses) : HttpMessageHandler
    {
        private int _attempt;

        public int Attempts => _attempt;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            (HttpStatusCode status, string body, TimeSpan? retryAfter) = responses[Math.Min(_attempt, responses.Length - 1)];
            _attempt++;
            HttpResponseMessage response = new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            if (retryAfter is { } wait)
            {
                response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(wait);
            }

            return Task.FromResult(response);
        }
    }
}
