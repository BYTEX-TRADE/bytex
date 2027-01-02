using Bytex.Live.Control;
using Bytex.Live.Network;
using Bytex.Live.Tests.Support;

namespace Bytex.Live.Tests;

public sealed class BatchThreeTransportTests
{
    [Fact]
    public void Issue4657_Zero_backoff_base_remains_bounded_at_large_attempts()
    {
        RetryPolicy policy = new(2048, TimeSpan.Zero, 3d, TimeSpan.FromSeconds(2));
        Assert.InRange(policy.DelayFor(2048), TimeSpan.Zero, policy.Max);
    }

    [Fact]
    public async Task Issue4910_A_failed_download_cannot_inherit_a_media_type()
    {
        await using LoopbackServer server = new(request =>
            request.Path == "/first" ? StubResponse.Json("{}") : StubResponse.Error(404, "absent"));
        using HttpClientWrapper http = new(new Uri(server.HttpBase), retry: RetryPolicy.None);
        Assert.NotEmpty(await http.GetBytesAsync("/first"));
        Assert.Equal("application/json", http.ContentTypeOf);
        await Assert.ThrowsAsync<VenueHttpException>(() => http.GetBytesAsync("/missing"));
        Assert.Null(http.ContentTypeOf);
    }

    [Theory]
    [InlineData("size")]
    [InlineData("delay")]
    [InlineData("maximum")]
    [InlineData("attempts")]
    public async Task Issue4912_Invalid_socket_settings_fail_before_connect(string option)
    {
        var config = new WebSocketClientConfig { Url = new Uri("ws://127.0.0.1:1/test"), ReconnectDelay = TimeSpan.Zero };
        await using var control = new WebSocketClient(config);
        var invalid = option switch
        {
            "size" => config with { ReceiveBufferSize = -1 },
            "delay" => config with { ReconnectDelay = TimeSpan.FromTicks(-1) },
            "maximum" => config with { MaxReconnectDelay = TimeSpan.FromTicks(-1) },
            _ => config with { MaxReconnectAttempts = -1 },
        };
        WebSocketClient? unexpected = null;
        try
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => unexpected = new WebSocketClient(invalid));
        }
        finally
        {
            if (unexpected is not null) { await unexpected.DisposeAsync(); }
        }
        Assert.False(control.IsConnected);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"type\":null}")]
    [InlineData("{\"type\":\"\"}")]
    [InlineData("{\"type\":\"  \"}")]
    public void Issue5206_Commands_require_a_dispatch_type(string line)
    {
        Assert.Null(ControlMessage.Parse(line));
        ControlMessage valid = ControlMessage.Of("status", null, 12);
        Assert.Equal(valid, ControlMessage.Parse(valid.ToLine()));
    }
}
