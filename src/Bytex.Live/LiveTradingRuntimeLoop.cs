using System.Threading.Channels;
using Bytex.Core.Adapters;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bytex.Live;

/// <summary>
/// Runs the tradingRuntime on a dedicated thread fed by a bounded queue. Everything that enters from I/O or timers is posted here.
/// </summary>
public sealed class LiveTradingRuntimeLoop : IDisposable
{
    /// <summary>How many messages the loop's queue holds when the caller names no capacity.</summary>
    public const int DefaultCapacity = 100_000;

    /// <summary>How long a stop waits for the queue to drain before the loop is cancelled outright.</summary>
    public static readonly TimeSpan DefaultDrainTimeout = TimeSpan.FromSeconds(10);

    private readonly record struct Work(Action Run, Action? Cancel);
    private readonly Channel<Work> _queue;
    private readonly ILogger _log;
    private readonly Thread _thread;
    private readonly TaskCompletionSource _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private volatile bool _aborted;
    private int _started;

    public LiveTradingRuntimeLoop(int capacity = DefaultCapacity, ILoggerFactory? loggerFactory = null, string threadName = "bytex-tradingRuntime")
    {
        // Shutdown can take discarded work off the queue while the loop finishes an active callback.
        _queue = Channel.CreateBounded<Work>(new BoundedChannelOptions(capacity) { FullMode = BoundedChannelFullMode.Wait });
        _log = loggerFactory?.CreateLogger<LiveTradingRuntimeLoop>() ?? NullLogger<LiveTradingRuntimeLoop>.Instance;
        _thread = new Thread(Run) { Name = threadName, IsBackground = true };
    }

    public int ManagedThreadId => _thread.ManagedThreadId;

    public bool IsOnLoopThread => Thread.CurrentThread.ManagedThreadId == _thread.ManagedThreadId;

    public long Processed { get; private set; }

    public int Pending => _queue.Reader.Count;

    public void Start()
    {
        if (_aborted || Volatile.Read(ref _started) == 2)
        {
            throw new InvalidOperationException("The trading runtime loop has already stopped.");
        }
        if (Interlocked.CompareExchange(ref _started, 1, 0) == 0) { _thread.Start(); }
    }

    /// <summary>
    /// Queues an action for the tradingRuntime thread, blocking the caller when the queue is full (back-pressure).
    /// </summary>
    public void Post(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (IsOnLoopThread)
        {
            action();
            return;
        }

        Work work = new(action, null);
        if (!_queue.Writer.TryWrite(work))
        {
            try { _queue.Writer.WriteAsync(work).AsTask().GetAwaiter().GetResult(); }
            catch (ChannelClosedException)
            {
                // In-flight transport callbacks can outlive Disconnect. Never run one on the adapter thread.
                _log.LogDebug("Ignored a callback after the trading runtime loop closed.");
            }
        }
    }

    /// <summary>
    /// Queues an action and returns a task that completes when it has run.
    /// </summary>
    public Task InvokeAsync(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        return InvokeAsync(() => { action(); return true; });
    }

    public Task<T> InvokeAsync<T>(Func<T> func)
    {
        ArgumentNullException.ThrowIfNull(func);
        TaskCompletionSource<T> tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        void Execute()
        {
            try
            {
                tcs.TrySetResult(func());
            }
            catch (Exception e)
            {
                tcs.TrySetException(e);
            }
        }

        if (_aborted) { tcs.TrySetCanceled(); }
        else if (IsOnLoopThread) { Execute(); }
        else
        {
            Work work = new(Execute, () => tcs.TrySetCanceled());
            if (!_queue.Writer.TryWrite(work)) { return WaitForSpaceAsync(work, tcs); }
        }
        return tcs.Task;
    }

    private async Task<T> WaitForSpaceAsync<T>(Work work, TaskCompletionSource<T> completion)
    {
        try { await _queue.Writer.WriteAsync(work).ConfigureAwait(false); }
        catch (ChannelClosedException) { completion.TrySetCanceled(); }
        return await completion.Task.ConfigureAwait(false);
    }

