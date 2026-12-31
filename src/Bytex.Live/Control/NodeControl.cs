using System.IO.Pipes;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Bytex.Core.Adapters;
using Bytex.Core.Model;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Engines;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Serialization;
using Bytex.Core.Trading;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bytex.Live.Control;

/// <summary>
/// The node control protocol (design note 0009): newline-delimited JSON over a named pipe (Windows) or a Unix domain socket.
/// A node reports status and events; a host may ask it to stop, cancel all orders, flatten, report status, or send a view:
/// what each strategy holds and waits for, the last prices and the account balances.
/// No credential, configuration, or document ever crosses the channel.
/// </summary>
public static class ControlProtocol
{
    public const string Hello = "hello";
    public const string Heartbeat = "heartbeat";
    public const string Event = "event";
    public const string Status = "status";
    public const string Bye = "bye";
    public const string View = "view";
    public const string Strategies = "strategies";

    public const string CmdStop = "stop";
    public const string CmdCancelAll = "cancel-all";
    public const string CmdFlatten = "flatten";
    public const string CmdStatus = "status";
    public const string CmdView = "view";
    public const string CmdHalt = "halt";
    public const string CmdResume = "resume";
    public const string CmdLimits = "limits";
    public const string CmdStrategies = "strategies";
    public const string CmdAddStrategy = "add-strategy";
    public const string CmdStartStrategy = "start-strategy";
    public const string CmdStopStrategy = "stop-strategy";
    public const string CmdRemoveStrategy = "remove-strategy";

    /// <summary>
    /// 6: the <c>strategies</c>, <c>add-strategy</c>, <c>start-strategy</c>, <c>stop-strategy</c> and
    /// <c>remove-strategy</c> commands, each answered with a <c>strategies</c> message saying whether it was done, why
    /// not if it was refused, and every strategy on the node with its state and what it is holding. A strategy is added
    /// by PATH: a document never crosses the channel, the node reads its own files, and a node not given a way to read
    /// one says so.
    /// <para>
    /// 5: <c>venues</c> in every view - what each venue that matches its own orders is matching them against, per
    /// instrument. A paper venue fills against a book when it has one and against quotes or bars when it does not,
    /// and a fill means different things in each case, so it says which.
    /// <para>
    /// 4: <c>sizeAhead</c> and <c>queuePosition</c> on every working order in a view - where it stands in the queue
    /// at its price. Both are null for an order standing in no queue, and <c>sizeAhead</c> is zero, not null, for one
    /// at the front of its queue.
    /// </para>
    /// <para>
    /// 3: the <c>halt</c>, <c>resume</c> and <c>limits</c> commands, and the trading state and the limits in every
    /// status and view. A host reads the version from <c>hello</c> before it relies on any of it.
    /// </para>
    /// </para>
    /// </summary>
    public const int Version = 6;
}

public sealed record ControlMessage(string Type, JsonElement? Payload, long Ts)
{
    public static ControlMessage Of(string type, object? payload, long ts) =>
        new(type, payload is null ? null : JsonSerializer.SerializeToElement(payload, BytexJson.Options), ts);

    public string ToLine() => JsonSerializer.Serialize(this, BytexJson.Options);

