using System.Threading.Channels;
using System.Text;
using System.Text.Json;
using Bytex.Core.Messaging;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Serialization;
using Bytex.Data;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bytex.Persistence.Redis;

/// <summary>
/// What a message looks like once it has left this process.
///
/// <para>
/// <b>Unstable until 1.0, deliberately and in writing.</b> Anything reading these streams pins this shape, and
/// promising it before the engine's own types are frozen would be promising on their behalf. It is said here so that
/// somebody building against it does so knowing.
/// </para>
///
/// <para>
/// The payload's type is carried beside it because a reader cannot infer one from a topic: several kinds of message
/// share a topic, and a consumer that guessed from the topic would decode the wrong shape on the day a second kind
/// appeared.
/// </para>
/// </summary>
public sealed record BusRecord(string Topic, string PayloadType, string Encoding, byte[] Payload);

public sealed record RedisBusStreamConfig
{
    public string ConnectionString { get; init; } = "localhost:6379";

    public required string ModuleHostId { get; init; }

    public string KeyPrefix { get; init; } = "bytex";

    /// <summary>
    /// Which bus topics leave the process. Nothing by default: publishing everything a busy node says would be a
    /// decision made for somebody rather than by them. The documented groups data.quotes and
    /// events.order also subscribe to their dot-delimited child topics.
    /// </summary>
    public IReadOnlyList<string> Topics { get; init; } = [];

    /// <summary>
    /// Roughly how many entries a stream keeps. Redis trims approximately, which is the cheap form, so a stream may
    /// hold somewhat more than this and never unboundedly more.
    /// </summary>
    public int MaxLength { get; init; } = 100_000;

    /// <summary>
    /// How many messages may wait to be written before the oldest are dropped.
    ///
    /// <para>
    /// Dropping is the deliberate answer. The alternative is back-pressure, which means a slow or unreachable Redis
    /// stalls the thread that is trading - so a dashboard falling behind would slow down the orders it is watching.
    /// What is dropped is counted and logged, because silently losing messages while appearing to publish them is
    /// the one behaviour worse than dropping them.
    /// </para>
    /// </summary>
    public int QueueCapacity { get; init; } = 100_000;
}

/// <summary>
/// Publishes bus messages to Redis streams, for a dashboard or another process to read (R1.11).
///
/// <para>
/// One stream per topic, so a reader subscribes to what it wants rather than filtering everything. Writing happens
/// on a thread of its own: a node must not stall because a disk or a socket is slow, which is the rule its journal
/// already follows and the reason both of them drop rather than wait.
/// </para>
///
/// <para>
/// <b>What this does not do.</b> It does not read. Entries already in a stream when a reader starts are that
/// reader's business, and replaying them is not something a publisher can decide on its behalf.
/// </para>
/// </summary>
public sealed class RedisBusStream : IAsyncDisposable
{
    /// <summary>The only encoding written today, named in every record so a reader never has to assume it.</summary>
    public const string JsonEncoding = "json";

    private const string InstrumentJsonEncoding = "instrument-json";

    private readonly RedisBusStreamConfig _config;
    private readonly IRedisStore _store;
    private readonly IMessageBus _bus;
    private readonly ILogger _log;
    private readonly string _prefix;
    private readonly Channel<(string Stream, BusRecord Record)> _queue;
    private readonly List<(string Topic, Action<object> Handler)> _subscriptions = new();
    private readonly Task _writer;
    private readonly IDisposable? _ownedConnection;
    private readonly object _disposeGate = new();
    private Task? _shutdown;
    private long _dropped;
    private long _published;

    public RedisBusStream(RedisBusStreamConfig config, IMessageBus bus, ILoggerFactory? loggerFactory = null)
        : this(config, bus, null, loggerFactory, connect: true)
    {
    }

