using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;
using Bytex.Live.Network;
using Bytex.Live.Tests.Support;

namespace Bytex.Live.Tests.Network;

// Why: streams drop in production. The client must deliver whole messages in order, survive handler bugs,
// reconnect by itself and tell the adapter it did so, so subscriptions can be restored.
// The peer is a WebSocket stub on 127.0.0.1; nothing leaves the machine.
public sealed partial class WebSocketClientTests
{
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(15);

    private static WebSocketClientConfig Config(LoopbackServer server, string path = "/stream", string? ping = null, IReadOnlyDictionary<string, string>? headers = null) => new()
    {
        Url = new Uri(server.WsBase + path),
        ReconnectDelay = TimeSpan.FromMilliseconds(10),
        MaxReconnectDelay = TimeSpan.FromMilliseconds(20),
        PingInterval = TimeSpan.FromMilliseconds(50),
        PingMessage = ping,
        Headers = headers ?? new Dictionary<string, string>(),
    };

    [Fact]
    public async Task Connect_opens_the_configured_route_with_custom_headers_and_reports_a_first_connection()
    {
        await using LoopbackServer server = new();
        TaskCompletionSource<bool> connected = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using WebSocketClient client = new(Config(server, "/v5/private", headers: new Dictionary<string, string> { ["X-Test"] = "abc" }))
        {
            OnConnected = isReconnect =>
            {
                connected.TrySetResult(isReconnect);
                return Task.CompletedTask;
            },
        };

        await client.ConnectAsync().WaitAsync(_timeout);
        WsSession session = await server.NextSessionAsync();

        Assert.True(client.IsConnected);
        Assert.Equal("/v5/private", session.Path);
        Assert.Equal("abc", session.Headers["X-Test"]);
        Assert.False(await connected.Task.WaitAsync(_timeout));
    }

    [Fact]
    public async Task Text_messages_arrive_whole_and_in_order_even_when_the_server_fragments_them()
    {
        await using LoopbackServer server = new();
        Channel<string> received = Channel.CreateUnbounded<string>();
        await using WebSocketClient client = new(Config(server)) { OnText = text => received.Writer.WriteAsync(text).AsTask() };
        await client.ConnectAsync().WaitAsync(_timeout);
        WsSession session = await server.NextSessionAsync();

        await session.SendTextAsync("{\"n\":1}");
        await session.SendFragmentedTextAsync("{\"n\":", "2,\"pad\":\"", new string('x', 100_000), "\"}");
        await session.SendTextAsync("{\"n\":3}");

        using CancellationTokenSource cts = new(_timeout);
        string first = await received.Reader.ReadAsync(cts.Token);
        string second = await received.Reader.ReadAsync(cts.Token);
        string third = await received.Reader.ReadAsync(cts.Token);
        Assert.Equal("{\"n\":1}", first);
        Assert.Equal("{\"n\":2,\"pad\":\"" + new string('x', 100_000) + "\"}", second);
        Assert.Equal("{\"n\":3}", third);
    }

    [Fact]
    public async Task An_upgrade_that_is_never_answered_does_not_end_the_retries()
    {
        await using LoopbackServer server = new();
        // Never accepted: the operating system completes the TCP handshake and nothing answers the upgrade request.
        using TcpListener silent = new(IPAddress.Loopback, 0);
        silent.Start();
        Uri unanswered = new($"ws://127.0.0.1:{((IPEndPoint)silent.LocalEndpoint).Port}/stream");
        int attempts = 0;
        WebSocketClientConfig config = Config(server) with
        {
            ConnectTimeout = TimeSpan.FromSeconds(5),
            UrlProvider = _ => Task.FromResult(Interlocked.Increment(ref attempts) == 2 ? unanswered : new Uri(server.WsBase + "/stream")),
        };
        await using WebSocketClient client = new(config);
        await client.ConnectAsync().WaitAsync(_timeout);
        WsSession first = await server.NextSessionAsync();

        first.Drop();
        await server.NextSessionAsync();

        Assert.Equal(3, attempts);
    }

    [Fact]
    public async Task A_first_connection_whose_upgrade_is_never_answered_times_out()
    {
        using TcpListener silent = new(IPAddress.Loopback, 0);
        silent.Start();
        await using WebSocketClient client = new(new WebSocketClientConfig
        {
            Url = new Uri($"ws://127.0.0.1:{((IPEndPoint)silent.LocalEndpoint).Port}/stream"),
            ConnectTimeout = TimeSpan.FromMilliseconds(200),
        });

        TimeoutException error = await Assert.ThrowsAsync<TimeoutException>(() => client.ConnectAsync().WaitAsync(_timeout));

        // The client's own deadline carries the cancelled handshake; the test's WaitAsync guard would not.
        Assert.IsAssignableFrom<OperationCanceledException>(error.InnerException);

        Assert.False(client.IsConnected);
    }

