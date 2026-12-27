using Bytex.Live.Network;
using Bytex.Live.Tests.Support;

namespace Bytex.Live.Tests.Network;

// Why: venues cap how many messages a connection may send per second and close it above the cap, so a client that
// writes a subscribe burst as fast as the socket takes it earns a disconnect. MinSendInterval spaces the writes;
// zero - the default every other venue runs with - leaves the queue draining as fast as the socket takes it.
public sealed class WebSocketSendPacingTests
{
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(15);

    private static WebSocketClientConfig Config(LoopbackServer server, TimeSpan minSendInterval) => new()
    {
        Url = new Uri(server.WsBase + "/stream"),
        ReconnectDelay = TimeSpan.Zero,
        MaxReconnectDelay = TimeSpan.Zero,
        MaxReconnectAttempts = 2,
        MinSendInterval = minSendInterval,
    };

    [Fact]
    public async Task Consecutive_messages_are_spaced_by_the_configured_interval()
    {
        await using LoopbackServer server = new();
        await using WebSocketClient client = new(Config(server, TimeSpan.FromMilliseconds(150)));
        await client.ConnectAsync().WaitAsync(_timeout);
        WsSession session = await server.NextSessionAsync();

        DateTimeOffset first = DateTimeOffset.UtcNow;
        for (int i = 0; i < 5; i++)
        {
            client.SendText("m" + i);
        }

        List<TimeSpan> marks = [];
        for (int i = 0; i < 5; i++)
        {
            await session.ReceiveTextAsync(_timeout);
            marks.Add(DateTimeOffset.UtcNow - first);
        }

        for (int i = 1; i < marks.Count; i++)
        {
            Assert.True(marks[i] - marks[i - 1] >= TimeSpan.FromMilliseconds(100),
                $"messages {i - 1} and {i} arrived {(marks[i] - marks[i - 1]).TotalMilliseconds:F0} ms apart; the 150 ms send interval must space them");
        }
    }

    [Fact]
    public async Task The_default_interval_leaves_the_queue_draining_at_full_speed()
    {
        await using LoopbackServer server = new();
        await using WebSocketClient client = new(Config(server, TimeSpan.Zero));
        await client.ConnectAsync().WaitAsync(_timeout);
        WsSession session = await server.NextSessionAsync();

        DateTimeOffset first = DateTimeOffset.UtcNow;
        for (int i = 0; i < 5; i++)
        {
            client.SendText("m" + i);
        }

        for (int i = 0; i < 5; i++)
        {
            await session.ReceiveTextAsync(_timeout);
        }

        Assert.True(DateTimeOffset.UtcNow - first < TimeSpan.FromMilliseconds(300),
            "five messages with the default (zero) interval must not be paced");
    }
}