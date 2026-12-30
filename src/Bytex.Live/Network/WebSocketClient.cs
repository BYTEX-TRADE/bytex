using System.Diagnostics;
using System.Net.WebSockets;
using System.Text;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bytex.Live.Network;

public sealed record WebSocketClientConfig
{
    public required Uri Url { get; init; }

    /// <summary>
    /// When set, asked for the address before every connection attempt, the first one and each reconnection. For venues
    /// that hand out a short-lived connection token in the address; <see cref="Url"/> is then only a label.
    /// </summary>
    public Func<CancellationToken, Task<Uri>>? UrlProvider { get; init; }

    public TimeSpan ReconnectDelay { get; init; } = TimeSpan.FromSeconds(1);

    public TimeSpan MaxReconnectDelay { get; init; } = TimeSpan.FromSeconds(30);

    public int MaxReconnectAttempts { get; init; } = int.MaxValue;

    public TimeSpan PingInterval { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>Text to send as an application-level ping; null uses the WebSocket ping frame only.</summary>
    public string? PingMessage { get; init; }

    /// <summary>Optional rolling limit for successful application messages on this client.</summary>
    internal (int Capacity, TimeSpan Interval)? SendWindow { get; init; }
    /// <summary>
    /// How long the peer may stay silent before the connection is treated as dead and reopened. Null derives the
    /// deadline from <see cref="PingInterval"/> when <see cref="PingMessage"/> is set (see
    /// <see cref="EffectiveSilenceTimeout"/>); set <see cref="Timeout.InfiniteTimeSpan"/> to switch the watchdog
    /// off. It can also be set without a <see cref="PingMessage"/> for a stream that is known to be chatty.
    /// </summary>
    public TimeSpan? SilenceTimeout { get; init; }

    /// <summary>
    /// The silence deadline actually enforced, or null when no watchdog runs. A venue with an application-level
    /// ping answers it (a pong message), so on a healthy connection something arrives at least every
    /// <see cref="PingInterval"/>; three intervals of silence therefore means the peer is gone even though the
    /// socket still looks open, while tolerating a late or lost pong. The thirty-second floor keeps a short ping
    /// interval from turning scheduling jitter into a reconnection. Without a <see cref="PingMessage"/> there is
    /// no such guarantee - a private stream may legitimately say nothing for hours - so no deadline is derived
    /// and liveness is left to the protocol pong deadline (<see cref="EffectiveKeepAliveTimeout"/>).
    /// </summary>
    public TimeSpan? EffectiveSilenceTimeout =>
        SilenceTimeout is { } configured
            ? configured == Timeout.InfiniteTimeSpan ? null : configured
            : PingMessage is not null && PingInterval > TimeSpan.Zero && PingInterval != Timeout.InfiniteTimeSpan
                ? TimeSpan.FromTicks(Math.Max(SaturatingMultiply(PingInterval.Ticks, 3), TimeSpan.FromSeconds(30).Ticks))
                : null;

    /// <summary>
    /// The deadline for a protocol pong, applied as <c>ClientWebSocketOptions.KeepAliveTimeout</c>. It is only
    /// enforced when the protocol ping frame is the keepalive (<see cref="PingMessage"/> is null): venues that
    /// expect an application-level ping may not answer control frames at all, and aborting those connections for
    /// a missing protocol pong would break a healthy stream - their liveness is covered by
    /// <see cref="EffectiveSilenceTimeout"/> instead. Two intervals gives the peer a full interval to answer.
    /// </summary>
    public TimeSpan EffectiveKeepAliveTimeout =>
        PingMessage is null && PingInterval > TimeSpan.Zero && PingInterval != Timeout.InfiniteTimeSpan
            ? TimeSpan.FromTicks(SaturatingMultiply(PingInterval.Ticks, 2))
            : Timeout.InfiniteTimeSpan;

    // An absurd PingInterval (near TimeSpan.MaxValue) must saturate, not overflow into a negative
    // deadline that would reconnect a healthy socket immediately.
    private static long SaturatingMultiply(long ticks, long factor) =>
        ticks > long.MaxValue / factor ? long.MaxValue : ticks * factor;

    public int ReceiveBufferSize { get; init; } = 64 * 1024;

    public IReadOnlyDictionary<string, string> Headers { get; init; } = new Dictionary<string, string>();
}

/// <summary>
/// WebSocket connection with automatic reconnection, outbound queue, and text/binary handlers.
/// </summary>
public sealed class WebSocketClient : IAsyncDisposable
{
    /// <summary>How long to let a close handshake settle before the socket is dropped.</summary>
    private static readonly TimeSpan CloseSettle = TimeSpan.FromMilliseconds(200);
    private readonly WebSocketClientConfig _config;
    private readonly ILogger _log;
    private readonly Channel<(byte[] Payload, WebSocketMessageType Type)> _outbound = Channel.CreateUnbounded<(byte[], WebSocketMessageType)>();
    private readonly Queue<long>? _completedSends;
    private readonly SemaphoreSlim _connectGate = new(1, 1);
    private ClientWebSocket? _socket;
    private CancellationTokenSource? _cts;
    private Task? _receiveLoop;
    private Task? _sendLoop;
    private Task? _pingLoop;
    private Task? _watchdogLoop;
    private int _reconnectAttempts;
    private bool _disposed;