    [Fact]
    public async Task Binary_messages_go_to_the_binary_handler_only()
    {
        await using LoopbackServer server = new();
        TaskCompletionSource<byte[]> binary = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ConcurrentBag<string> texts = new();
        await using WebSocketClient client = new(Config(server))
        {
            OnText = text =>
            {
                texts.Add(text);
                return Task.CompletedTask;
            },
            OnBinary = payload =>
            {
                binary.TrySetResult(payload);
                return Task.CompletedTask;
            },
        };
        await client.ConnectAsync().WaitAsync(_timeout);
        WsSession session = await server.NextSessionAsync();

        await session.SendBinaryAsync([1, 2, 3, 250]);

        Assert.Equal(new byte[] { 1, 2, 3, 250 }, await binary.Task.WaitAsync(_timeout));
        Assert.Empty(texts);
    }

    [Fact]
    public async Task Messages_sent_before_the_connection_exists_are_queued_and_delivered_in_order()
    {
        await using LoopbackServer server = new();
        await using WebSocketClient client = new(Config(server));

        client.SendText("first");
        client.SendText("second");
        await client.ConnectAsync().WaitAsync(_timeout);
        client.SendText("third");
        WsSession session = await server.NextSessionAsync();

        Assert.Equal("first", await session.ReceiveTextAsync());
        Assert.Equal("second", await session.ReceiveTextAsync());
        Assert.Equal("third", await session.ReceiveTextAsync());
    }

    [Fact]
    public async Task A_throwing_text_handler_does_not_stop_later_messages_from_being_delivered()
    {
        await using LoopbackServer server = new();
        TaskCompletionSource<string> delivered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using WebSocketClient client = new(Config(server))
        {
            OnText = text =>
            {
                if (text == "poison")
                {
                    throw new FormatException("handler bug");
                }

                delivered.TrySetResult(text);
                return Task.CompletedTask;
            },
        };
        await client.ConnectAsync().WaitAsync(_timeout);
        WsSession session = await server.NextSessionAsync();

        await session.SendTextAsync("poison");
        await session.SendTextAsync("healthy");

        Assert.Equal("healthy", await delivered.Task.WaitAsync(_timeout));
        Assert.True(client.IsConnected);
    }

    [Fact]
    public async Task A_dropped_connection_is_reported_then_reopened_and_flagged_as_a_reconnection()
    {
        await using LoopbackServer server = new();
        Channel<string> events = Channel.CreateUnbounded<string>();
        await using WebSocketClient client = new(Config(server))
        {
            OnConnected = isReconnect => events.Writer.WriteAsync(isReconnect ? "reconnected" : "connected").AsTask(),
            OnDisconnected = _ => events.Writer.WriteAsync("disconnected").AsTask(),
        };
        await client.ConnectAsync().WaitAsync(_timeout);
        WsSession first = await server.NextSessionAsync();

        first.Drop();
        WsSession second = await server.NextSessionAsync();

        using CancellationTokenSource cts = new(_timeout);
        Assert.Equal("connected", await events.Reader.ReadAsync(cts.Token));
        Assert.Equal("disconnected", await events.Reader.ReadAsync(cts.Token));
        Assert.Equal("reconnected", await events.Reader.ReadAsync(cts.Token));
        Assert.Equal(first.Path, second.Path);
    }

    [Fact]
    public async Task A_throwing_disconnect_callback_cannot_tear_down_its_replacement_socket()
    {
        await using LoopbackServer server = new();
        TaskCompletionSource<string> received = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using WebSocketClient client = new(Config(server) with { MaxReconnectAttempts = 0 })
        {
            OnText = text => { received.TrySetResult(text); return Task.CompletedTask; },
        };
        client.OnDisconnected = async _ =>
        {
            client.OnDisconnected = null;
            await client.ConnectAsync().WaitAsync(_timeout);
            throw new IOException("observer failed after opening a new session");
        };

        await client.ConnectAsync().WaitAsync(_timeout);
        WsSession original = await server.NextSessionAsync();
        // Wait for the old loop to finish its cleanup before checking the replacement.
        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        Task previousLoop = Assert.IsAssignableFrom<Task>(typeof(WebSocketClient).GetField("_receiveLoop", flags)!.GetValue(client));
        original.Drop();
        await previousLoop.WaitAsync(_timeout);
        WsSession replacement = await server.NextSessionAsync();
        Assert.True(client.IsConnected);
        client.SendText("resubscribe");
        Assert.Equal("resubscribe", await replacement.ReceiveTextAsync());
        await replacement.SendTextAsync("tick");
        Assert.Equal("tick", await received.Task.WaitAsync(_timeout));
    }