    private void Run()
    {
        try
        {
            while (_queue.Reader.WaitToReadAsync().AsTask().GetAwaiter().GetResult())
            {
                if (!_queue.Reader.TryRead(out Work work)) { continue; }
                if (_aborted)
                {
                    work.Cancel?.Invoke();
                    continue;
                }

                try
                {
                    work.Run();
                }
                catch (Exception e)
                {
                    _log.LogError(e, "Unhandled exception on the tradingRuntime thread");
                }

                Processed++;
            }
        }
        finally
        {
            AbortPending();
            _stopped.TrySetResult();
        }
    }

    /// <summary>
    /// Drains remaining work and stops the thread.
    /// </summary>
    public async Task StopAsync(TimeSpan? timeout = null)
    {
        TimeSpan limit = timeout ?? DefaultDrainTimeout;
        if ((limit < TimeSpan.Zero && limit != Timeout.InfiniteTimeSpan) || limit.TotalMilliseconds > uint.MaxValue - 1d)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout));
        }

        if (Interlocked.Exchange(ref _started, 2) == 0)
        {
            AbortPending();
            _stopped.TrySetResult();
            return;
        }

        _queue.Writer.TryComplete();
        Task wait = _stopped.Task;
        if (await Task.WhenAny(wait, Task.Delay(limit)).ConfigureAwait(false) != wait)
        {
            _log.LogWarning("TradingRuntime loop did not drain in time; cancelling");
            AbortPending();
            await wait.ConfigureAwait(false);
        }
    }

    private void AbortPending()
    {
        _aborted = true;
        _queue.Writer.TryComplete();
        while (_queue.Reader.TryRead(out Work work)) { work.Cancel?.Invoke(); }
    }

    public void Dispose() => AbortPending();
}

/// <summary>
/// Marshals data client callbacks onto the tradingRuntime thread.
/// </summary>
public sealed class DispatchingDataSink : IDataClientSink
{
    private readonly IDataClientSink _inner;
    private readonly LiveTradingRuntimeLoop _loop;

    public DispatchingDataSink(IDataClientSink inner, LiveTradingRuntimeLoop loop)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _loop = loop ?? throw new ArgumentNullException(nameof(loop));
    }

    public void OnData(IData data) => _loop.Post(() => _inner.OnData(data));

    public void OnInstrument(Instrument instrument) => _loop.Post(() => _inner.OnInstrument(instrument));

    public void OnResponse(DataResponse response) => _loop.Post(() => _inner.OnResponse(response));

    public void OnConnected(ClientId clientId) => _loop.Post(() => _inner.OnConnected(clientId));

    public void OnDisconnected(ClientId clientId, string reason) => _loop.Post(() => _inner.OnDisconnected(clientId, reason));

    public void OnSubscriptionFailed(ClientId clientId, SubscribeCommand command, string reason) => _loop.Post(() => _inner.OnSubscriptionFailed(clientId, command, reason));
}

/// <summary>
/// Marshals execution client callbacks onto the tradingRuntime thread.
/// </summary>
public sealed class DispatchingExecutionSink : IExecutionClientSink
{
    private readonly IExecutionClientSink _inner;
    private readonly LiveTradingRuntimeLoop _loop;

    public DispatchingExecutionSink(IExecutionClientSink inner, LiveTradingRuntimeLoop loop)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _loop = loop ?? throw new ArgumentNullException(nameof(loop));
    }

    public void OnOrderEvent(OrderEvent e) => _loop.Post(() => _inner.OnOrderEvent(e));

    public void OnAccountState(AccountState state) => _loop.Post(() => _inner.OnAccountState(state));

    public void OnConnected(ClientId clientId) => _loop.Post(() => _inner.OnConnected(clientId));

    public void OnDisconnected(ClientId clientId, string reason) => _loop.Post(() => _inner.OnDisconnected(clientId, reason));
}
