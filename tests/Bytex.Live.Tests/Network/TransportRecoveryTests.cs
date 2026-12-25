using System.IO.Compression;
using System.Text;
using Bytex.Live.Network;
using Bytex.Live.Tests.Support;

namespace Bytex.Live.Tests.Network;

public sealed class TransportRecoveryTests
{
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(15);

    [Fact]
    public async Task Invalid_weights_are_refused_even_when_full()
    {
        RateLimiter limiter = new(2, TimeSpan.FromMinutes(1));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => limiter.WaitAsync(3));
        await limiter.WaitAsync(2);
        foreach (int weight in new[] { -1, 0, 3, int.MaxValue })
        {
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => limiter.WaitAsync(weight).WaitAsync(_timeout));
        }
    }

    [Fact]
    public async Task Http_decodes_wire_compression_but_preserves_gzip_files()
    {
        using MemoryStream data = new();
        using (GZipStream gzip = new(data, CompressionLevel.Fastest, true))
        {
            gzip.Write(Encoding.UTF8.GetBytes("compressed response"));
        }

        byte[] bytes = data.ToArray();
        await using LoopbackServer server = new(request => request.Path == "/file"
            ? StubResponse.Binary(bytes) : new StubResponse(200, "", Bytes: bytes, ContentEncoding: "gzip"));
        using HttpClientWrapper http = new(new Uri(server.HttpBase));
        Assert.Equal("compressed response", await http.GetAsync("/metadata"));
        Assert.Contains("gzip", Assert.Single(server.Requests).Header("Accept-Encoding"), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(bytes, await http.GetBytesAsync("/file"));
    }

    [Theory]
    [InlineData(418, "120", true)]
    [InlineData(429, "120", false)]
    [InlineData(429, "Sun, 01 Jan 2040 00:00:00 GMT", true)]
    public async Task Retry_after_outside_policy_prevents_more_traffic(int status, string header, bool bytes)
    {
        await using LoopbackServer server = new(_ => new StubResponse(status, "wait", RetryAfter: header));
        using HttpClientWrapper http = new(new Uri(server.HttpBase), retry: new RetryPolicy(2, TimeSpan.Zero));
        VenueHttpException error = await Assert.ThrowsAsync<VenueHttpException>(async () =>
        {
            if (bytes) { await http.GetBytesAsync("/file"); }
            else { await http.GetAsync("/metadata"); }
        });
        Assert.Equal(status, (int)error.StatusCode);
        Assert.Equal("wait", error.Body);
        Assert.Single(server.Requests);
    }

    [Fact]
    public async Task A_time_probe_timeout_is_recoverable_but_caller_cancellation_propagates()
    {
        VenueClock clock = new("test");
        await clock.MeasureAsync(_ => throw new TaskCanceledException("endpoint"), CancellationToken.None);
        Assert.False(clock.IsMeasured);
        await clock.EnsureFreshAsync(_ => Task.FromResult(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()), CancellationToken.None);
        Assert.True(clock.IsMeasured);
        using CancellationTokenSource stop = new();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => clock.MeasureAsync(_ =>
        {
            stop.Cancel();
            return Task.FromCanceled<long>(stop.Token);
        }, stop.Token));
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-1000L)]
    public async Task VenueClock_ignores_nonpositive_venue_timestamps_and_stays_stale(long invalidVenueMs)
    {
        VenueClock clock = new("test");
        await clock.MeasureAsync(_ => Task.FromResult(invalidVenueMs), CancellationToken.None);
        Assert.False(clock.IsMeasured);
        Assert.Equal(0L, clock.OffsetMs);

        long baseline = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 5_000L;
        await clock.EnsureFreshAsync(_ => Task.FromResult(baseline), CancellationToken.None);
        Assert.True(clock.IsMeasured);
        long goodOffset = clock.OffsetMs;
        Assert.InRange(goodOffset, 4_000L, 6_000L);

        clock.MarkStale();
        await clock.EnsureFreshAsync(_ => Task.FromResult(invalidVenueMs), CancellationToken.None);
        Assert.Equal(goodOffset, clock.OffsetMs);

        int retryCalls = 0;
        long updated = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 2_000L;
        await clock.EnsureFreshAsync(_ =>
        {
            retryCalls++;
            return Task.FromResult(updated);
        }, CancellationToken.None);
        Assert.Equal(1, retryCalls);
        Assert.InRange(clock.OffsetMs, 1_000L, 3_000L);
    }

    private static WebSocketClientConfig Config(LoopbackServer server) => new()
    {
        Url = new Uri(server.WsBase + "/stream"),
        ReconnectDelay = TimeSpan.Zero,
        MaxReconnectDelay = TimeSpan.Zero,
        MaxReconnectAttempts = 2,
    };

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-500)]
    public async Task Connect_deadline_and_disabled_heartbeat_leave_an_active_session(int milliseconds)
    {
        await using LoopbackServer server = new();
        using CancellationTokenSource opening = new();
        TaskCompletionSource<string> message = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using WebSocketClient client = new(Config(server) with
        {
            PingMessage = "ping", PingInterval = TimeSpan.FromMilliseconds(milliseconds),
        })
        {
            OnText = text => { message.TrySetResult(text); return Task.CompletedTask; },
        };
        await client.ConnectAsync(opening.Token).WaitAsync(_timeout);
        WsSession session = await server.NextSessionAsync();
        opening.Cancel();
        client.SendText("out");
        Assert.Equal("out", await session.ReceiveTextAsync());
        await session.SendTextAsync("in");
        Assert.Equal("in", await message.Task.WaitAsync(_timeout));
    }

    [Fact]
    public async Task Failed_admission_can_retry_with_a_new_connection()
    {
        await using LoopbackServer server = new();
        await using WebSocketClient client = new(Config(server))
        {
            OnConnected = _ => throw new InvalidOperationException("admission failed"),
        };
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.ConnectAsync().WaitAsync(_timeout));
        Assert.False(client.IsConnected);
        await server.NextSessionAsync();
        client.OnConnected = null;
        await client.ConnectAsync().WaitAsync(_timeout);
        WsSession retry = await server.NextSessionAsync();
        client.SendText("accepted");
        Assert.Equal("accepted", await retry.ReceiveTextAsync());
    }

    [Fact]
    public async Task A_faulty_disconnect_callback_and_one_attempt_timeout_do_not_exhaust_recovery()
    {
        await using LoopbackServer server = new();
        int attempts = 0;
        int disconnects = 0;
        await using WebSocketClient client = new(Config(server) with
        {
            UrlProvider = _ => ++attempts == 2 ? throw new TaskCanceledException("attempt") : Task.FromResult(Config(server).Url),
        })
        {
            OnDisconnected = _ => { disconnects++; throw new IOException("observer"); },
        };
        await client.ConnectAsync().WaitAsync(_timeout);
        (await server.NextSessionAsync()).Drop();
        WsSession retry = await server.NextSessionAsync();
        client.SendText("restored");
        Assert.Equal("restored", await retry.ReceiveTextAsync());
        Assert.Equal(3, attempts);
        Assert.Equal(1, disconnects);
    }

    [Fact]
    public async Task A_local_io_failure_does_not_replace_the_transport()
    {
        await using LoopbackServer server = new();
        TaskCompletionSource<string> outcome = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using WebSocketClient client = new(Config(server))
        {
            OnText = _ => throw new IOException("consumer"),
            OnBinary = bytes => { outcome.TrySetResult(Encoding.UTF8.GetString(bytes)); return Task.CompletedTask; },
            OnDisconnected = _ => { outcome.TrySetResult("dropped"); return Task.CompletedTask; },
        };
        await client.ConnectAsync().WaitAsync(_timeout);
        WsSession session = await server.NextSessionAsync();
        await session.SendTextAsync("one");
        await session.SendBinaryAsync("two"u8.ToArray());
        Assert.Equal("two", await outcome.Task.WaitAsync(_timeout));
    }

    [Theory]
    [InlineData(429, false)]
    [InlineData(503, true)]
    public async Task Retry_logs_retain_the_route_without_request_secrets(int status, bool bytes)
    {
        int count = 0;
        await using LoopbackServer server = new(_ => ++count == 1
            ? new StubResponse(status, "sentinel-response", RetryAfter: "0") : StubResponse.Json("ok"));
        using CapturingLoggerFactory logs = new();
        using HttpClientWrapper http = new(new Uri(server.HttpBase), retry: new RetryPolicy(2, TimeSpan.Zero),
            logger: logs.CreateLogger("fixture"));
        var route = new UriBuilder(server.HttpBase)
        {
            UserName = "sentinel-user",
            Password = "sentinel-key",
            Path = "/api/v3/exchangeInfo",
            Query = "signature=sentinel-query",
            Fragment = "sentinel-fragment",
        }.Uri.AbsoluteUri;
        if (bytes)
        {
            Assert.Equal("ok", Encoding.UTF8.GetString(await http.GetBytesAsync(route)));
        }
        else
        {
            Assert.Equal("ok", await http.GetAsync(route));
        }

        Assert.Equal(2, count);
        Assert.All(server.Requests, r => Assert.Equal("sentinel-query", r.Query("signature")));
        string line = await logs.WaitForAsync("retrying");
        Assert.Contains("GET /api/v3/exchangeInfo", line, StringComparison.Ordinal);
        Assert.DoesNotContain("sentinel", line, StringComparison.Ordinal);
        Assert.DoesNotContain("signature=", line, StringComparison.Ordinal);
    }
}
