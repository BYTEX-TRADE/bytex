using System.IO.Pipes;
using Bytex.Live.Control;
using Bytex.Live.Tests.Support;

namespace Bytex.Live.Tests;

// Why: a node that cannot open its control channel - the usual way is a second node started with the first one's
// name - has to say so and leave the machine alone. Asking again without a pause fills a core and the log.
public sealed class ControlChannelRetryTests
{
    /// <summary>Makes the channel impossible to open: the pipe is taken on Windows, the socket path is a folder elsewhere.</summary>
    private static IDisposable Occupy(string channel)
    {
        if (ControlTransport.UseNamedPipes)
        {
            return new NamedPipeServerStream(channel, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        }

        string path = ControlTransport.SocketPath(channel);
        Directory.CreateDirectory(path);
        return new Folder(path);
    }

    private sealed record Folder(string Path) : IDisposable
    {
        public void Dispose() => Directory.Delete(Path);
    }

    [Fact]
    public async Task A_channel_that_cannot_be_opened_is_reported_once_and_opened_when_it_is_free()
    {
        string channel = "ctl-" + Guid.NewGuid().ToString("N")[..8];
        using CapturingLoggerFactory logs = new();
        await using TradingNode node = new(new TradingNodeConfig());
        await using NodeControlServer server = new(channel, node, TimeSpan.Zero, logs);

        using (Occupy(channel))
        {
            server.Start();
            await logs.WaitForAsync(channel);
            await Task.Delay(TimeSpan.FromSeconds(1.5));
            Assert.Empty(logs.Take());
        }

        await using NodeControlClient host = await NodeControlClient.ConnectAsync(channel, TimeSpan.FromSeconds(15));
        using CancellationTokenSource limit = new(TimeSpan.FromSeconds(15));
        await foreach (ControlMessage message in host.ReadAsync(limit.Token))
        {
            Assert.Equal(ControlProtocol.Hello, message.Type);
            break;
        }
    }
}
