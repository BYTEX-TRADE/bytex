using Bytex.Core.Adapters;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Live.Tests.Support;

namespace Bytex.Live.Tests;

public sealed class LoopPostShutdownTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    private sealed class CountingSink : IDataClientSink, IExecutionClientSink
    {
        public int Count;

        public void OnData(IData data) => Interlocked.Increment(ref Count);
        public void OnInstrument(Instrument instrument) => Interlocked.Increment(ref Count);
        public void OnResponse(DataResponse response) => Interlocked.Increment(ref Count);
        public void OnConnected(ClientId clientId) => Interlocked.Increment(ref Count);
        public void OnDisconnected(ClientId clientId, string reason) => Interlocked.Increment(ref Count);
        public void OnSubscriptionFailed(ClientId clientId, SubscribeCommand command, string reason) => Interlocked.Increment(ref Count);
        public void OnOrderEvent(OrderEvent e) => Interlocked.Increment(ref Count);
        public void OnAccountState(AccountState state) => Interlocked.Increment(ref Count);
    }

    [Fact]
    public async Task Late_posts_and_dispatching_sink_callbacks_after_stop_or_dispose_are_dropped_without_throwing()
    {
        using LiveTradingRuntimeLoop loop = new();
        loop.Start();
        CountingSink inner = new();
        DispatchingDataSink dataSink = new(inner, loop);
        DispatchingExecutionSink execSink = new(inner, loop);
        await loop.StopAsync();

        ClientId clientId = new("BINANCE");
        CurrencyPair instrument = TestInstruments.BtcUsdt();
        QuoteTick quote = TestInstruments.Quote(instrument, 1m, 2m, UnixNanos.FromSeconds(1));

        int ran = 0;
        Exception? postError = Record.Exception(() => loop.Post(() => Interlocked.Increment(ref ran)));
        Exception? dataError = Record.Exception(() =>
        {
            dataSink.OnData(quote);
            dataSink.OnDisconnected(clientId, "late close");
        });
        Exception? execError = Record.Exception(() => execSink.OnDisconnected(clientId, "late close"));

        Assert.Null(postError);
        Assert.Null(dataError);
        Assert.Null(execError);
        Assert.Equal(0, ran);
        Assert.Equal(0, inner.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Blocked_backpressure_poster_unblocks_cleanly_without_throwing_when_loop_shuts_down(bool dispose)
    {
        using LiveTradingRuntimeLoop loop = new(capacity: 1);
        using ManualResetEventSlim busy = new();
        using ManualResetEventSlim release = new();
        loop.Start();
        int ran = 0;

        loop.Post(() =>
        {
            busy.Set();
            release.Wait(Limit);
        });
        Assert.True(busy.Wait(Limit));

        // Fill the single bounded slot.
        loop.Post(() => Interlocked.Increment(ref ran));
        Assert.Equal(1, loop.Pending);

        // Next post blocks waiting for space on a background socket/timer thread.
        Task blockedPost = Task.Run(() => loop.Post(() => Interlocked.Increment(ref ran)));
        Assert.NotSame(blockedPost, await Task.WhenAny(blockedPost, Task.Delay(TimeSpan.FromMilliseconds(150))));

        try
        {
            if (dispose)
            {
                loop.Dispose();
            }

            Task stop = loop.StopAsync(TimeSpan.Zero);
            Exception? error = await Record.ExceptionAsync(() => blockedPost.WaitAsync(Limit));
            Assert.Null(error);

            release.Set();
            await stop.WaitAsync(Limit);
            Assert.Equal(0, ran);
        }
        finally
        {
            release.Set();
        }
    }

    [Fact]
    public async Task Reentrant_post_on_loop_thread_after_abort_does_not_execute()
    {
        using LiveTradingRuntimeLoop loop = new();
        using ManualResetEventSlim entered = new();
        using ManualResetEventSlim aborted = new();
        loop.Start();
        int reentrantRan = 0;

        loop.Post(() =>
        {
            entered.Set();
            aborted.Wait(Limit);
            loop.Post(() => Interlocked.Increment(ref reentrantRan));
        });

        Assert.True(entered.Wait(Limit));
        loop.Dispose();
        aborted.Set();
        await loop.StopAsync(Limit);

        Assert.Equal(0, reentrantRan);
    }
}
