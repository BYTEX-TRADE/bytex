using System.Collections.Concurrent;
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

    private static WebSocketClientConfig Config(LoopbackServer server, string path = "/stream", string? ping = null, IReadOnlyDictionary<string, string>? headers = null, TimeSpan? silence = null) => new()
    {
        Url = new Uri(server.WsBase + path),
        ReconnectDelay = TimeSpan.FromMilliseconds(10),
        MaxReconnectDelay = TimeSpan.FromMilliseconds(20),
        PingInterval = TimeSpan.FromMilliseconds(50),
        PingMessage = ping,
        SilenceTimeout = silence,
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
    public async Task A_peer_that_stops_answering_the_application_ping_is_treated_as_dead_and_reconnected()
    {
        // The half-open case: the socket stays open and the pings keep going out, but nothing ever comes back.
        // Before the watchdog this blocked in the receive loop forever, still reporting connected.
        await using LoopbackServer server = new();
        Channel<string> events = Channel.CreateUnbounded<string>();
        await using WebSocketClient client = new(Config(server, ping: "{\"op\":\"ping\"}", silence: TimeSpan.FromMilliseconds(300)))
        {
            OnConnected = isReconnect => events.Writer.WriteAsync(isReconnect ? "reconnected" : "connected").AsTask(),
            OnDisconnected = _ => events.Writer.WriteAsync("disconnected").AsTask(),
        };
        await client.ConnectAsync().WaitAsync(_timeout);
        WsSession first = await server.NextSessionAsync();
        Assert.Equal("{\"op\":\"ping\"}", await first.ReceiveTextAsync());

        WsSession second = await server.NextSessionAsync();

        using CancellationTokenSource cts = new(_timeout);
        Assert.Equal("connected", await events.Reader.ReadAsync(cts.Token));
        Assert.Equal("disconnected", await events.Reader.ReadAsync(cts.Token));
        Assert.Equal("reconnected", await events.Reader.ReadAsync(cts.Token));
        Assert.Equal(first.Path, second.Path);
        Assert.True(client.IsConnected);
    }

    [Fact]
    public async Task A_peer_that_keeps_answering_is_not_reconnected_by_the_watchdog()
    {
        await using LoopbackServer server = new();
        ConcurrentBag<string> disconnects = new();
        await using WebSocketClient client = new(Config(server, ping: "{\"op\":\"ping\"}", silence: TimeSpan.FromMilliseconds(400)))
        {
            OnDisconnected = reason =>
            {
                disconnects.Add(reason);
                return Task.CompletedTask;
            },
        };
        await client.ConnectAsync().WaitAsync(_timeout);
        WsSession session = await server.NextSessionAsync();

        // Answer well inside the deadline, for several deadlines in total.
        for (int i = 0; i < 20; i++)
        {
            await session.SendTextAsync("{\"op\":\"pong\"}");
            await Task.Delay(50);
        }

        Assert.True(client.IsConnected);
        Assert.Empty(disconnects);
    }

    [Fact]
    public async Task A_quiet_peer_on_the_protocol_ping_alone_is_not_reconnected_while_it_still_pongs()
    {
        // No application ping and no application traffic at all, as on a private stream between fills. The
        // stub answers protocol ping frames, so the pong deadline must not fire: silence at the application
        // level is not death here.
        await using LoopbackServer server = new();
        ConcurrentBag<string> disconnects = new();
        await using WebSocketClient client = new(Config(server))
        {
            OnDisconnected = reason =>
            {
                disconnects.Add(reason);
                return Task.CompletedTask;
            },
        };
        await client.ConnectAsync().WaitAsync(_timeout);
        await server.NextSessionAsync();

        // Many ping intervals (50 ms) and several pong deadlines (100 ms) of application silence.
        await Task.Delay(750);

        Assert.True(client.IsConnected);
        Assert.Empty(disconnects);
    }

    [Fact]
    public void The_silence_deadline_is_derived_from_the_ping_cadence_only_when_the_venue_answers_a_ping()
    {
        Uri url = new("ws://127.0.0.1/stream");

        WebSocketClientConfig applicationPing = new() { Url = url, PingMessage = "ping", PingInterval = TimeSpan.FromSeconds(20) };
        Assert.Equal(TimeSpan.FromSeconds(60), applicationPing.EffectiveSilenceTimeout);
        Assert.Equal(Timeout.InfiniteTimeSpan, applicationPing.EffectiveKeepAliveTimeout);

        // The longest cadence in the adapters: three intervals, so a healthy venue is never cut off early.
        WebSocketClientConfig slowPing = new() { Url = url, PingMessage = "ping", PingInterval = TimeSpan.FromSeconds(30) };
        Assert.Equal(TimeSpan.FromSeconds(90), slowPing.EffectiveSilenceTimeout);

        // A short cadence still gets the thirty-second floor rather than a jitter-sized deadline.
        WebSocketClientConfig fastPing = new() { Url = url, PingMessage = "ping", PingInterval = TimeSpan.FromSeconds(5) };
        Assert.Equal(TimeSpan.FromSeconds(30), fastPing.EffectiveSilenceTimeout);

        // No application ping: no silence deadline (the stream may be legitimately quiet), but the protocol
        // pong is required within two intervals.
        WebSocketClientConfig protocolPing = new() { Url = url, PingInterval = TimeSpan.FromSeconds(20) };
        Assert.Null(protocolPing.EffectiveSilenceTimeout);
        Assert.Equal(TimeSpan.FromSeconds(40), protocolPing.EffectiveKeepAliveTimeout);

        WebSocketClientConfig configured = new() { Url = url, PingMessage = "ping", SilenceTimeout = TimeSpan.FromSeconds(45) };
        Assert.Equal(TimeSpan.FromSeconds(45), configured.EffectiveSilenceTimeout);

        WebSocketClientConfig disabled = new() { Url = url, PingMessage = "ping", SilenceTimeout = Timeout.InfiniteTimeSpan };
        Assert.Null(disabled.EffectiveSilenceTimeout);

        // An absurd cadence saturates instead of overflowing into a negative deadline.
        WebSocketClientConfig absurd = new() { Url = url, PingMessage = "ping", PingInterval = TimeSpan.MaxValue };
        Assert.Equal(TimeSpan.MaxValue, absurd.EffectiveSilenceTimeout);
        WebSocketClientConfig absurdProtocol = new() { Url = url, PingInterval = TimeSpan.MaxValue };
        Assert.Equal(TimeSpan.MaxValue, absurdProtocol.EffectiveKeepAliveTimeout);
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
