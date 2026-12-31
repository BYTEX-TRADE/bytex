using System.Collections.Concurrent;
using System.Threading.Channels;
using Bytex.Live.Network;
using Bytex.Live.Tests.Support;

namespace Bytex.Live.Tests.Network;

public sealed partial class WebSocketClientTests
{
    [Fact]
    public async Task Issue5083_Reconnect_diagnostics_exclude_URL_query_values()
    {
        await using LoopbackServer server = new();
        using var logs = new CapturingLoggerFactory();
        await using WebSocketClient client = new(Config(server, "/public-stream?session=fixture-marker-417"), logs.CreateLogger("socket"));
        await client.ConnectAsync();
        var peer = await server.NextSessionAsync();
        peer.Drop();
        var disconnected = await logs.WaitForAsync("disconnected");
        Assert.Contains("/public-stream", disconnected, StringComparison.Ordinal);
        Assert.DoesNotContain("fixture-marker-417", disconnected, StringComparison.Ordinal);
        var line = await logs.WaitForAsync("Reconnecting to");
        Assert.Contains("/public-stream", line, StringComparison.Ordinal);
        Assert.DoesNotContain("fixture-marker-417", line, StringComparison.Ordinal);
    }
}
