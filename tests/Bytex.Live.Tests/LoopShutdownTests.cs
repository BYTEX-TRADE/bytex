namespace Bytex.Live.Tests;

public sealed class LoopShutdownTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Abrupt_shutdown_cancels_pending_and_waiting_invocations_before_the_active_action_exits(bool dispose)
    {
        using LiveTradingRuntimeLoop loop = new(capacity: 2);
        using ManualResetEventSlim busy = new();
        using ManualResetEventSlim release = new();
        loop.Start();
        int ran = 0;
        loop.Post(() => { busy.Set(); release.Wait(Limit); });
        Assert.True(busy.Wait(Limit));
        try
        {
            Task action = loop.InvokeAsync(() => { ran++; });
            Task<int> value = loop.InvokeAsync(() => ++ran);
            Task<int> waiting = loop.InvokeAsync(() => ++ran);
            if (dispose) { loop.Dispose(); loop.Dispose(); }
            Task stop = loop.StopAsync(TimeSpan.Zero);
            foreach (Task invocation in new[] { action, value, waiting, loop.InvokeAsync(() => ++ran) })
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => invocation.WaitAsync(Limit));
                Assert.True(invocation.IsCanceled);
            }
            // The drain timeout bounds StopAsync even while the active action is still running.
            await stop.WaitAsync(Limit);
            release.Set();
            Assert.Equal(0, ran);
            Assert.Equal(0, loop.Pending);
        }
        finally { release.Set(); }
    }

    [Fact]
    public async Task StopAsync_timeout_is_not_extended_by_a_hanging_active_callback()
    {
        using LiveTradingRuntimeLoop loop = new();
        using ManualResetEventSlim busy = new();
        using ManualResetEventSlim release = new();
        loop.Start();
        loop.Post(() => { busy.Set(); release.Wait(Limit); });
        Assert.True(busy.Wait(Limit));
        try
        {
            // Before the fix this awaited the loop thread without bound after the
            // 100 ms drain timeout, so it only returned once the callback exited.
            await loop.StopAsync(TimeSpan.FromMilliseconds(100)).WaitAsync(TimeSpan.FromSeconds(2));
        }
        finally { release.Set(); }
    }

    [Fact]
    public async Task Inline_invocation_returns_a_faulted_task_and_never_throws_into_the_outer_action()
    {
        using LiveTradingRuntimeLoop loop = new();
        loop.Start();
        Task? inner = null;
        await loop.InvokeAsync(() =>
        {
            inner = loop.InvokeAsync(() => throw new InvalidOperationException("inline"));
        }).WaitAsync(Limit);
        Assert.True(inner!.IsFaulted);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => inner);
        Assert.Equal("inline", error.Message);
        await loop.StopAsync();
    }

    [Fact]
    public async Task Disposal_before_start_releases_pending_work()
    {
        using LiveTradingRuntimeLoop loop = new();
        Task queued = loop.InvokeAsync(() => 1);
        loop.Dispose();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queued.WaitAsync(Limit));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => loop.InvokeAsync(() => 2).WaitAsync(Limit));
    }
}