    public static ControlMessage? Parse(string line)
    {
        try
        {
            var command = JsonSerializer.Deserialize<ControlMessage>(line, BytexJson.Options);
            return string.IsNullOrWhiteSpace(command?.Type) ? null : command;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>Creates the platform-appropriate duplex stream for a control channel name.</summary>
public static class ControlTransport
{
    private const int PipeBufferSize = 1 << 16;

    public static bool UseNamedPipes => RuntimeInformation.IsOSPlatform(OSPlatform.Windows);

    // sun_path includes the trailing zero byte for filesystem sockets. Keep the
    // existing shortening threshold for long generated Linux channel names so
    // a client and server on different patch versions still choose the same path.
    private const int LegacyNameLimit = 104;

    public static string SocketPath(string name) =>
        SocketPath(name, Path.GetTempPath(), OperatingSystem.IsLinux() ? 108 : 104);

    internal static string SocketPath(string name, string directory, int capacity)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (name.Contains('\0'))
        {
            throw new ArgumentException("Control channel names cannot contain a null byte.", nameof(name));
        }

        int maxBytes = capacity - 1;
        if (Path.IsPathRooted(name))
        {
            // An explicit path is part of the caller's private directory contract.
            if (Encoding.UTF8.GetByteCount(name) > maxBytes)
            {
                throw new ArgumentException($"A control socket path can use at most {maxBytes} UTF-8 bytes.", nameof(name));
            }

            return name;
        }

        string path = Path.Combine(directory, $"bytex-{name}.sock");
        if (path.Length <= LegacyNameLimit && Encoding.UTF8.GetByteCount(path) <= maxBytes)
        {
            return path;
        }

        string digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name))).ToLowerInvariant()[..16];
        string shortened = Path.Combine(directory, $"bytex-{digest}.sock");
        return Encoding.UTF8.GetByteCount(shortened) <= maxBytes
            ? shortened
            : throw new InvalidOperationException(
                $"A control socket path can use at most {maxBytes} UTF-8 bytes. The temporary directory " +
                $"leaves no room ({directory}). Set TMPDIR to a shorter directory, or pass an absolute path as the channel name.");
    }

    public static async Task<Stream> AcceptAsync(string name, CancellationToken ct)
    {
        if (UseNamedPipes)
        {
            // With the default buffer size of zero a write waits for the other side to read: a host that sends a command
            // before it has read the node's hello and the node that is still writing that hello would wait for each other.
            NamedPipeServerStream pipe = new(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, PipeBufferSize, PipeBufferSize);
            try
            {
                await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);
                return pipe;
            }
            catch
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        string path = SocketPath(name);
        if (File.Exists(path))
        {
            File.Delete(path);
        }

        using Socket listener = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(path));
        listener.Listen(1);
        Socket client = await listener.AcceptAsync(ct).ConfigureAwait(false);
        try { return new NetworkStream(client, ownsSocket: true); }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    /// <summary>How often a client looks again for a node's socket while it waits for the node to come up.</summary>
    private static readonly TimeSpan ConnectRetryInterval = TimeSpan.FromMilliseconds(50);

    /// <summary>
    /// Connects to a node's channel, waiting up to <paramref name="timeout"/> for the node to be there. A host that
    /// starts a node and connects to it is the normal case, and for that the timeout has to be a window rather than
    /// one attempt: a named pipe waits by itself, and a Unix socket that does not exist yet - or is not being
    /// listened on yet - refuses at once, so it is asked again until the window closes.
    /// </summary>
    public static async Task<Stream> ConnectAsync(string name, TimeSpan timeout, CancellationToken ct)
    {
        if (timeout <= TimeSpan.Zero) { throw new TimeoutException("The control connection window has expired."); }
        if (UseNamedPipes)
        {
            NamedPipeClientStream pipe = new(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
            try
            {
                await pipe.ConnectAsync((int)Math.Min(int.MaxValue, Math.Ceiling(timeout.TotalMilliseconds)), ct).ConfigureAwait(false);
                return pipe;
            }
            catch
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        string path = SocketPath(name);
        UnixDomainSocketEndPoint endpoint = new(path);
        DateTimeOffset deadline = DateTimeOffset.UtcNow + timeout;
        while (true)
        {
            Socket socket = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            try
            {
                using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                TimeSpan remaining = deadline - DateTimeOffset.UtcNow;
                if (remaining <= TimeSpan.Zero) { throw new TimeoutException("The control connection window has expired."); }
                cts.CancelAfter(remaining);
                await socket.ConnectAsync(endpoint, cts.Token).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception e) when (e is SocketException or FileNotFoundException || (e is OperationCanceledException && !ct.IsCancellationRequested))
            {
                socket.Dispose();
                if (DateTimeOffset.UtcNow + ConnectRetryInterval >= deadline)
                {
                    throw new TimeoutException($"No node was listening on the control channel '{name}' ({path}) within {timeout}.", e);
                }

                await Task.Delay(ConnectRetryInterval, ct).ConfigureAwait(false);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }
    }
}

/// <summary>
/// Serves the control channel for one <see cref="TradingNode"/>: relays events and heartbeats out, executes commands in.
/// </summary>
public sealed class NodeControlServer : IAsyncDisposable
{
    /// <summary>
    /// How many messages may wait for a slow reader. A monitor that stops reading must not hold up the node, so the
    /// channel drops the oldest once this many are queued.
    /// </summary>
    private const int OutboxCapacity = 10_000;

    private readonly string _name;
    private readonly TradingNode _node;
    private readonly TimeSpan _heartbeat;
    private readonly ILogger _log;
    private volatile Channel<ControlMessage>? _outbox;
    internal Task PendingControllerCommands { get; private set; } = Task.CompletedTask;
    private readonly CancellationTokenSource _cts = new();
    private readonly ILoggerFactory _loggerFactory;
    private NodeController? _controller;
    private Task? _loop;
    private readonly List<(string Topic, Action<object> Handler)> _relays = [];
    private readonly object _lifecycle = new();
    private Task? _shutdown;

    public NodeControlServer(string name, TradingNode node, TimeSpan? heartbeat = null, ILoggerFactory? loggerFactory = null)
    {
        _name = name;
        _node = node ?? throw new ArgumentNullException(nameof(node));
        _heartbeat = heartbeat ?? TimeSpan.FromSeconds(5);
        if (_heartbeat != TimeSpan.Zero && (_heartbeat.TotalMilliseconds < 1 || _heartbeat.TotalMilliseconds > uint.MaxValue - 1))
        {
            throw new ArgumentOutOfRangeException(nameof(heartbeat));
        }
        _loggerFactory = loggerFactory ?? NullLoggerFactory.Instance;
        _log = _loggerFactory.CreateLogger<NodeControlServer>();
    }

    /// <summary>Raised on the pipe thread when the host asks the node to stop.</summary>
    public event Action<bool, bool>? StopRequested;

    public void Start()
    {
        // Resolve the address now: a channel that cannot be served should say so to whoever started the node, not fail
        // later inside the background loop where only a dispose would show it.
        if (!ControlTransport.UseNamedPipes)
        {
            _log.LogInformation("Control channel {Name} listening on {Path}", _name, ControlTransport.SocketPath(_name));
        }

        lock (_lifecycle)
        {
            ObjectDisposedException.ThrowIf(_shutdown is not null, this);
            if (_loop is not null) { return; }
            if (_node.IsRunning) { _node.Loop.InvokeAsync(Attach).GetAwaiter().GetResult(); }
            else { Attach(); }
            _loop = Task.Run(() => RunAsync(_cts.Token));
        }

        void Attach()
        {
            Subscribe(Topics.AllOrderEvents, "order");
            Subscribe(Topics.AllPositionEvents, "position");
            Subscribe(Topics.AllAccountEvents, "account");
            Subscribe("data.custom.StrategyEvent*", "decision");
        }

        void Subscribe(string topic, string channel)
        {
            Action<object> handler = message => Relay(channel, message);
            _node.TradingRuntime.MessageBus.Subscribe(topic, handler);
            _relays.Add((topic, handler));
        }
    }

    private void Relay(string kind, object message)
    {
        _outbox?.Writer.TryWrite(ControlMessage.Of(ControlProtocol.Event, new { channel = kind, data = EventPayload(message) }, _node.TradingRuntime.Clock.Timestamp.Value));
    }

    internal static object EventPayload(object message) => message switch
        {
            OrderFilled f => new { kind = f.GetType().Name, f.ClientOrderId, f.VenueOrderId, f.MarketKey, f.StrategyId, f.OrderSide, f.LastQty, f.LastPx, f.Commission, f.LiquiditySide, f.EventTime },
            OrderEvent o => new { kind = o.GetType().Name, o.ClientOrderId, o.VenueOrderId, o.MarketKey, o.StrategyId, o.EventTime },
            PositionEvent p => new { kind = p.GetType().Name, p.PositionId, p.MarketKey, p.StrategyId, p.Side, p.Quantity, p.AvgPxOpen, p.RealizedPnl, p.UnrealizedPnl, p.EventTime },
            AccountState a => new { kind = "AccountState", a.AccountId, a.Balances, a.EventTime },
            CustomData c => (object)c,
            _ => new { kind = message.GetType().Name },
        };

    internal object StatusPayload() => new
    {
        moduleHostId = _node.ModuleHostId.Value,
        environment = _node.TradingRuntime.Environment.ToString(),
        running = _node.IsRunning,
        tradingState = _node.TradingState.ToString(),
        halted = _node.IsHalted,
        limits = LimitsPayload(),
        reconciliation = ReconciliationPayload(),
        prices = PricesPayload(),
        queue = _node.Loop.Pending,
        processed = _node.Loop.Processed,
        orders = _node.TradingRuntime.Cache.OrdersOpenCount(),
        positions = _node.TradingRuntime.Cache.PositionsOpenCount(),
        strategies = _node.TradingRuntime.ModuleHost.Strategies.Select(s => new { id = s.StrategyId.Value, state = s.State.ToString() }).ToList(),
    };

    /// <summary>
    /// Everything a monitor needs to draw a node: built on the tradingRuntime thread, because it reads the cache and the strategies.
    /// Numbers that are prices, quantities or money travel as invariant text; times are nanoseconds since the Unix epoch.
    /// </summary>
    internal object ViewPayload()
    {
        Bytex.Core.Caching.Cache cache = _node.TradingRuntime.Cache;
        return new
        {
            moduleHostId = _node.ModuleHostId.Value,
            environment = _node.TradingRuntime.Environment.ToString(),
            running = _node.IsRunning,
            tradingState = _node.TradingState.ToString(),
            halted = _node.IsHalted,
            limits = LimitsPayload(),
            reconciliation = ReconciliationPayload(),
            venues = MatchingPayload(),
            accounts = cache.Accounts().Select(a => new
            {
                accountId = a.Id.Value,
                balances = a.Balances.Values.Select(b => new { currency = b.Currency.Code, total = Text(b.Total.Amount), free = Text(b.Free.Amount), locked = Text(b.Locked.Amount) }).ToList(),
            }).ToList(),
            strategies = _node.TradingRuntime.ModuleHost.Strategies.Select(s =>
            {
                IReadOnlyList<Position> positions = cache.PositionsOpen(strategyId: s.StrategyId);
                IReadOnlyList<Order> orders = cache.Orders(strategyId: s.StrategyId).Where(order => !order.IsClosed).ToList();
                object? document = null;
                List<MarketKey> instruments = positions.Select(p => p.MarketKey).Concat(orders.Select(o => o.MarketKey)).ToList();
                if (s is IStrategyMonitorView monitor)
                {
                    try
                    {
                        if (monitor.MonitorView() is { } view)
                        {
                            // Serialize inside the per-strategy guard. A non-finite metric cannot suppress another view.
                            document = JsonSerializer.SerializeToElement(view, BytexJson.Options);
                            if (view.GetType().GetProperty("MarketKey")?.GetValue(view) is string own && MarketKey.TryParse(own, out MarketKey ownId))
                            {
                                instruments.Insert(0, ownId);
                            }
                        }
                    }
                    catch (Exception error)
                    {
                        _log.LogWarning(error, "Control channel: unavailable monitor for {Strategy}", s.StrategyId);
                        document = new { error = "Monitor data unavailable." };
                    }
                }


                return new
                {
                    id = s.StrategyId.Value,
                    state = s.State.ToString(),
                    document,
                    instruments = instruments.Distinct().Select(id => new { marketKey = id.ToString(), lastPrice = LastPrice(cache, id) }).ToList(),
                    positions = positions.Select(p => new
                    {
                        positionId = p.Id.Value,
                        marketKey = p.MarketKey.ToString(),
                        side = p.Side.ToString(),
                        quantity = Text(p.Quantity.Value),
                        avgPxOpen = Text(p.AvgPxOpen),
                        unrealizedPnl = Reference(cache, p.MarketKey) is { } px ? Text(p.UnrealizedPnl(px).Amount) : null,
                        realizedPnl = Text(p.RealizedPnl.Amount),
                        currency = p.SettlementCurrency.Code,
                        tsOpened = p.TsOpened.Value,
                    }).ToList(),
                    orders = orders.Select(o => new
                    {
                        clientOrderId = o.ClientOrderId.Value,
                        venueOrderId = o.VenueOrderId?.Value,
                        marketKey = o.MarketKey.ToString(),
                        side = o.Side.ToString(),
                        type = o.Type.ToString(),
                        status = o.Status.ToString(),
                        quantity = Text(o.Quantity.Value),
                        filledQuantity = Text(o.FilledQuantity.Value),
                        price = o.Price is { } limit ? Text(limit.Value) : null,
                        triggerPrice = o.TriggerPrice is { } trigger ? Text(trigger.Value) : null,
                        reduceOnly = o.IsReduceOnly,
                        sizeAhead = cache.OwnOrders.SizeAhead(o.ClientOrderId) is { } ahead ? Text(ahead) : null,
                        queuePosition = cache.OwnOrders.QueuePosition(o.ClientOrderId),
                        tags = o.Tags,
                    }).ToList(),
                };
            }).ToList(),
        };
    }

    /// <summary>
    /// What each venue that matches its own orders is matching them against. A paper fill answers "would this have
    /// filled, and at what", and the answer is worth very different amounts measured against a book, a quote or a
    /// bar - so a host showing a paper fill can say which it was. Null rather than an empty list when no venue here
    /// matches anything itself, which is every live node: a host can then tell "no such venue" from "a venue that
    /// has been sent nothing yet".
    /// </summary>
    private object? MatchingPayload()
    {
        List<object> venues = new();
        foreach (IExecutionClient client in _node.ExecutionClients)
        {
            if (client is not IMatchingReport report)
            {
                continue;
            }

            venues.Add(new
            {
                venue = client.Venue.Value,
                instruments = report.Matching().Select(m => new
                {
                    marketKey = m.MarketKey.ToString(),
                    against = m.Against,
                    wantsBook = m.WantsBook,
                    bookRequested = m.BookRequested,
                }).ToList(),
            });
        }

        return venues.Count == 0 ? null : venues;
    }

    /// <summary>
    /// The price of every instrument the node was asked to show, for a host that draws a node from its heartbeat
    /// alone. A node showing nothing sends nothing: this is null rather than an empty list, so a monitor can tell
    /// "not asked for" from "asked for and not arrived yet".
    /// </summary>
    private object? PricesPayload()
    {
        if (_node.DisplayPriceInstruments.Count == 0)
        {
            return null;
        }

        Bytex.Core.Caching.Cache cache = _node.TradingRuntime.Cache;
        return _node.DisplayPriceInstruments
            .Select(id => new { marketKey = id.ToString(), lastPrice = LastPrice(cache, id) })
            .ToList();
    }

    /// <summary>
    /// What the node is enforcing, as a host would write it back: the limits travel as the text they are set with, so
    /// what a monitor shows and what it may send are the same thing.
    /// </summary>
    /// <summary>
    /// What the node has made of its venues' own account of things: how many times it has checked, how many
    /// differences it took their word on, and when it last looked. A host watching a node watches the differences.
    /// </summary>
    private object ReconciliationPayload()
    {
        Core.Engines.OrderCoordinator execution = _node.TradingRuntime.OrderCoordinator;
        return new
        {
            count = execution.ReconciliationCount,
            differences = execution.ReconciledDifferences,
            lastTs = execution.LastReconciliation?.Value,
            interval = _node.Config.ReconciliationInterval.ToString(),

            // An attempt that failed is not a check that found nothing, and a page that cannot tell them apart
            // shows a node agreeing with its venue when it has not spoken to it since it started.
            failures = execution.ReconciliationFailures,
            lastError = execution.LastReconciliationError,
            lastFailureTs = execution.LastReconciliationFailure?.Value,
        };
    }

    private object LimitsPayload()
    {
        RiskLimits limits = _node.TradingRuntime.OrderPolicy.Limits;
        return new
        {
            maxLossPerPeriod = limits.MaxLossPerPeriod?.ToString(),
            lossPeriod = limits.LossPeriod.ToString(),
            lossReset = limits.LossReset.ToString(),
            maxDrawdown = limits.MaxDrawdown?.ToString(),
            drawdownBaseline = JsonNamingPolicy.CamelCase.ConvertName(limits.DrawdownBaseline.ToString()),
            maxPositionBase = limits.MaxPositionBase,

            // As the configuration writes it, so a host can send back what it reads.
            onLossLimit = JsonNamingPolicy.CamelCase.ConvertName(limits.OnLossLimit.ToString()),
            maxExposure = limits.MaxExposure?.ToString(),
            maxOpenPositionsPerInstrument = limits.MaxOpenPositionsPerInstrument,
            maxOpenPositions = limits.MaxOpenPositions,
            maxWorkingOrdersPerInstrument = limits.MaxWorkingOrdersPerInstrument,
            maxWorkingOrders = limits.MaxWorkingOrders,
        };
    }

    /// <summary>The newest of the last trade and the last quote the node holds; null when it has neither (a bars-only node).</summary>
    private static object? LastPrice(Bytex.Core.Caching.Cache cache, MarketKey id)
    {
        TradeTick? trade = cache.TradeTick(id);
        QuoteTick? quote = cache.QuoteTick(id);
        if (trade is { } t && (quote is not { } newer || newer.EventTime <= t.EventTime))
        {
            return new { price = Text(t.Price.Value), kind = "trade", ts = t.EventTime.Value, bid = (string?)null, ask = (string?)null };
        }

        return quote is { } q
            ? new { price = Text((q.Bid.Value + q.Ask.Value) / 2m), kind = "quote", ts = q.EventTime.Value, bid = (string?)Text(q.Bid.Value), ask = (string?)Text(q.Ask.Value) }
            : null;
    }

    private static Price? Reference(Bytex.Core.Caching.Cache cache, MarketKey id) =>
        cache.Price(id, PriceType.Last) ?? cache.Price(id, PriceType.Mid);

    private static string Text(decimal value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            Stream? stream = null;
            try
            {
                stream = await ControlTransport.AcceptAsync(_name, ct).ConfigureAwait(false);
                _log.LogInformation("Control channel {Name} connected", _name);
                await ServeAsync(stream, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException)
            {
                _log.LogWarning("Control channel {Name} dropped: {Reason}", _name, e.Message);
            }
            finally
            {
                if (stream is not null)
                {
                    await stream.DisposeAsync().ConfigureAwait(false);
                }
            }
        }
    }

    private async Task ServeAsync(Stream stream, CancellationToken ct)
    {
        // Stop reading immediately at shutdown but give the single writer a bounded
        // chance to finish the final reply before closing this connection.
        using CancellationTokenSource session = new();
        var outbox = Channel.CreateBounded<ControlMessage>(new BoundedChannelOptions(OutboxCapacity)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
        });
        PendingControllerCommands = Task.CompletedTask;
        _outbox = outbox;
        StreamWriter writer = new(stream, new UTF8Encoding(false)) { AutoFlush = true };
        StreamReader reader = new(stream, Encoding.UTF8);
        await writer.WriteLineAsync(ControlMessage.Of(ControlProtocol.Hello, new { version = ControlProtocol.Version, pid = System.Environment.ProcessId, moduleHostId = _node.ModuleHostId.Value, environment = _node.TradingRuntime.Environment.ToString() }, Now()).ToLine()).ConfigureAwait(false);

        Task writerTask = Task.Run(async () =>
        {
            bool sentBye = false;
            using PeriodicTimer? timer = _heartbeat == TimeSpan.Zero ? null : new(_heartbeat);
            Task<bool>? tick = timer?.WaitForNextTickAsync(session.Token).AsTask();
            Task<bool> next = outbox.Reader.WaitToReadAsync(session.Token).AsTask();
            while (!session.IsCancellationRequested)
            {
                if (tick is not null && await Task.WhenAny(next, tick).ConfigureAwait(false) == tick)
                {
                    if (!await tick.ConfigureAwait(false)) { break; }
                    SendFromLoop(ControlProtocol.Heartbeat, StatusPayload);
                    tick = timer!.WaitForNextTickAsync(session.Token).AsTask();
                    continue;
                }

                if (!await next.ConfigureAwait(false)) { break; }
                while (outbox.Reader.TryRead(out ControlMessage? message))
                {
                    if (sentBye && message.Type == ControlProtocol.Bye) { continue; }
                    await writer.WriteLineAsync(message.ToLine().AsMemory(), session.Token).ConfigureAwait(false);
                    sentBye |= message.Type == ControlProtocol.Bye;
                }
                next = outbox.Reader.WaitToReadAsync(session.Token).AsTask();
            }
        }, session.Token);

        try
        {
            while (!ct.IsCancellationRequested)
            {
                string? line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                if (line is null)
                {
                    break;
                }

                ControlMessage? command = ControlMessage.Parse(line);
                if (command is null)
                {
                    continue;
                }

                try
                {
                    Handle(command);
                }
                catch (ChannelClosedException)
                {
                    _log.LogDebug("The node stopped before the control command could be dispatched.");
                    break;
                }
            }
        }
        finally
        {
            _outbox = null;
            if (ct.IsCancellationRequested) { session.CancelAfter(TimeSpan.FromSeconds(1)); }
            else { session.Cancel(); }
            try
            {
                await writerTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    /// <summary>
    /// Carries out a command from the client. Nothing here writes to the stream: every message the node sends goes
    /// through the outbox, so the one writer task is the only thing that touches the writer. Two tasks writing to a
    /// StreamWriter is an error the moment their writes overlap, which a command arriving during a heartbeat did.
    /// </summary>
    private void Handle(ControlMessage command)
    {
        switch (command.Type)
        {
            case ControlProtocol.CmdStatus:
                SendFromLoop(ControlProtocol.Status, StatusPayload);
                break;
            case ControlProtocol.CmdView:
                SendFromLoop(ControlProtocol.View, ViewPayload);
                break;
            case ControlProtocol.CmdHalt:
                {
                    bool cancel = Flag(command.Payload, "cancelOrders");
                    bool close = Flag(command.Payload, "closePositions");
                    _log.LogWarning("Control channel: halt requested (cancel={Cancel}, close={Close})", cancel, close);
                    _node.Halt(cancel, close, "asked over the control channel");

                    // The state the host asked for, reported once it is in force: built behind the halt itself, so
                    // the status a host reads back is never the one from before its own command.
                    SendFromLoop(ControlProtocol.Status, StatusPayload);
                    break;
                }

            case ControlProtocol.CmdResume:
                _log.LogWarning("Control channel: release requested");
                try { _node.Resume(); }
                catch (InvalidOperationException e)
                {
                    Refuse(e.Message);
                    break;
                }
                SendFromLoop(ControlProtocol.Status, StatusPayload);
                break;
            case ControlProtocol.CmdLimits:
                {
                    if (command.Payload is not { } payload || payload.ValueKind != JsonValueKind.Object)
                    {
                        _log.LogWarning("Control channel: limits without a payload; nothing changed");
                        SendFromLoop(ControlProtocol.Status, StatusPayload);
                        break;
                    }

                    RiskLimits? limits;
                    try
                    {
                        limits = JsonSerializer.Deserialize<RiskLimits>(payload.GetRawText(), BytexJson.Strict);
                    }
                    catch (Exception e) when (e is JsonException or FormatException or ArgumentException or InvalidOperationException or OverflowException)
                    {
                        _log.LogError(e, "Control channel: the limits could not be read; nothing changed");
                        SendFromLoop(ControlProtocol.Status, StatusPayload);
                        break;
                    }

                    if (limits is null || limits.LossPeriod <= TimeSpan.Zero || limits.LossReset < TimeSpan.Zero
                        || limits.MaxOpenPositions < 0 || limits.MaxOpenPositionsPerInstrument < 0
                        || limits.MaxWorkingOrders < 0 || limits.MaxWorkingOrdersPerInstrument < 0
                        || limits.MaxPositionBase?.Values.Any(v => v < 0m) == true)
                    {
                        _log.LogWarning("Control channel: invalid risk limits, nothing changed");
                        SendFromLoop(ControlProtocol.Status, StatusPayload);
                        break;
                    }

                    _log.LogWarning("Control channel: limits set");
                    _node.SetLimits(limits);
                    SendFromLoop(ControlProtocol.Status, StatusPayload);
                    break;
                }

            case ControlProtocol.CmdStrategies:
                Answer(async () => ControllerOutcome.Ok(await Controller.ListAsync().ConfigureAwait(false)), "strategies");
                break;
            case ControlProtocol.CmdAddStrategy:
                {
                    if (Text(command.Payload, "path") is not { } path)
                    {
                        Refuse("add-strategy needs a path to read the strategy from.");
                        break;
                    }

                    _log.LogWarning("Control channel: add-strategy from {Path}", path);
                    Answer(() => Controller.AddFromPathAsync(path), "add-strategy");
                    break;
                }

            case ControlProtocol.CmdStartStrategy:
                {
                    if (Text(command.Payload, "id") is not { } id)
                    {
                        Refuse("start-strategy needs the id of a strategy.");
                        break;
                    }

                    _log.LogWarning("Control channel: start-strategy {StrategyId}", id);
                    Answer(() => Controller.StartAsync(new StrategyId(id)), "start-strategy", requireSession: true);
                    break;
                }

            case ControlProtocol.CmdStopStrategy:
                {
                    if (Text(command.Payload, "id") is not { } id)
                    {
                        Refuse("stop-strategy needs the id of a strategy.");
                        break;
                    }

                    bool cancel = Flag(command.Payload, "cancelOrders");
                    bool close = Flag(command.Payload, "closePositions");
                    _log.LogWarning("Control channel: stop-strategy {StrategyId} (cancel={Cancel}, close={Close})", id, cancel, close);
                    Answer(() => Controller.StopAsync(new StrategyId(id), cancel, close), "stop-strategy");
                    break;
                }

            case ControlProtocol.CmdRemoveStrategy:
                {
                    if (Text(command.Payload, "id") is not { } id)
                    {
                        Refuse("remove-strategy needs the id of a strategy.");
                        break;
                    }

                    _log.LogWarning("Control channel: remove-strategy {StrategyId}", id);
                    Answer(() => Controller.RemoveAsync(new StrategyId(id)), "remove-strategy");
                    break;
                }

            case ControlProtocol.CmdCancelAll:
                _node.Loop.Post(() => _node.FlattenOnLoop(true, false));
                _log.LogWarning("Control channel: cancel-all requested");
                break;
            case ControlProtocol.CmdFlatten:
                _node.Loop.Post(() => _node.FlattenOnLoop(true, true));
                _log.LogWarning("Control channel: flatten requested");
                break;
            case ControlProtocol.CmdStop:
                {
                    bool cancel = Flag(command.Payload, "cancelOrders");
                    bool close = Flag(command.Payload, "closePositions");
                    _log.LogWarning("Control channel: stop requested (cancel={Cancel}, close={Close})", cancel, close);
                    _outbox?.Writer.TryWrite(ControlMessage.Of(ControlProtocol.Bye, new { reason = "stop requested" }, Now()));
                    _node.RequestShutdownActions(cancel, close);
                    StopRequested?.Invoke(cancel, close);
                    break;
                }

            default:
                _log.LogWarning("Control channel: unknown command {Type}", command.Type);
                break;
        }
    }

    /// <summary>
    /// Builds a payload on the tradingRuntime thread and sends it through the outbox. Everything the node reports reads the
    /// cache and the strategies, and those belong to that thread: a status built on the channel's own thread reads
    /// what the tradingRuntime is writing, which at best reports a moment that never existed - a quote that had arrived but
    /// was not applied yet - and at worst throws while a collection is being changed. A node whose loop has stopped
    /// reports nothing, which tells a host more than a number read from under it would.
    /// </summary>
    private void SendFromLoop(string type, Func<object> payload)
    {
        // The runtime can answer after a replacement controller has connected.
        var reply = _outbox?.Writer;
        try
        {
            _node.Loop.Post(() =>
            {
                ControlMessage response;
                try
                {
                    response = ControlMessage.Of(type, payload(), Now());
                }
#pragma warning disable CA1031 // A monitor's question must never take the node's loop down, and it must always get an answer.
                catch (Exception e)
#pragma warning restore CA1031
                {
                    _log.LogError(e, "Control channel: the {Type} could not be built", type);
                    response = ControlMessage.Of(type, new { error = e.Message }, Now());
                }

                reply?.TryWrite(response);
            });
        }
        catch (ChannelClosedException)
        {
            _log.LogDebug("Control channel: the node's loop has stopped, so no {Type} was built", type);
        }
    }

    /// <summary>
    /// The node's controller, built when it is first asked for. A node nobody controls never makes one.
    /// </summary>
    private NodeController Controller => _controller ??= new NodeController(_node, _loggerFactory);

    /// <summary>
    /// Runs one of the controller's operations and answers with what it did.
    ///
    /// <para>
    /// The controller does its own work on the tradingRuntime thread and hands back a result, so this waits for that result off
    /// the loop and writes the reply through the outbox like everything else. An operation that throws anyway is
    /// answered as a refusal carrying the message: a host that asked a question must get an answer, and a command that
    /// disappeared silently is the worst of the three outcomes.
    /// </para>
    /// </summary>
    private void Answer(Func<Task<ControllerOutcome>> work, string what, bool requireSession = false)
    {
        var reply = _outbox?.Writer;
        // The session has one reader. Serialize strategy operations in receive
        // order without blocking that reader, halt, status or a future session.
        Task preceding = PendingControllerCommands;
        PendingControllerCommands = Task.Run(async () =>
        {
            await preceding.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            // Never activate a strategy for a client whose session ended while
            // this command waited for the document to load. Stop remains available.
            if (requireSession && (reply is null || !ReferenceEquals(_outbox?.Writer, reply))) { return; }
            ControllerOutcome outcome;
            try
            {
                outcome = await work().ConfigureAwait(false);
            }
#pragma warning disable CA1031 // A host's command must always be answered, whatever went wrong behind it.
            catch (Exception e)
#pragma warning restore CA1031
            {
                _log.LogError(e, "Control channel: {What} failed", what);
                outcome = ControllerOutcome.No(e.Message, []);
            }

            reply?.TryWrite(ControlMessage.Of(ControlProtocol.Strategies, StrategiesPayload(outcome), Now()));
        });
    }

    private void Refuse(string reason)
    {
        _log.LogWarning("Control channel: {Reason}", reason);
        Answer(async () => ControllerOutcome.No(reason, await Controller.ListAsync().ConfigureAwait(false)), "refusal");
    }

    private static object StrategiesPayload(ControllerOutcome outcome) => new
    {
        done = outcome.Done,
        refused = outcome.Refused,
        strategies = outcome.Strategies.Select(s => new
        {
            id = s.Id,
            state = s.State,
            openOrders = s.OpenOrders,
            openPositions = s.OpenPositions,
        }).ToList(),
    };

    private static string? Text(JsonElement? payload, string name) =>
        payload is { } p
        && p.ValueKind == JsonValueKind.Object
        && p.TryGetProperty(name, out JsonElement value)
        && value.ValueKind == JsonValueKind.String
        && value.GetString() is { } text && !string.IsNullOrWhiteSpace(text)
            ? text
            : null;

    private static bool Flag(JsonElement? payload, string name) =>
        payload is { } p && p.ValueKind == JsonValueKind.Object && p.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.True;

    private long Now() => _node.TradingRuntime.Clock.Timestamp.Value;

    public ValueTask DisposeAsync()
    {
        lock (_lifecycle)
        {
            return new ValueTask(_shutdown ??= ShutdownAsync());
        }
    }

    private async Task ShutdownAsync()
    {
        try
        {
            _cts.Cancel();
            _outbox?.Writer.TryWrite(ControlMessage.Of(ControlProtocol.Bye, new { reason = "node stopped" }, Now()));
            _outbox?.Writer.TryComplete();
            if (_loop is not null) { await _loop.ConfigureAwait(false); }
        }
        finally
        {
            _cts.Dispose();
            if (_relays.Count > 0 && _node.IsRunning)
            {
                try { await _node.Loop.InvokeAsync(Detach).ConfigureAwait(false); }
                catch (OperationCanceledException) { Detach(); }
            }
            else { Detach(); }
        }

        void Detach()
        {
            foreach (var (topic, handler) in _relays)
            {
                _node.TradingRuntime.MessageBus.Unsubscribe(topic, handler);
            }
            _relays.Clear();
        }
    }
}

/// <summary>Connects to a node's control channel from a host process.</summary>
public sealed class NodeControlClient : IAsyncDisposable
{
    /// <summary>How long a client waits for the node's channel when it names no timeout.</summary>
    public static readonly TimeSpan DefaultConnectTimeout = TimeSpan.FromSeconds(10);

    private readonly Stream _stream;
    private readonly StreamReader _reader;
    private readonly StreamWriter _writer;
    private readonly SemaphoreSlim _writing = new(1, 1);
    private volatile bool _receivedBye;
    private int _disposed;

    private NodeControlClient(Stream stream)
    {
        _stream = stream;
        _reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
        _writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
    }

    public static async Task<NodeControlClient> ConnectAsync(string name, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        Stream stream = await ControlTransport.ConnectAsync(name, timeout ?? DefaultConnectTimeout, ct).ConfigureAwait(false);
        return new NodeControlClient(stream);
    }

    public async IAsyncEnumerable<ControlMessage> ReadAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        while (!ct.IsCancellationRequested)
        {
            string? line = await _reader.ReadLineAsync(ct).ConfigureAwait(false);
            if (line is null)
            {
                yield break;
            }

            ControlMessage? message = ControlMessage.Parse(line);
            if (message is not null)
            {
                if (message.Type == ControlProtocol.Bye) { _receivedBye = true; }
                yield return message;
            }
        }
    }

    public async Task SendAsync(string command, object? payload = null)
    {
        string line = ControlMessage.Of(command, payload, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1_000_000L).ToLine();
        await _writing.WaitAsync().ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            await _writer.WriteLineAsync(line).ConfigureAwait(false);
        }
        finally
        {
            _writing.Release();
        }
    }

    public Task StopAsync(bool cancelOrders = true, bool closePositions = false) => SendAsync(ControlProtocol.CmdStop, new { cancelOrders, closePositions });

    public Task CancelAllAsync() => SendAsync(ControlProtocol.CmdCancelAll);

    public Task FlattenAsync() => SendAsync(ControlProtocol.CmdFlatten);

    public Task RequestStatusAsync() => SendAsync(ControlProtocol.CmdStatus);

    public Task RequestViewAsync() => SendAsync(ControlProtocol.CmdView);

    /// <summary>
    /// Halts the node's trading and leaves it running: it places nothing until it is released. What is resting is
    /// left alone unless <paramref name="cancelOrders"/> or <paramref name="closePositions"/> asks otherwise, and
    /// the node answers with a status once the halt is in force.
    /// </summary>
    public Task HaltAsync(bool cancelOrders = false, bool closePositions = false) =>
        SendAsync(ControlProtocol.CmdHalt, new { cancelOrders, closePositions });

    /// <summary>Lets a halted node trade again.</summary>
    public Task ResumeAsync() => SendAsync(ControlProtocol.CmdResume);

    /// <summary>Replaces what the node enforces. The node answers with a status carrying the limits it now holds.</summary>
    public Task SetLimitsAsync(RiskLimits limits) => SendAsync(ControlProtocol.CmdLimits, limits);

    /// <summary>Asks what strategies the node has, with their state and what each is holding.</summary>
    public Task RequestStrategiesAsync() => SendAsync(ControlProtocol.CmdStrategies);

    /// <summary>
    /// Asks the node to read a strategy from a path of its own and add it, stopped. A path rather than a document: the
    /// node reads its own files, as it does with its keys, and what a path means is the node's to decide.
    /// </summary>
    public Task AddStrategyAsync(string path) => SendAsync(ControlProtocol.CmdAddStrategy, new { path });

    public Task StartStrategyAsync(string id) => SendAsync(ControlProtocol.CmdStartStrategy, new { id });

    /// <summary>
    /// Asks the node to stop a strategy, having first cancelled or closed what it is holding if that is asked for.
    /// Nothing is cancelled or closed unless it is asked for.
    /// </summary>
    public Task StopStrategyAsync(string id, bool cancelOrders = false, bool closePositions = false) =>
        SendAsync(ControlProtocol.CmdStopStrategy, new { id, cancelOrders, closePositions });

    /// <summary>Asks the node to take a strategy off. Refused while it runs, or while it still holds anything.</summary>
    public Task RemoveStrategyAsync(string id) => SendAsync(ControlProtocol.CmdRemoveStrategy, new { id });

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) { return; }
        await _writing.WaitAsync().ConfigureAwait(false);
        try
        {
            using (_reader)
            {
                try { _writer.Dispose(); }
                catch (IOException) when (_receivedBye)
                {
                    // Every SendAsync auto-flushes and reports its own failure. This extra
                    // flush can find the pipe already closed after the peer's final reply.
                }
            }
        }
        finally
        {
            _writing.Release();
            await _stream.DisposeAsync().ConfigureAwait(false);
        }
    }
}