    private static void Validate(RedisBusStreamConfig config, IMessageBus bus)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(bus);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(config.MaxLength);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(config.QueueCapacity);
        CheckPart(config.KeyPrefix, nameof(config.KeyPrefix));
        CheckPart(config.ModuleHostId, nameof(config.ModuleHostId));
        ArgumentNullException.ThrowIfNull(config.Topics);
        foreach (string topic in config.Topics)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(topic, nameof(config.Topics));
        }

        static void CheckPart(string part, string name)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(part, name);
            if (part.Any(c => c == ':' || char.IsWhiteSpace(c) || char.IsControl(c)))
            {
                throw new ArgumentException("Stream key components cannot contain colons, whitespace or control characters.", name);
            }
        }
    }

    internal RedisBusStream(RedisBusStreamConfig config, IMessageBus bus, IRedisStore store, ILoggerFactory? loggerFactory = null)
        : this(config, bus, store, loggerFactory, connect: false)
    {
    }

    private RedisBusStream(RedisBusStreamConfig config, IMessageBus bus, IRedisStore? store, ILoggerFactory? loggerFactory, bool connect)
    {
        Validate(config, bus);
        _config = config;
        _bus = bus;
        _log = (loggerFactory ?? NullLoggerFactory.Instance).CreateLogger<RedisBusStream>();
        _prefix = $"{config.KeyPrefix}:{config.ModuleHostId}:stream";
        string[] topics = [.. config.Topics.Distinct(StringComparer.Ordinal)];
        _queue = Channel.CreateBounded<(string, BusRecord)>(new BoundedChannelOptions(config.QueueCapacity)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.DropOldest,
        }, _ => Interlocked.Increment(ref _dropped));

        try
        {
            if (connect)
            {
                var connection = StackExchange.Redis.ConnectionMultiplexer.Connect(config.ConnectionString);
                _ownedConnection = connection;
                store = new RedisStore(connection.GetDatabase());
            }
            _store = store ?? throw new ArgumentNullException(nameof(store));
            foreach (string topic in topics)
            {
                string stream = $"{_prefix}:{topic}";
                void Handler(object message) => Enqueue(stream, topic, message);
                Attach(topic, Handler);
                if (topic is "data.quotes" or "events.order")
                {
                    Attach(topic + ".*", Handler);
                }
            }

            _writer = Task.Run(WriteLoopAsync);
        }
        catch
        {
            _queue.Writer.TryComplete();
            try { Detach(); }
            finally { _ownedConnection?.Dispose(); }
            throw;
        }
    }

    private void Attach(string pattern, Action<object> handler)
    {
        _subscriptions.Add((pattern, handler));
        _bus.Subscribe(pattern, handler);
    }

    private void Detach()
    {
        foreach ((string topic, Action<object> handler) in _subscriptions)
        {
            _bus.Unsubscribe(topic, handler);
        }
        _subscriptions.Clear();
    }

    /// <summary>How many messages reached Redis.</summary>
    public long Published => Interlocked.Read(ref _published);

    /// <summary>Messages lost to queue pressure, serialization, write errors or shutdown.</summary>
    public long Dropped => Interlocked.Read(ref _dropped);

    private static bool SupportsCatalogEncoding(Instrument instrument)
    {
        Type type = instrument.GetType();
        return type == typeof(CurrencyPair)
            || type == typeof(CryptoPerpetual)
            || type == typeof(CryptoFuture)
            || type == typeof(Equity)
            || type == typeof(FuturesContract)
            || type == typeof(OptionContract);
    }

    private void Enqueue(string stream, string topic, object message)
    {
        BusRecord record;
        try
        {
            // Built-in instrument definitions use the explicit catalog codec so another engine
            // can rebuild them with kind and currency metadata. Extension subclasses keep their
            // runtime JSON shape and custom properties under the standard json encoding.
            bool catalogInstrument = message is Instrument instrument && SupportsCatalogEncoding(instrument);
            record = new BusRecord(
                topic,
                message.GetType().FullName ?? message.GetType().Name,
                catalogInstrument ? InstrumentJsonEncoding : JsonEncoding,
                catalogInstrument
                    ? Encoding.UTF8.GetBytes(InstrumentJson.Serialize((Instrument)message))
                    : JsonSerializer.SerializeToUtf8Bytes(message, message.GetType(), BytexJson.Options));
        }
        catch (Exception e) when (e is JsonException or NotSupportedException or FormatException)
        {
            // A message that cannot be written is one message, not a reason to stop publishing the rest.
            Interlocked.Increment(ref _dropped);
            _log.LogError(e, "A {Type} on {Topic} could not be serialised and was not published", message.GetType().Name, topic);
            return;
        }

        // DropOldest accounts for eviction atomically. A callback captured by the bus
        // before shutdown can arrive after completion, when TryWrite returns false.
        if (!_queue.Writer.TryWrite((stream, record)))
        {
            Interlocked.Increment(ref _dropped);
        }
    }

    private async Task WriteLoopAsync()
    {
        await foreach ((string stream, BusRecord record) in _queue.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            try
            {
                _store.StreamAdd(
                    stream,
                    new Dictionary<string, byte[]>(StringComparer.Ordinal)
                    {
                        ["topic"] = Encoding.UTF8.GetBytes(record.Topic),
                        ["type"] = Encoding.UTF8.GetBytes(record.PayloadType),
                        ["encoding"] = Encoding.UTF8.GetBytes(record.Encoding),
                        ["payload"] = record.Payload,
                    },
                    _config.MaxLength);

                Interlocked.Increment(ref _published);
            }
#pragma warning disable CA1031 // A Redis timeout can be an OperationCanceledException. The writer has no cancellation token.
            catch (Exception e)
#pragma warning restore CA1031
            {
                // Redis being unreachable must not take the node with it: what is lost is visibility, and the node
                // goes on trading.
                Interlocked.Increment(ref _dropped);
                _log.LogError(e, "A message on {Topic} could not be published", record.Topic);
            }
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (_disposeGate)
        {
            return new ValueTask(_shutdown ??= FinishAsync());
        }
    }

    private async Task FinishAsync()
    {
        try
        {
            try { Detach(); }
            finally
            {
                _queue.Writer.TryComplete();
                await _writer.ConfigureAwait(false);
            }
            if (Dropped > 0)
            {
                _log.LogWarning("{Dropped} message(s) were dropped rather than slowing the node down", Dropped);
            }
        }
        finally
        {
            _ownedConnection?.Dispose();
        }
    }
}
