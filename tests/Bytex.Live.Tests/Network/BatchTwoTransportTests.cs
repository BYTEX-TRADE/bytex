using System.Globalization;
using System.Reflection;
using System.Text;
using Bytex.Live.Network;
using Bytex.Live.Tests.Support;

namespace Bytex.Live.Tests.Network;

public sealed class BatchTwoTransportTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(15);

    [Fact]
    public async Task Issue4394_AnInvalidationDuringTheReadSurvivesItsSuccess()
    {
        var clock = new VenueClock("sim");
        int reads = 0;
        Task<long> Read(CancellationToken _)
        {
            if (++reads == 1) { clock.MarkStale(); }
            return Task.FromResult(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        }

        await clock.MeasureAsync(Read, default);
        await clock.EnsureFreshAsync(Read, default);
        await clock.EnsureFreshAsync(Read, default);
        Assert.Equal(2, reads);
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-5L)]
    public async Task Issue5087_InvalidTimeRetainsTheLastOffsetAndForcesAnotherRead(long bad)
    {
        var clock = new VenueClock("sim");
        await clock.MeasureAsync(_ => Task.FromResult(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 4000), default);
        long old = clock.OffsetMs;
        await clock.MeasureAsync(_ => Task.FromResult(bad), default);
        Assert.Equal(old, clock.OffsetMs);
        int reads = 0;
        await clock.EnsureFreshAsync(_ =>
        {
            reads++;
            return Task.FromResult(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        }, default);
        Assert.Equal(1, reads);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Issue5119_MidpointExcludesLocalQueueTime(bool binary)
    {
        await using LoopbackServer server = new(_ => StubResponse.Json(
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture)));
        var limiter = new RateLimiter(1, TimeSpan.FromSeconds(2));
        using var http = new HttpClientWrapper(new Uri(server.HttpBase), limiter);
        var clock = new VenueClock("sim");
        await limiter.WaitAsync();
        await clock.MeasureAsync(async ct =>
        {
            string body = binary
                ? Encoding.UTF8.GetString(await http.GetBytesAsync("/time", ct: ct))
                : await http.GetAsync("/time", ct: ct);
            return long.Parse(body, CultureInfo.InvariantCulture);
        }, default);
        Assert.True(clock.IsMeasured);
        Assert.InRange(clock.OffsetMs, -650L, 650L);
    }

    [Theory]
    [InlineData(true, 418)]
    [InlineData(false, 429)]
    public async Task Issue5764_RetryAfterBlocksAnIndependentRequestAcrossResponseModes(bool firstBinary, int code)
    {
        await using LoopbackServer server = new(_ => new StubResponse(code, "limited", RetryAfter: "120"));
        using var http = new HttpClientWrapper(new Uri(server.HttpBase), retry: RetryPolicy.None);
        async Task Read(bool binary)
        {
            if (binary) { await http.GetBytesAsync("/binary"); }
            else { await http.GetAsync("/text"); }
        }

        await Assert.ThrowsAsync<VenueHttpException>(() => Read(firstBinary));
        server.Handler = _ => StubResponse.Json("ok");
        var failure = await Assert.ThrowsAsync<VenueHttpException>(() => Read(!firstBinary));
        Assert.Equal(code, (int)failure.StatusCode);
        Assert.Single(server.Requests);
    }

    private static WebSocketClientConfig Config(LoopbackServer server) => new()
    {
        Url = new Uri(server.WsBase + "/socket"),
        MaxReconnectAttempts = 0,
    };

    private static Task Receiver(WebSocketClient client) => (Task)typeof(WebSocketClient)
        .GetField("_receiveLoop", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(client)!;

    [Fact]
    public async Task Issue4592_BinaryFramesAreSnapshotsAtEnqueueTime()
    {
        await using LoopbackServer server = new();
        await using WebSocketClient client = new(Config(server));
        byte[] frame = Encoding.UTF8.GetBytes("first");
        client.SendBinary(frame);
        Array.Fill(frame, (byte)'x');
        await client.ConnectAsync();
        Assert.Equal("first", await (await server.NextSessionAsync()).ReceiveTextAsync());
    }

    [Fact]
    public async Task Issue4663_ExhaustedReconnectBudgetTerminatesTheFailedReceiver()
    {
        await using LoopbackServer server = new();
        TaskCompletionSource dropped = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using WebSocketClient client = new(Config(server))
        {
            OnDisconnected = _ => { dropped.TrySetResult(); return Task.CompletedTask; },
        };
        await client.ConnectAsync();
        Task loop = Receiver(client);
        (await server.NextSessionAsync()).Drop();
        await dropped.Task.WaitAsync(Limit);
        Assert.Same(loop, await Task.WhenAny(loop, Task.Delay(1500)));
        Assert.True(loop.IsCompletedSuccessfully);
        Assert.False(client.IsConnected);
    }

    [Fact]
    public async Task Issue4377_IntentionalShutdownSuppressesLateIoFailureButStillReportsRealDisconnects()
    {
        await using LoopbackServer server = new();
        TaskCompletionSource read = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource loss = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int reports = 0;
        await using WebSocketClient client = new(Config(server))
        {
            OnText = async _ => { read.TrySetResult(); await release.Task; throw new IOException("late read"); },
            OnDisconnected = _ => { Interlocked.Increment(ref reports); loss.TrySetResult(); return Task.CompletedTask; },
        };
        await client.ConnectAsync();
        var first = await server.NextSessionAsync();
        await first.SendTextAsync("payload");
        await read.Task.WaitAsync(Limit);
        var disconnect = client.DisconnectAsync();
        release.TrySetResult();
        await disconnect.WaitAsync(Limit);
        await Receiver(client).WaitAsync(Limit);
        Assert.Equal(0, reports);
        await client.ConnectAsync();
        (await server.NextSessionAsync()).Drop();
        await loss.Task.WaitAsync(Limit);
        Assert.Equal(1, reports);
    }

    [Fact]
    public async Task Issue4918_InvalidDrainTimeoutLeavesTheLoopAcceptingWork()
    {
        using LiveTradingRuntimeLoop loop = new();
        loop.Start();
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => loop.StopAsync(TimeSpan.FromSeconds(-3)));
        var work = loop.InvokeAsync(() => 17);
        Assert.Same(work, await Task.WhenAny(work, Task.Delay(Limit)));
        Assert.True(work.IsCompletedSuccessfully);
        Assert.Equal(17, await work);
        await loop.StopAsync();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Issue5202_TerminalLoopCannotRestart(bool started)
    {
        using LiveTradingRuntimeLoop loop = new();
        if (started) { loop.Start(); }
        await loop.StopAsync();
        Assert.Throws<InvalidOperationException>(loop.Start);
    }
}
