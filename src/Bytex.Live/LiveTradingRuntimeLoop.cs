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

    private readonly record struct WorkItem(Action Work, Action? Cancel);

    private readonly Channel<WorkItem> _queue;
    private readonly ILogger _log;
    private readonly Thread _thread;
    private readonly CancellationTokenSource _cts = new();
    private readonly TaskCompletionSource _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly object _lifecycleGate = new();
    private bool _started;
    private bool _running;
    private bool _disposed;
    private bool _ctsDisposed;

    public LiveTradingRuntimeLoop(int capacity = DefaultCapacity, ILoggerFactory? loggerFactory = null, string threadName = "bytex-tradingRuntime")
    {
        _queue = Channel.CreateBounded<WorkItem>(new BoundedChannelOptions(capacity) { SingleReader = true, SingleWriter = false, FullMode = BoundedChannelFullMode.Wait });
        _log = loggerFactory?.CreateLogger<LiveTradingRuntimeLoop>() ?? NullLogger<LiveTradingRuntimeLoop>.Instance;
        _thread = new Thread(Run) { Name = threadName, IsBackground = true };
    }

    public int ManagedThreadId => _thread.ManagedThreadId;

    public bool IsOnLoopThread => Thread.CurrentThread.ManagedThreadId == _thread.ManagedThreadId;

    public long Processed { get; private set; }

    public int Pending => _queue.Reader.Count;

    public void Start()
    {
        lock (_lifecycleGate)
        {
            if (_started || _disposed)
            {
                return;
            }

            _started = true;
            _running = true;
        }

        _thread.Start();
    }

    /// <summary>
    /// Queues an action for the tradingRuntime thread, blocking the caller when the queue is full (back-pressure).
    /// </summary>
    public void Post(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        Enqueue(new WorkItem(action, null));
    }

    /// <summary>
    /// Queues an action and returns a task that completes when it has run.
    /// </summary>
    public Task InvokeAsync(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (IsOnLoopThread)
        {
            try
            {
                action();
                return Task.CompletedTask;
            }
            catch (Exception e)
            {
                return Task.FromException(e);
            }
        }

        TaskCompletionSource tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Enqueue(new WorkItem(
            () =>
            {
                try
                {
                    action();
                    tcs.TrySetResult();
                }
                catch (Exception e)
                {
                    tcs.TrySetException(e);
                }
            },
            () => tcs.TrySetCanceled()));
        return tcs.Task;
    }

    public Task<T> InvokeAsync<T>(Func<T> func)
    {
        ArgumentNullException.ThrowIfNull(func);
        TaskCompletionSource<T> tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Enqueue(new WorkItem(
            () =>
            {
                try
                {
                    tcs.TrySetResult(func());
                }
                catch (Exception e)
                {
                    tcs.TrySetException(e);
                }
            },
            () => tcs.TrySetCanceled()));
        return tcs.Task;
    }

    private void Enqueue(WorkItem item)
    {
        if (IsOnLoopThread)
        {
            item.Work();
            return;
        }

        if (_queue.Writer.TryWrite(item))
        {
            return;
        }

        try
        {
            _queue.Writer.WriteAsync(item).AsTask().GetAwaiter().GetResult();
        }
        catch (ChannelClosedException) when (item.Cancel is not null)
        {
            item.Cancel();
        }
    }

    private void Run()
    {
        CancellationToken token = _cts.Token;
        try
        {
            while (!token.IsCancellationRequested)
            {
                WorkItem item;
                try
                {
                    if (!_queue.Reader.TryRead(out item))
                    {
                        if (!_queue.Reader.WaitToReadAsync(token).AsTask().GetAwaiter().GetResult())
                        {
                            break;
                        }

                        continue;
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                try
                {
                    item.Work();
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
            _queue.Writer.TryComplete();
            DrainCanceled();
            lock (_lifecycleGate)
            {
                _running = false;
                if (_disposed && !_ctsDisposed)
                {
                    _ctsDisposed = true;
                    _cts.Dispose();
                }
            }

            _stopped.TrySetResult();
        }
    }

    /// <summary>
    /// Drains remaining work and stops the thread.
    /// </summary>
    public async Task StopAsync(TimeSpan? timeout = null)
    {
        bool started;
        lock (_lifecycleGate)
        {
            started = _started;
        }

        if (!started)
        {
            _queue.Writer.TryComplete();
            DrainCanceled();
            return;
        }

        _queue.Writer.TryComplete();
        Task wait = _stopped.Task;
        if (await Task.WhenAny(wait, Task.Delay(timeout ?? DefaultDrainTimeout)).ConfigureAwait(false) != wait)
        {
            _log.LogWarning("TradingRuntime loop did not drain in time; cancelling");
            CancelLoop();
            await wait.ConfigureAwait(false);
        }
    }

    public void Dispose()
    {
        bool drainNow = false;
        lock (_lifecycleGate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (!_ctsDisposed)
            {
                _cts.Cancel();
            }

            _queue.Writer.TryComplete();
            if (!_running && !_ctsDisposed)
            {
                _ctsDisposed = true;
                _cts.Dispose();
                drainNow = true;
            }
        }

        if (drainNow)
        {
            DrainCanceled();
        }
    }

    private void CancelLoop()
    {
        lock (_lifecycleGate)
        {
            if (!_ctsDisposed)
            {
                _cts.Cancel();
            }
        }
    }

    private void DrainCanceled()
    {
        while (_queue.Reader.TryRead(out WorkItem remaining))
        {
            remaining.Cancel?.Invoke();
        }
    }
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
