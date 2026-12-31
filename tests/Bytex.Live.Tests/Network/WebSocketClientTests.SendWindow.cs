using System.Diagnostics;
using System.Net.WebSockets;
using System.Threading.Channels;
using Bytex.Live.Network;

namespace Bytex.Live.Tests.Network;

public sealed partial class WebSocketClientTests
{
    [Fact]
    public async Task Issue5595_A_stalled_sender_cannot_flush_two_subscription_windows_at_once()
    {
        await using WebSocketClient client = new(new WebSocketClientConfig
        {
            Url = new Uri("ws://127.0.0.1/stream"),
            SendWindow = (4, TimeSpan.FromMilliseconds(1100)),
        });
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(30));
        var queue = Channel.CreateUnbounded<(byte[], WebSocketMessageType)>();
        var producer = new RateLimiter(4, TimeSpan.FromMilliseconds(1100));
        var blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        List<(byte Id, long Completed)> frames = [];
        async Task<bool> SendAsync(byte[] payload, WebSocketMessageType type, CancellationToken ct)
        {
            if (payload[0] == 0)
            {
                blocked.SetResult();
                await release.Task.WaitAsync(ct);
            }
            frames.Add((payload[0], Stopwatch.GetTimestamp()));
            return true;
        }

        // Two legal waves at the producer. No frame has completed while the socket is blocked.
        await producer.WaitAsync(4, deadline.Token);
        for (byte id = 0; id < 4; id++) { Assert.True(queue.Writer.TryWrite(([id], WebSocketMessageType.Text))); }
        var drain = client.DrainAsync(queue.Reader, SendAsync, deadline.Token);
        await blocked.Task.WaitAsync(deadline.Token);
        await producer.WaitAsync(4, deadline.Token);
        Assert.Empty(frames);
        for (byte id = 4; id < 8; id++) { Assert.True(queue.Writer.TryWrite(([id], WebSocketMessageType.Text))); }
        queue.Writer.Complete();
        release.SetResult();
        await drain.WaitAsync(deadline.Token);

        Assert.Equal(Enumerable.Range(0, 8), frames.Select(f => (int)f.Id));
        for (int i = 5; i < frames.Count; i++)
        {
            var elapsed = Stopwatch.GetElapsedTime(frames[i - 5].Completed, frames[i].Completed);
            Assert.True(elapsed >= TimeSpan.FromSeconds(1), $"Six sends completed within {elapsed.TotalMilliseconds:F1} ms after a stall.");
        }
    }

    [Fact]
    public async Task Issue5595_Cancellation_while_waiting_preserves_the_next_frame()
    {
        await using WebSocketClient client = new(new WebSocketClientConfig
        {
            Url = new Uri("ws://127.0.0.1/stream"),
            SendWindow = (1, TimeSpan.FromMinutes(1)),
        });
        var queue = Channel.CreateUnbounded<(byte[], WebSocketMessageType)>();
        Assert.True(queue.Writer.TryWrite(([1], WebSocketMessageType.Text)));
        Assert.True(queue.Writer.TryWrite(([2], WebSocketMessageType.Text)));
        queue.Writer.Complete();
        using CancellationTokenSource stop = new();
        List<byte> accepted = [];
        var drain = client.DrainAsync(queue.Reader, (payload, _, _) =>
        {
            accepted.Add(payload[0]);
            return Task.FromResult(true);
        }, stop.Token);

        // A completed callback is synchronous. The second send must be waiting for its slot.
        Assert.False(drain.IsCompleted);
        stop.Cancel();
        await drain.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(new byte[] { 1 }, accepted);
        Assert.True(queue.Reader.TryRead(out var pending));
        Assert.Equal(2, pending.Item1[0]);
    }

    [Fact]
    public async Task Issue5595_A_failed_send_does_not_consume_a_slot_or_advance_the_queue()
    {
        await using WebSocketClient client = new(new WebSocketClientConfig
        {
            Url = new Uri("ws://127.0.0.1/stream"),
            SendWindow = (2, TimeSpan.FromMinutes(1)),
        });
        var queue = Channel.CreateUnbounded<(byte[], WebSocketMessageType)>();
        Assert.True(queue.Writer.TryWrite(([1], WebSocketMessageType.Text)));
        Assert.True(queue.Writer.TryWrite(([2], WebSocketMessageType.Text)));
        queue.Writer.Complete();
        List<byte> attempts = [];
        using CancellationTokenSource stop = new(TimeSpan.FromSeconds(10));
        await client.DrainAsync(queue.Reader, (payload, _, _) =>
        {
            attempts.Add(payload[0]);
            return Task.FromResult(attempts.Count != 1);
        }, stop.Token);
        Assert.Equal(new byte[] { 1, 1, 2 }, attempts);
        Assert.True(queue.Reader.Completion.IsCompletedSuccessfully);
    }
}