    [Fact]
    public async Task After_a_reconnection_traffic_flows_in_both_directions_on_the_new_socket()
    {
        await using LoopbackServer server = new();
        Channel<string> received = Channel.CreateUnbounded<string>();
        TaskCompletionSource reconnected = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using WebSocketClient client = new(Config(server))
        {
            OnText = text => received.Writer.WriteAsync(text).AsTask(),
            OnConnected = isReconnect =>
            {
                if (isReconnect)
                {
                    reconnected.TrySetResult();
                }

                return Task.CompletedTask;
            },
        };
        await client.ConnectAsync().WaitAsync(_timeout);
        WsSession first = await server.NextSessionAsync();
        first.Drop();
        WsSession second = await server.NextSessionAsync();
        await reconnected.Task.WaitAsync(_timeout);

        client.SendText("resubscribe");
        await second.SendTextAsync("tick");

        using CancellationTokenSource cts = new(_timeout);
        Assert.Equal("resubscribe", await second.ReceiveTextAsync());
        Assert.Equal("tick", await received.Reader.ReadAsync(cts.Token));
    }

    [Fact]
    public async Task The_application_level_ping_is_sent_repeatedly_while_connected()
    {
        await using LoopbackServer server = new();
        await using WebSocketClient client = new(Config(server, ping: "{\"op\":\"ping\"}"));
        await client.ConnectAsync().WaitAsync(_timeout);
        WsSession session = await server.NextSessionAsync();

        string first = await session.ReceiveTextAsync();
        string second = await session.ReceiveTextAsync();

        Assert.Equal("{\"op\":\"ping\"}", first);
        Assert.Equal("{\"op\":\"ping\"}", second);
    }

    [Fact]
    public async Task Disconnect_closes_the_socket_and_the_client_reports_not_connected()
    {
        await using LoopbackServer server = new();
        await using WebSocketClient client = new(Config(server));
        await client.ConnectAsync().WaitAsync(_timeout);
        await server.NextSessionAsync();

        await client.DisconnectAsync().WaitAsync(_timeout);

        Assert.False(client.IsConnected);
    }

    [Fact]
    public async Task Connecting_to_a_peer_that_refuses_the_upgrade_fails_instead_of_pretending_to_be_connected()
    {
        await using LoopbackServer server = new() { AcceptWebSockets = false };
        await using WebSocketClient client = new(Config(server));

        await Assert.ThrowsAsync<System.Net.WebSockets.WebSocketException>(() => client.ConnectAsync().WaitAsync(_timeout));

        Assert.False(client.IsConnected);
    }

    [Fact]
    public async Task Reconnect_keeps_the_unsent_head_ahead_of_later_frames()
    {
        await using WebSocketClient client = new(new WebSocketClientConfig { Url = new Uri("wss://feed.invalid") });
        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var pending = (Channel<(byte[] Payload, System.Net.WebSockets.WebSocketMessageType Type)>)
            typeof(WebSocketClient).GetField("_outbound", flags)!.GetValue(client)!;
        var pump = typeof(WebSocketClient).GetMethod("SendLoopAsync", flags)!
            .CreateDelegate<Func<CancellationToken, Task>>(client);
        client.SendText("login");
        client.SendText("subscribe");
        using CancellationTokenSource stop = new();
        var loop = pump(stop.Token);
        try
        {
            // The async pump has reached the disconnected wait. The unsent
            // head must remain owned by the queue until a send succeeds.
            Assert.True(pending.Reader.TryPeek(out var head));
            Assert.Equal("login", System.Text.Encoding.UTF8.GetString(head.Payload));
        }
        finally
        {
            stop.Cancel();
            await loop.WaitAsync(_timeout);
        }
        Assert.Equal(2, pending.Reader.Count);
    }

    [Theory]
    [InlineData("disposed")]
    [InlineData("socket")]
    [InlineData("state")]
    [InlineData("io")]
    [InlineData("canceled")]
    [InlineData("offline")]
    public async Task Reconnect_retries_the_head_after_the_old_socket_disappears(string cause)
    {
        await using WebSocketClient client = new(new WebSocketClientConfig { Url = new Uri("wss://feed.invalid") });
        var frames = Channel.CreateUnbounded<(byte[], System.Net.WebSockets.WebSocketMessageType)>();
        for (byte i = 1; i <= 5; i++)
        {
            Assert.True(frames.Writer.TryWrite(([i], System.Net.WebSockets.WebSocketMessageType.Binary)));
        }
        frames.Writer.Complete();
        List<byte> attempts = [];
        Task<bool> Send(byte[] payload, System.Net.WebSockets.WebSocketMessageType type, CancellationToken token)
        {
            Assert.Equal(System.Net.WebSockets.WebSocketMessageType.Binary, type);
            attempts.Add(Assert.Single(payload));
            if (attempts.Count > 1) { return Task.FromResult(true); }
            return cause switch
            {
                "disposed" => throw new ObjectDisposedException("socket"),
                "socket" => throw new System.Net.WebSockets.WebSocketException(),
                "state" => throw new InvalidOperationException(),
                "io" => throw new IOException(),
                "canceled" => throw new OperationCanceledException(),
                _ => Task.FromResult(false),
            };
        }
        await client.DrainAsync(frames.Reader, Send, CancellationToken.None).WaitAsync(_timeout);
        Assert.Equal(new byte[] { 1, 1, 2, 3, 4, 5 }, attempts);
        Assert.Equal(0, frames.Reader.Count);
    }
}