    /// <summary>When the peer last said anything, in <see cref="DateTimeOffset.UtcNow"/> ticks; read by the watchdog.</summary>
    private long _lastReceivedTicks = DateTimeOffset.UtcNow.UtcTicks;

    /// <summary>The socket the watchdog has already aborted, so one dead connection is only aborted once.</summary>
    private ClientWebSocket? _watchdogAborted;

    public WebSocketClient(WebSocketClientConfig config, ILogger? logger = null)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(config.ReceiveBufferSize, nameof(config.ReceiveBufferSize));
        ArgumentOutOfRangeException.ThrowIfNegative(config.MaxReconnectAttempts, nameof(config.MaxReconnectAttempts));
        ArgumentOutOfRangeException.ThrowIfLessThan(config.ReconnectDelay, TimeSpan.Zero, nameof(config.ReconnectDelay));
        ArgumentOutOfRangeException.ThrowIfLessThan(config.MaxReconnectDelay, TimeSpan.Zero, nameof(config.MaxReconnectDelay));
        // Leave room for the reconnect jitter when scheduling the timer.
        ArgumentOutOfRangeException.ThrowIfGreaterThan(config.MaxReconnectDelay, TimeSpan.FromMilliseconds(uint.MaxValue - 251L), nameof(config.MaxReconnectDelay));
        if (config.SendWindow is { } window)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(window.Capacity, nameof(config.SendWindow));
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(window.Interval, TimeSpan.Zero, nameof(config.SendWindow));
            ArgumentOutOfRangeException.ThrowIfGreaterThan(window.Interval, TimeSpan.FromMilliseconds(uint.MaxValue - 1L), nameof(config.SendWindow));
            _completedSends = new();
        }
        if (_config.SilenceTimeout is { } silence && silence != Timeout.InfiniteTimeSpan && silence <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(config), silence, "SilenceTimeout must be positive, or Timeout.InfiniteTimeSpan to disable the watchdog.");
        }

        _log = logger ?? NullLogger.Instance;
    }

    public bool IsConnected => _socket?.State == WebSocketState.Open;

    public Uri Url => _config.Url;

    private static string LogUrl(Uri url) => url.GetComponents(UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.UriEscaped);

    /// <summary>Invoked for every text message.</summary>
    public Func<string, Task>? OnText { get; set; }

    /// <summary>Invoked for every binary message.</summary>
    public Func<byte[], Task>? OnBinary { get; set; }

    /// <summary>Invoked after each successful connection (including reconnections); use it to resubscribe.</summary>
    public Func<bool, Task>? OnConnected { get; set; }

    /// <summary>Invoked when the connection drops; the argument is the reason.</summary>
    public Func<string, Task>? OnDisconnected { get; set; }

    public async Task ConnectAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _connectGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (IsConnected)
            {
                return;
            }

            _cts?.Cancel();
            if (_sendLoop is not null) { await _sendLoop.ConfigureAwait(false); }
            _cts?.Dispose();
            _cts = new CancellationTokenSource();
            CancellationToken lifetime = _cts.Token;
            using (CancellationTokenSource attempt = CancellationTokenSource.CreateLinkedTokenSource(lifetime, ct))
            {
                await OpenSocketAsync(attempt.Token, isReconnect: false).ConfigureAwait(false);
            }
            _receiveLoop = Task.Run(() => ReceiveLoopAsync(lifetime), CancellationToken.None);
            _sendLoop = Task.Run(() => SendLoopAsync(lifetime), CancellationToken.None);
            _pingLoop = Task.Run(() => PingLoopAsync(lifetime), CancellationToken.None);
            _watchdogLoop = Task.Run(() => WatchdogLoopAsync(lifetime), CancellationToken.None);
        }
        finally
        {
            _connectGate.Release();
        }
    }

    private async Task OpenSocketAsync(CancellationToken ct, bool isReconnect)
    {
        ClientWebSocket socket = new();
        try
        {
            foreach ((string key, string value) in _config.Headers)
            {
                socket.Options.SetRequestHeader(key, value);
            }

            socket.Options.KeepAliveInterval = _config.PingInterval <= TimeSpan.Zero ? Timeout.InfiniteTimeSpan : _config.PingInterval;
            // Without a timeout the runtime sends ping frames but never requires a pong, so a half-open connection
            // (a dropped NAT mapping, a venue-side half-close) stays "open" forever. The deadline is only set where
            // the protocol ping is the keepalive; see WebSocketClientConfig.EffectiveKeepAliveTimeout.
            socket.Options.KeepAliveTimeout = _config.EffectiveKeepAliveTimeout;
            Uri url = _config.UrlProvider is { } provider ? await provider(ct).ConfigureAwait(false) : _config.Url;
            await socket.ConnectAsync(url, ct).ConfigureAwait(false);
            // Stamped before the socket is published, so the watchdog never judges a fresh connection by the
            // silence that killed its predecessor.
            NoteReceived();
            _socket = socket;
            // Without the query: it may carry a connection token.
            _log.LogInformation("WebSocket connected to {Url}", LogUrl(url));
            if (OnConnected is { } handler)
            {
                await handler(isReconnect).ConfigureAwait(false);
            }

            ct.ThrowIfCancellationRequested();
            _reconnectAttempts = 0;
        }
        catch
        {
            Interlocked.CompareExchange(ref _socket, null, socket);
            socket.Dispose();
            throw;
        }
    }

    public async Task DisconnectAsync()
    {
        _cts?.Cancel();
        if (_socket is { State: WebSocketState.Open } socket)
        {
            try
            {
                using CancellationTokenSource closeCts = new(TimeSpan.FromSeconds(3));
                await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "client disconnect", closeCts.Token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is WebSocketException or OperationCanceledException or ObjectDisposedException)
            {
                // Closing a dropped socket is best effort.
            }
        }

        _socket?.Dispose();
        _socket = null;
    }

    public void SendText(string text) => _outbound.Writer.TryWrite((Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text));

    public void SendBinary(byte[] payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        _outbound.Writer.TryWrite(((byte[])payload.Clone(), WebSocketMessageType.Binary));
    }

    private Task SendLoopAsync(CancellationToken ct) => DrainAsync(_outbound.Reader, SendFrameAsync, ct);

    private async Task<bool> SendFrameAsync(byte[] payload, WebSocketMessageType type, CancellationToken ct)
    {
        if (_socket is not { State: WebSocketState.Open } socket) { return false; }
        await socket.SendAsync(payload, type, endOfMessage: true, ct).ConfigureAwait(false);
        return true;
    }

    // The single sender owns this window across reconnects. A paused writer can
    // accumulate several batches even when the producer spaces them correctly.
    private static async ValueTask WaitForSendSlotAsync(Queue<long> completed, int capacity, TimeSpan interval, CancellationToken ct)
    {
        while (completed.Count >= capacity)
        {
            TimeSpan remaining = interval - Stopwatch.GetElapsedTime(completed.Peek());
            if (remaining <= TimeSpan.Zero)
            {
                completed.Dequeue();
                continue;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(Math.Ceiling(remaining.TotalMilliseconds)), ct).ConfigureAwait(false);
        }
    }

    internal async Task DrainAsync(ChannelReader<(byte[] Payload, WebSocketMessageType Type)> outgoing,
        Func<byte[], WebSocketMessageType, CancellationToken, Task<bool>> send, CancellationToken ct)
    {
        try
        {
            // The single sender owns the head until the socket accepts it.
            // A disconnect must not rotate it behind the next subscription.
            while (await outgoing.WaitToReadAsync(ct).ConfigureAwait(false))
            {
                ct.ThrowIfCancellationRequested();
                if (!outgoing.TryPeek(out var frame)) { continue; }
                if (_completedSends is { } completed && _config.SendWindow is { } window)
                {
                    await WaitForSendSlotAsync(completed, window.Capacity, window.Interval, ct).ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();
                }
                try
                {
                    if (await send(frame.Payload, frame.Type, ct).ConfigureAwait(false))
                    {
                        // Charge the completed write, including time spent stalled inside SendAsync.
                        _completedSends?.Enqueue(Stopwatch.GetTimestamp());
                        outgoing.TryRead(out _);
                        continue;
                    }
                }
                catch (Exception e) when (e is WebSocketException or InvalidOperationException or IOException
                    || e is OperationCanceledException && !ct.IsCancellationRequested)
                {
                    _log.LogWarning(e, "WebSocket send interrupted, retaining the frame for retry");
                }

                await Task.Delay(CloseSettle, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
    }

    private async Task PingLoopAsync(CancellationToken ct)
    {
        if (_config.PingMessage is null || _config.PingInterval <= TimeSpan.Zero)
        {
            return;
        }

        try
        {
            using PeriodicTimer timer = new(_config.PingInterval);
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                if (IsConnected)
                {
                    SendText(_config.PingMessage);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void NoteReceived() => Interlocked.Exchange(ref _lastReceivedTicks, DateTimeOffset.UtcNow.UtcTicks);

    /// <summary>
    /// Aborts a connection the peer has gone silent on. A half-open socket never errors and never delivers, so
    /// without this the receive loop blocks forever, <see cref="IsConnected"/> stays true and no reconnection
    /// ever starts; aborting surfaces through the receive loop as an ordinary disconnect, which is what reports
    /// <see cref="OnDisconnected"/> and drives the existing reconnect path.
    /// </summary>
    private async Task WatchdogLoopAsync(CancellationToken ct)
    {
        if (_config.EffectiveSilenceTimeout is not { } silence)
        {
            return;
        }

        // Checked often enough that detection lags the deadline by seconds at most, rarely enough to cost
        // nothing next to a deadline measured in tens of seconds.
        TimeSpan check = TimeSpan.FromTicks(Math.Clamp(silence.Ticks / 10, TimeSpan.FromMilliseconds(10).Ticks, TimeSpan.FromSeconds(5).Ticks));
        try
        {
            using PeriodicTimer timer = new(check);
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                ClientWebSocket? socket = _socket;
                if (socket is not { State: WebSocketState.Open } || ReferenceEquals(socket, _watchdogAborted))
                {
                    continue;
                }

                TimeSpan quiet = DateTimeOffset.UtcNow - new DateTimeOffset(Interlocked.Read(ref _lastReceivedTicks), TimeSpan.Zero);
                if (quiet > silence)
                {
                    _watchdogAborted = socket;
                    _log.LogWarning(
                        "WebSocket {Url} silent for {Quiet} (deadline {Silence}); treating the connection as dead and reconnecting",
                        _config.Url,
                        quiet,
                        silence);
                    socket.Abort();
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task ReceiveLoopAsync(CancellationToken ct)
    {
        byte[] buffer = new byte[_config.ReceiveBufferSize];
        using MemoryStream accumulator = new();
        while (!ct.IsCancellationRequested)
        {
            ClientWebSocket? socket = _socket;
            if (socket is null)
            {
                // Reconnect runs inline. No socket here means the attempt budget ran out.
                return;
            }

            try
            {
                WebSocketReceiveResult result;
                accumulator.SetLength(0);
                do
                {
                    result = await socket.ReceiveAsync(buffer, ct).ConfigureAwait(false);
                    NoteReceived();
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        throw new WebSocketException($"Server closed connection: {result.CloseStatus} {result.CloseStatusDescription}");
                    }

                    accumulator.Write(buffer, 0, result.Count);
                }
                while (!result.EndOfMessage);

                try
                {
                    byte[] payload = accumulator.ToArray();
                    if (result.MessageType == WebSocketMessageType.Text)
                    {
                        if (OnText is { } onText)
                        {
                            await onText(Encoding.UTF8.GetString(payload)).ConfigureAwait(false);
                        }
                    }
                    else if (OnBinary is { } onBinary)
                    {
                        await onBinary(payload).ConfigureAwait(false);
                    }
                }
                catch (Exception e) when (!ct.IsCancellationRequested)
                {
                    _log.LogError(e, "WebSocket message handler failed");
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e) when (e is WebSocketException or IOException or ObjectDisposedException
                // Aborting the socket - which is how the watchdog and the pong deadline kill a half-open
                // connection - cancels the pending receive rather than faulting it. That cancellation is a
                // disconnect to recover from, not a shutdown: our own token is checked above.
                || (e is OperationCanceledException && socket.State != WebSocketState.Open))
            {
                if (ct.IsCancellationRequested) { return; }
                _log.LogWarning("WebSocket {Url} disconnected ({Failure})", LogUrl(_config.Url), e.GetType().Name);
                if (OnDisconnected is { } onDisconnected)
                {
                    try
                    {
                        await onDisconnected(e.GetType().Name).ConfigureAwait(false);
                    }
                    catch (Exception callbackError)
                    {
                        _log.LogError(callbackError, "WebSocket disconnect handler failed");
                    }
                }

                await ReconnectAsync(socket, ct).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                _log.LogError(e, "WebSocket handler threw; continuing");
            }
        }
    }

    private async Task ReconnectAsync(ClientWebSocket failed, CancellationToken ct)
    {
        // A disconnect handler can open a replacement before returning or throwing.
        // This receive loop owns only the socket on which its read failed.
        ClientWebSocket? current = Interlocked.CompareExchange(ref _socket, null, failed);
        failed.Dispose();
        if (!ReferenceEquals(current, failed)) { return; }

        while (!ct.IsCancellationRequested && _reconnectAttempts < _config.MaxReconnectAttempts)
        {
            _reconnectAttempts++;
            double backoff = _config.ReconnectDelay <= TimeSpan.Zero
                ? 0
                : _config.ReconnectDelay.TotalMilliseconds * Math.Pow(2, _reconnectAttempts - 1);
            TimeSpan delay = TimeSpan.FromMilliseconds(Math.Min(backoff, _config.MaxReconnectDelay.TotalMilliseconds) + Random.Shared.Next(0, 250));
            _log.LogInformation("Reconnecting to {Url} in {Delay} (attempt {Attempt})", LogUrl(_config.Url), delay, _reconnectAttempts);
            try
            {
                await Task.Delay(delay, ct).ConfigureAwait(false);
                await OpenSocketAsync(ct, isReconnect: true).ConfigureAwait(false);
                return;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e)
            {
                _log.LogWarning("Reconnect attempt {Attempt} failed ({Failure})", _reconnectAttempts, e.GetType().Name);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await DisconnectAsync().ConfigureAwait(false);
        _outbound.Writer.TryComplete();
        _cts?.Dispose();
        _connectGate.Dispose();
    }
}
