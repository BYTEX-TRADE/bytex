using Bytex.Core.Adapters;
using Bytex.Core.Caching;
using Bytex.Core.Engines;
using Bytex.Core.TradingRuntime;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Model.Reports;
using Bytex.Core.Plugins;
using Bytex.Core.Serialization;
using Bytex.Core.Timing;
using Bytex.Core.Trading;
using Bytex.Live.Persistence;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bytex.Live;

/// <summary>
/// Declares a data or execution client to build from a registered factory.
/// </summary>
public sealed record ClientEntry(string Factory, string ClientId, object Config);

public sealed record TradingNodeConfig
{
    public TradingRuntimeConfig TradingRuntime { get; init; } = new() { Environment = TradingEnvironment.Live };

    public IReadOnlyList<ClientEntry> DataClients { get; init; } = [];

    public IReadOnlyList<ClientEntry> ExecutionClients { get; init; } = [];

    public IReadOnlyList<StrategyDefinition> Strategies { get; init; } = [];

    /// <summary>
    /// How this node turns a path into a strategy, for one added while it runs (R5.10).
    ///
    /// <para>
    /// What a path means belongs to the host: a strategy document, a definition naming a plugin, something of its own.
    /// It is given as a function rather than built in because a node must not have to know about documents to be able
    /// to run one - and because a path, not a document, is what crosses a control channel. The node reads its own
    /// files, as it does with its keys.
    /// </para>
    /// </summary>
    public Func<string, Strategy>? StrategyFromPath { get; init; }

    public IReadOnlyList<RuntimeModuleDefinition> RuntimeModules { get; init; } = [];

    public IReadOnlyList<OrderScheduleDefinition> OrderSchedules { get; init; } = [];

    public bool ReconcileOnStart { get; init; } = true;

    private TimeSpan? _reconciliationLookback;

    /// <summary>An explicit node lookback overrides the order coordinator's configured lookback.</summary>
    public TimeSpan ReconciliationLookback
    {
        get => _reconciliationLookback ?? TradingRuntime.OrderCoordinator.ReconciliationLookback;
        init => _reconciliationLookback = value;
    }

    /// <summary>
    /// How often the node checks itself against its venues while it runs. Zero, the default, leaves it to the check at
    /// start-up: a mass status costs a request to every venue and some of them count those, so a host says how often
    /// it is worth paying for. What it buys is a node that notices a fill it never received, an order it did not know
    /// about and a position it is not carrying, rather than trading on a picture that has quietly gone stale.
    /// <para>
    /// Every check after the first looks back only as far as the one before it, with one interval of overlap, because
    /// what it is looking for is what has changed since; the check at start-up is the one that looks back over
    /// <see cref="ReconciliationLookback"/>.
    /// </para>
    /// </summary>
    public TimeSpan ReconciliationInterval { get; init; } = TimeSpan.Zero;

    private static readonly TimeSpan _defaultTimeout = TimeSpan.FromSeconds(30);

    public TimeSpan ConnectionTimeout { get; init; } = _defaultTimeout;

    // Waiting indefinitely for a transport to connect must not suppress all subsequent order checks.
    internal TimeSpan AcknowledgementTimeout => ConnectionTimeout == Timeout.InfiniteTimeSpan ? _defaultTimeout : ConnectionTimeout;

    public bool CancelOrdersOnStop { get; init; }

    public bool ClosePositionsOnStop { get; init; }

    public int QueueCapacity { get; init; } = 100_000;

    public string? PluginDirectory { get; init; }

    /// <summary>Interval for heartbeat log lines; zero disables them.</summary>
    public TimeSpan HeartbeatInterval { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Starts the node with its trading halted: it runs, it sees data, and it places nothing until a host releases
    /// it. A supervising application that wants to look before anything trades starts the node this way.
    /// </summary>
    public bool StartHalted { get; init; }

    /// <summary>
    /// Subscribes quotes so that whatever watches this node has a moving price. A strategy on bars alone gives a
    /// monitor nothing but the last candle close, which between bars reads as a stalled node. The quotes are cached
    /// and reported; no strategy receives them, because a strategy is given the data it asked for and nothing else.
    /// </summary>
    public bool DisplayPrices { get; init; }

    /// <summary>
    /// The instruments to show a price for. Left empty, a node showing prices takes the instruments it was given -
    /// which is what a host adds for the strategies it runs - up to
    /// <see cref="TradingNode.MaxDisplayPriceInstruments"/>; past that it asks to be told, because a node holding a
    /// venue's whole catalogue must not open a quote stream per instrument to draw one price.
    /// </summary>
    public IReadOnlyList<MarketKey> DisplayPriceInstruments { get; init; } = [];

    /// <summary>Where the node keeps its journal and the state of its strategies; null keeps nothing.</summary>
    public NodeStoreConfig? Store { get; init; }
}

/// <summary>
/// A live (or sandbox) trading system: builds the tradingRuntime on a live clock, creates clients from factories,
/// reconciles with venues, runs strategies, and shuts down cleanly.
/// </summary>
public sealed class TradingNode : IAsyncDisposable
{
    private readonly TradingNodeConfig _config;
    private readonly PluginRegistry _registry;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger _log;
    private readonly LiveTradingRuntimeLoop _loop;
    private readonly LiveClock _clock;
    private readonly TradingRuntime _tradingRuntime;
    private readonly NodeStore? _store;
    private readonly List<(string Topic, Action<object> Handler)> _journalTopics = new();
    private readonly List<IDataClient> _dataClients = new();
    private readonly List<IExecutionClient> _executionClients = new();
    private readonly List<Strategy> _strategies = new();
    private readonly List<MarketKey> _displayPrices = new();
    private bool _built;
    private volatile bool _running;
    private readonly object _lifecycle = new();
    private Task? _starting;
    private Task? _stopping;
    private int _requestedShutdown;
    private bool _disposed;

    public TradingNode(TradingNodeConfig config, PluginRegistry? registry = null, ILoggerFactory? loggerFactory = null, ICacheDatabase? cacheDatabase = null)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        if (config.TradingRuntime?.Environment is not (TradingEnvironment.Live or TradingEnvironment.Sandbox))
        {
            throw new ArgumentException("Set tradingRuntime.environment to sandbox or live for a trading node.", nameof(config));
        }
        if (config.DataClients is null || config.ExecutionClients is null || config.Strategies is null
            || config.RuntimeModules is null || config.OrderSchedules is null || config.DisplayPriceInstruments is null)
        {
            throw new ArgumentException("Trading node client, strategy, module, schedule and display lists must be arrays.", nameof(config));
        }

        if (config.ReconciliationLookback < TimeSpan.Zero || config.ReconciliationInterval < TimeSpan.Zero
            || config.HeartbeatInterval < TimeSpan.Zero
            || (config.ConnectionTimeout < TimeSpan.Zero && config.ConnectionTimeout != Timeout.InfiniteTimeSpan))
        {
            throw new ArgumentOutOfRangeException(nameof(config), "Negative reconciliation and timer intervals are not valid.");
        }

        _registry = registry ?? new PluginRegistry();
        _loggerFactory = loggerFactory ?? NullLoggerFactory.Instance;
        _log = _loggerFactory.CreateLogger<TradingNode>();
        if (config.Store is { } storeConfig)
        {
            _store = new NodeStore(storeConfig, _loggerFactory);
            _loggerFactory = new JournalLoggerFactory(_loggerFactory, _store, () => UnixNanos.FromDateTimeOffset(DateTimeOffset.UtcNow));
            _log = _loggerFactory.CreateLogger<TradingNode>();
        }

        _loop = new LiveTradingRuntimeLoop(config.QueueCapacity, _loggerFactory);
        _clock = new LiveClock(handler => _loop.Post(handler.Handle));
        _tradingRuntime = new TradingRuntime(config.TradingRuntime, _clock, _loggerFactory, cacheDatabase, _loop.Post);
        if (config.ReconciliationInterval > TimeSpan.Zero)
        {
            _tradingRuntime.MessageBus.Subscribe(Topics.AllOrderEvents, TrackExecution);
            _tradingRuntime.MessageBus.Subscribe(Topics.AllPositionEvents, TrackExecution);
        }

        if (config.PluginDirectory is { } pluginDir)
        {
            foreach (IPlugin plugin in PluginLoader.LoadFromDirectory(pluginDir))
            {
                _registry.AddPlugin(plugin);
            }
        }
    }

    public TradingNodeConfig Config => _config;

    public TradingRuntime TradingRuntime => _tradingRuntime;

    public PluginRegistry Registry => _registry;

    public LiveTradingRuntimeLoop Loop => _loop;

    /// <summary>The node's journal and saved state, or null when nothing is kept.</summary>
    public NodeStore? Store => _store;

    public ModuleHostId ModuleHostId => _tradingRuntime.ModuleHostId;

    public bool IsRunning => _running;

    public IReadOnlyList<IDataClient> DataClients => _dataClients;

    public IReadOnlyList<IExecutionClient> ExecutionClients => _executionClients;

    // ----- Prices for whoever is watching -----

    /// <summary>
    /// How many instruments a node subscribes display quotes for when it was not told which ones. A price to look at
    /// is worth one subscription an instrument, not a venue's whole catalogue.
    /// </summary>
    public const int MaxDisplayPriceInstruments = 25;

    /// <summary>The instruments this node is showing a price for; empty unless it was asked to show prices.</summary>
    public IReadOnlyList<MarketKey> DisplayPriceInstruments => _displayPrices;

    /// <summary>
    /// Subscribes the quotes a monitor needs to draw a moving price. Only the data command is sent: nothing
    /// subscribes to the quote topic on a strategy's behalf, so the ticks are cached and published for whoever is
    /// already listening and reach no strategy that did not ask for them.
    /// </summary>
    private void SubscribeDisplayPrices()
    {
        IReadOnlyList<MarketKey> named = _config.DisplayPriceInstruments;
        if (named.Count == 0)
        {
            List<MarketKey> held = _tradingRuntime.Cache.Instruments().Select(i => i.Id).Distinct().ToList();
            if (held.Count > MaxDisplayPriceInstruments)
            {
                _log.LogError(
                    "Display prices: this node holds {Count} instruments, more than the {Max} it will subscribe unasked. Name the instruments to show in DisplayPriceInstruments.",
                    held.Count, MaxDisplayPriceInstruments);
                return;
            }

            named = held;
        }

        if (named.Count == 0)
        {
            _log.LogInformation("Display prices: this node holds no instruments, so there is no price to show");
            return;
        }

        foreach (MarketKey marketKey in named.Distinct())
        {
            _tradingRuntime.MessageBus.Send(Core.Model.Commands.Endpoints.MarketDataServiceExecute,
                new SubscribeQuoteTicks(marketKey, null, Guid.NewGuid(), _tradingRuntime.Clock.Timestamp));
            _displayPrices.Add(marketKey);
        }

        if (_displayPrices.Count > 0)
        {
            _log.LogInformation("Display prices: quotes subscribed for {Instruments}", string.Join(", ", _displayPrices));

            // A sandbox venue matches on the data it sees, quotes included, so saying so is better than letting
            // someone wonder why the same run fills differently once it has a price to look at.
            if (_tradingRuntime.Environment == TradingEnvironment.Sandbox)
            {
                _log.LogWarning("Display prices: this is a sandbox node, so its venue matches on these quotes as well as on the bars");
            }
        }
    }

    /// <summary>Gives the display quotes back, so a node that stops leaves no subscription behind it.</summary>
    private void UnsubscribeDisplayPrices()
    {
        foreach (MarketKey marketKey in _displayPrices)
        {
            _tradingRuntime.MessageBus.Send(Core.Model.Commands.Endpoints.MarketDataServiceExecute,
                new UnsubscribeQuoteTicks(marketKey, null, Guid.NewGuid(), _tradingRuntime.Clock.Timestamp));
        }

        _displayPrices.Clear();
    }

    // ----- The switch -----

    /// <summary>What the node's risk engine is doing with orders: active, reducing only, or halted.</summary>
    public TradingState TradingState => _tradingRuntime.OrderPolicy.TradingState;

    /// <summary>Whether the node is halted: it is running, and it is placing nothing.</summary>
    public bool IsHalted => TradingState == TradingState.Halted;

    /// <summary>
    /// Stops the node trading without stopping the node. Every order a strategy submits from here is denied with
    /// TRADING_HALTED, and the strategies keep running, keep their state and keep seeing data, so a host can look at
    /// what happened and let the node go again. What is already resting is left alone unless it is asked for:
    /// <paramref name="cancelOrders"/> takes the resting orders back and <paramref name="closePositions"/> flattens
    /// with reduce-only market orders, both of which happen before the halt is in force - a halt that denied the
    /// orders closing the book would be a switch nobody could use.
    /// </summary>
    public void Halt(bool cancelOrders = false, bool closePositions = false, string? reason = null)
    {
        // On the tradingRuntime thread, like every other command a host sends: it reads the cache and submits orders.
        _loop.Post(() =>
        {
            try
            {
                if (cancelOrders || closePositions)
                {
                    _tradingRuntime.OrderPolicy.SetTradingState(TradingState.Reducing);
                    FlattenOnLoop(cancelOrders, closePositions);
                }
            }
            finally
            {
                _tradingRuntime.OrderPolicy.SetTradingState(TradingState.Halted);
            }
            _log.LogWarning("Trading node {ModuleHostId} halted{Reason} (cancelOrders={Cancel}, closePositions={Close})",
                ModuleHostId, reason is null ? string.Empty : ": " + reason, cancelOrders, closePositions);
        });
    }

    internal void FlattenOnLoop(bool cancelOrders, bool closePositions)
    {
        void Dispatch(SubmitOrder command, Action send)
        {
            var account = command.PositionId is { } id ? _tradingRuntime.Cache.Position(id)?.AccountId : null;
            var recovery = _executionClients.OfType<Sandbox.SandboxExecutionClient>().FirstOrDefault(c =>
                c.RecoveryCloseOnly && c.Venue == command.MarketKey.Venue && c.AccountId == account);
            if (recovery is null)
            {
                send();
            }
            else
            {
                recovery.SendRecoveryReduction(command, send);
            }
        }

        foreach (Strategy strategy in _tradingRuntime.ModuleHost.Strategies)
        {
            Backtest.PaperShutdown.Flatten(strategy, _tradingRuntime, cancelOrders, closePositions, Dispatch);
        }

        Backtest.PaperShutdown.FlattenExternal(_tradingRuntime, cancelOrders, closePositions, Dispatch);
    }

    internal void RequestShutdownActions(bool cancelOrders, bool closePositions) =>
        Interlocked.Or(ref _requestedShutdown, (cancelOrders ? 1 : 0) | (closePositions ? 2 : 0));

    /// <summary>Lets a halted node trade again. A node that was not halted is left as it is.</summary>
    public void Resume()
    {
        if (_executionClients.Any(client => client is Sandbox.SandboxExecutionClient { RecoveryCloseOnly: true }))
        {
            throw new InvalidOperationException("Cannot release a recovery-only venue.");
        }
        _loop.Post(() =>
        {
            if (_tradingRuntime.OrderPolicy.TradingState == TradingState.Active)
            {
                return;
            }

            foreach (var sandbox in _executionClients.OfType<Sandbox.SandboxExecutionClient>())
            {
                sandbox.RequireFreshMarket();
            }
            _tradingRuntime.OrderPolicy.SetTradingState(TradingState.Active);
            _log.LogWarning("Trading node {ModuleHostId} released", ModuleHostId);
        });
    }

    /// <summary>
    /// Replaces what the node's risk engine enforces - the loss and exposure limits and the caps - while it runs.
    /// This is how a host applies a limit to a node it did not configure, without restarting a strategy.
    /// </summary>
    public void SetLimits(RiskLimits limits)
    {
        ArgumentNullException.ThrowIfNull(limits);
        _loop.Post(() => _tradingRuntime.OrderPolicy.SetLimits(limits));
    }

    // ----- Building -----

    /// <summary>
    /// Creates clients and strategies from configuration. Called automatically by <see cref="StartAsync"/>.
    /// </summary>
    public void Build()
    {
        if (_built)
        {
            return;
        }

        int dataCount = _dataClients.Count;
        int executionCount = _executionClients.Count;
        var host = _tradingRuntime.ModuleHost;
        var existing = host.AllComponents.ToHashSet();
        try
        {
            foreach (ClientEntry entry in _config.DataClients)
            {
                if (!_registry.DataClientFactories.TryGetValue(entry.Factory, out IDataClientFactory? factory))
                {
                    throw new InvalidOperationException($"No data client factory registered for '{entry.Factory}'.");
                }

                DataClientConfig config = CoerceConfig<DataClientConfig>(entry, factory.ConfigType);
                EnsureVenueDoes(entry, config, c => c.MarketData, "market data");
                IDataClient client = factory.Create(new ClientId(entry.ClientId), config, _tradingRuntime.Services);
                AddDataClient(client);
            }

            foreach (ClientEntry entry in _config.ExecutionClients)
            {
                if (!_registry.ExecutionClientFactories.TryGetValue(entry.Factory, out IExecutionClientFactory? factory))
                {
                    throw new InvalidOperationException($"No execution client factory registered for '{entry.Factory}'.");
                }

                ExecutionClientConfig config = CoerceConfig<ExecutionClientConfig>(entry, factory.ConfigType);
                EnsureVenueDoes(entry, config, c => c.Execution, "execution");
                IExecutionClient client = factory.Create(new ClientId(entry.ClientId), config, _tradingRuntime.Services);
                AddExecutionClient(client);
            }

            foreach (RuntimeModuleDefinition definition in _config.RuntimeModules)
            {
                _tradingRuntime.ModuleHost.AddRuntimeModule(_registry.CreateRuntimeModule(definition));
            }

            foreach (OrderScheduleDefinition definition in _config.OrderSchedules)
            {
                _tradingRuntime.ModuleHost.AddOrderSchedule(_registry.CreateOrderSchedule(definition));
            }

            foreach (StrategyDefinition definition in _config.Strategies)
            {
                AddStrategy(_registry.CreateStrategy(definition));
            }

            _built = true;
        }
        catch
        {
            // Leave registrations the caller supplied before Build intact. Removing a strategy
            // also detaches its claims and any schedules requested only by that strategy.
            foreach (var strategy in host.Strategies.Where(s => !existing.Contains(s)).Reverse().ToArray())
            {
                RemoveStrategy(strategy.StrategyId);
            }
            foreach (var schedule in host.OrderSchedules.Where(s => !existing.Contains(s)).Reverse().ToArray())
            {
                host.RemoveOrderSchedule(schedule);
            }
            foreach (var module in host.RuntimeModules.Where(m => !existing.Contains(m)).Reverse().ToArray())
            {
                host.RemoveRuntimeModule(module.RuntimeModuleId);
            }

            while (_executionClients.Count > executionCount)
            {
                var client = _executionClients[^1];
                _executionClients.RemoveAt(_executionClients.Count - 1);
                _tradingRuntime.OrderCoordinator.DeregisterClient(client);
                if (client is Core.Common.IComponent component) { component.Dispose(); }
                else { (client as IDisposable)?.Dispose(); }
            }
            while (_dataClients.Count > dataCount)
            {
                var client = _dataClients[^1];
                _dataClients.RemoveAt(_dataClients.Count - 1);
                _tradingRuntime.MarketDataService.DeregisterClient(client);
                if (client is Core.Common.IComponent component) { component.Dispose(); }
                else { (client as IDisposable)?.Dispose(); }
            }
            throw;
        }
    }

    /// <summary>
    /// Refuses a client whose venue family does not declare what it is being built to do.
    /// <para>
    /// A host reads the declaration and does not offer what a venue will not do, which is the better message and the
    /// earlier one. It is not the only door: a node assembled by hand, or from a configuration file, or by a script
    /// arrives here having read nothing, and would start, connect and then be quiet for a reason appearing in no
    /// report. So the same fact is checked where every node passes, whatever built it.
    /// </para>
    /// <para>
    /// The venue is found by name among the registered plugins. A venue that declares nothing - a history service,
    /// or a plugin that brings no venue at all - is not checked, because there is nothing to check it against.
    /// </para>
    /// </summary>
    private void EnsureVenueDoes(ClientEntry entry, object config, Func<VenueCapabilities, bool> capability, string what)
    {
        VenueDescriptor? venue = _registry.Plugins
            .OfType<IVenuePlugin>()
            .Select(p => p.Describe())
            .FirstOrDefault(v => string.Equals(v.Venue.Value, entry.Factory, StringComparison.OrdinalIgnoreCase));

        if (venue is not null)
        {
            CapabilityGuard.EnsureDeclared(venue, config, capability, what, entry.ClientId);
        }
    }

    private static T CoerceConfig<T>(ClientEntry entry, Type expected) where T : class
    {
        object? config = entry.Config;
        if (config is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            // Read defaults through the same strict contract so required settings still fail.
            try
            {
                return JsonSerializer.Deserialize("{}", expected, BytexJson.Strict) as T
                    ?? throw new InvalidOperationException($"Client {entry.ClientId} requires {expected.Name}.");
            }
            catch (JsonException e)
            {
                throw new InvalidOperationException($"Client {entry.ClientId} requires a {expected.Name} configuration: {e.Message}", e);
            }
        }

        if (config is T typed && expected.IsInstanceOfType(config))
        {
            return typed;
        }

        if (config is System.Text.Json.JsonElement element)
        {
            // Strict, because this is the part of a node's configuration a person writes by hand and the part where
            // being wrong is most expensive: a client's own settings. A member this client does not have is a setting
            // somebody believed they had made, and skipping it silently is how `"testnet": true` produced a node that
            // traded the real venue without a word. The type is named in the message because "unknown member" alone
            // does not tell anybody which of a node's clients was misconfigured.
            object? deserialized;
            try
            {
                deserialized = System.Text.Json.JsonSerializer.Deserialize(element.GetRawText(), expected, Core.Serialization.BytexJson.Strict);
            }
            catch (System.Text.Json.JsonException e)
            {
                throw new InvalidOperationException(
                    $"This client's configuration has a setting {expected.Name} does not have, so nothing would have read it: {e.Message} "
                    + "Remove it, or correct its spelling. A setting this engine does not know is not a setting.", e);
            }

            if (deserialized is T fromJson)
            {
                return fromJson;
            }
        }

        throw new InvalidOperationException($"Client config of type {config.GetType().Name} cannot be used where {expected.Name} is expected.");
    }

    /// <summary>
    /// Registers a data client built outside configuration.
    /// </summary>
    public void AddDataClient(IDataClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        _tradingRuntime.MarketDataService.RegisterClient(client);
        try
        {
            client.AttachSink(new DispatchingDataSink(_tradingRuntime.MarketDataService, _loop));
            _dataClients.Add(client);
        }
        catch
        {
            _tradingRuntime.MarketDataService.DeregisterClient(client);
            throw;
        }
    }

    /// <summary>
    /// Registers an execution client built outside configuration.
    /// </summary>
    public void AddExecutionClient(IExecutionClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        if (_config.Store is { } store && client is Sandbox.SandboxExecutionClient sandbox)
        {
            if (_tradingRuntime.OrderPolicy.IsBypassed || !_config.ReconcileOnStart)
            {
                throw new InvalidOperationException("Durable Paper execution requires enforced order policy and startup reconciliation.");
            }

            sandbox.AttachDurableStore(store.Directory, _config.StartHalted,
                () => _tradingRuntime.OrderPolicy.SetTradingState(TradingState.Halted),
                () => _tradingRuntime.OrderPolicy.TradingState == TradingState.Halted);
        }

        bool registered = false;
        try
        {
            _tradingRuntime.OrderCoordinator.RegisterClient(client);
            registered = true;
            client.AttachSink(new DispatchingExecutionSink(_tradingRuntime.OrderCoordinator, _loop));
            _executionClients.Add(client);
        }
        catch
        {
            if (registered) { _tradingRuntime.OrderCoordinator.DeregisterClient(client); }
            if (_config.Store is not null && client is Sandbox.SandboxExecutionClient rejected) { rejected.Dispose(); }
            throw;
        }
    }

    public void AddStrategy(Strategy strategy)
    {
        ArgumentNullException.ThrowIfNull(strategy);
        _tradingRuntime.ModuleHost.AddStrategy(strategy);
        _strategies.Add(strategy);
    }

    /// <summary>
    /// Takes a strategy off this node (R5.10). It has to be stopped first; see <see cref="Control.NodeController"/>,
    /// which is what a host uses and which says what happens to the orders and positions it was holding.
    /// </summary>
    /// <returns>Whether there was such a strategy to remove.</returns>
    public bool RemoveStrategy(StrategyId id)
    {
        if (!_tradingRuntime.ModuleHost.RemoveStrategy(id))
        {
            return false;
        }

        _strategies.RemoveAll(s => s.StrategyId == id);
        return true;
    }

    public void AddRuntimeModule(RuntimeModule runtimeModule) => _tradingRuntime.ModuleHost.AddRuntimeModule(runtimeModule);

    public void AddInstrument(Instrument instrument) => _tradingRuntime.Cache.AddInstrument(instrument);

    // ----- Lifecycle -----

    public Task StartAsync(CancellationToken ct = default)
    {
        lock (_lifecycle)
        {
            if (_starting is { IsCompleted: false })
            {
                return _starting.WaitAsync(ct);
            }

            return _starting = StartCoreAsync(ct);
        }
    }

    private async Task StartCoreAsync(CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_running)
        {
            return;
        }

        Build();
        _loop.Start();
        _log.LogInformation("Starting trading node {ModuleHostId} ({Environment})", ModuleHostId, _tradingRuntime.Environment);

        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(_config.ConnectionTimeout);

        // What has connected so far. A start that fails leaves the node as it was found, which means closing these:
        // until now a node whose second client timed out kept the first one's socket open, and neither StopAsync nor
        // DisposeAsync would close it, because a node that never finished starting was never "running".
        List<IDataClient> connectedData = new();
        List<IExecutionClient> connectedExecution = new();
        try
        {
            if (_config.StartHalted)
            {
                await _loop.InvokeAsync(() => _tradingRuntime.OrderPolicy.SetTradingState(TradingState.Halted)).ConfigureAwait(false);
                _log.LogWarning("Trading node {ModuleHostId} starts halted: it will place nothing until it is released", ModuleHostId);
            }

            foreach (IDataClient client in _dataClients)
            {
                await _loop.InvokeAsync(() => StartComponent(client)).ConfigureAwait(false);
                await client.ConnectAsync(timeout.Token).ConfigureAwait(false);
                connectedData.Add(client);
            }

            foreach (IExecutionClient client in _executionClients)
            {
                await _loop.InvokeAsync(() => StartComponent(client)).ConfigureAwait(false);
                await client.ConnectAsync(timeout.Token).ConfigureAwait(false);
                connectedExecution.Add(client);
            }

            if (_store is not null)
            {
                await _loop.InvokeAsync(JournalEvents).ConfigureAwait(false);
            }

            if (_config.ReconcileOnStart)
            {
                try
                {
                    await ReconcileAsync(timeout.Token).ConfigureAwait(false);
                }
                catch (Exception e)
                {
                    // Recorded before it is rethrown, so that a node which failed to start still says why on the
                    // page rather than only in a log a host may never read.
                    await _loop.InvokeAsync(() => _tradingRuntime.OrderCoordinator.RecordReconciliationFailure(e.Message)).ConfigureAwait(false);
                    throw;
                }
            }

            if (_store is { RestoresState: true })
            {
                await _loop.InvokeAsync(RestoreSavedState).ConfigureAwait(false);
            }

            await _loop.InvokeAsync(_tradingRuntime.Start).ConfigureAwait(false);
            if (_config.DisplayPrices)
            {
                await _loop.InvokeAsync(SubscribeDisplayPrices).ConfigureAwait(false);
            }

            if (_config.HeartbeatInterval > TimeSpan.Zero)
            {
                _clock.SetTimer("node-heartbeat", _config.HeartbeatInterval, callback: _ => Heartbeat());
            }

            if (_config.ReconciliationInterval > TimeSpan.Zero)
            {
                _clock.SetTimer(ReconcileTimer, _config.ReconciliationInterval, callback: _ => ReconcileAgain());
                _log.LogInformation("Trading node {ModuleHostId} will check itself against its venues every {Interval}", ModuleHostId, _config.ReconciliationInterval);
            }

            if (_store is not null && _config.Store!.SaveInterval > TimeSpan.Zero)
            {
                _clock.SetTimer(SaveTimer, _config.Store.SaveInterval, callback: _ => SaveStateNow());
                _log.LogInformation("Trading node {ModuleHostId} will save what its strategies know every {Interval}", ModuleHostId, _config.Store.SaveInterval);
            }
        }
        catch (Exception e)
        {
            _log.LogError(e, "Trading node {ModuleHostId} failed to start; disconnecting what had connected", ModuleHostId);
            await AbandonStartAsync(connectedData, connectedExecution).ConfigureAwait(false);
            throw;
        }

        _running = true;
        _log.LogInformation("Trading node {ModuleHostId} running with {Strategies} strategies", ModuleHostId, _tradingRuntime.ModuleHost.Strategies.Count);
    }

    /// <summary>
    /// Puts back what a failed start had already done: the clients that connected are disconnected and the heartbeat
    /// is cancelled. The tradingRuntime loop is left running and idle, because its thread cannot be started a second time and
    /// a caller may well try to start again; disposing the node ends it. Nothing here throws - the caller is already
    /// carrying an exception, and a failure to clean up is logged rather than hiding what went wrong first.
    /// </summary>
    private async Task AbandonStartAsync(List<IDataClient> connectedData, List<IExecutionClient> connectedExecution)
    {
        _clock.CancelTimer("node-heartbeat");
        _clock.CancelTimer(ReconcileTimer);
        _clock.CancelTimer(SaveTimer);

        await _loop.InvokeAsync(() =>
        {
            Cleanup(UnsubscribeDisplayPrices, "display prices");
            if (_tradingRuntime.IsRunning || _tradingRuntime.MarketDataService.IsRunning)
            {
                Cleanup(_tradingRuntime.Stop, "trading runtime");
            }
        }).ConfigureAwait(false);

        foreach (IExecutionClient client in connectedExecution)
        {
            try
            {
                await client.DisconnectAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                _log.LogWarning(e, "Execution client {ClientId} failed to disconnect after a failed start", client.ClientId);
            }
        }

        foreach (IDataClient client in connectedData)
        {
            try
            {
                await client.DisconnectAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                _log.LogWarning(e, "Data client {ClientId} failed to disconnect after a failed start", client.ClientId);
            }
        }

        // ConnectAsync may have failed after StartComponent. Stop those components
        // too, without disconnecting a client that never opened a connection.
        await _loop.InvokeAsync(() =>
        {
            foreach (var client in _executionClients) { StopComponent(client); }
            foreach (var client in _dataClients) { StopComponent(client); }
            StopJournal();
        }).ConfigureAwait(false);

        void StopComponent(Core.Common.IComponent component)
        {
            if (component.State is ComponentState.Running or ComponentState.Degraded)
            {
                Cleanup(component.Stop, "client");
            }
        }

        void Cleanup(Action undo, string resource)
        {
            try { undo(); }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                _log.LogWarning(e, "Could not stop {Resource} after failed startup", resource);
            }
        }
    }

    private static void StartComponent(Core.Common.IComponent component)
    {
        if (component.State is ComponentState.Ready or ComponentState.Stopped)
        {
            component.Start();
        }
    }

    private const string ReconcileTimer = "node-reconcile";

    private const string SaveTimer = "node-save";

    /// <summary>What the clock's repeating timers are filed under in the node's own state.</summary>
    private const string ClockState = "clock";

    /// <summary>Whether a check is under way: 1 while it is. A check that overlaps the one before it asks a venue the
    /// same question twice and applies the older answer second, so one runs at a time.</summary>
    private int _reconciling;

    /// <summary>Where the last check looked back to, so the next one carries on from there.</summary>
    private UnixNanos? _reconciledTo;
    private UnixNanos? _unverifiedFrom;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<AccountId, long> _executionRevisions = new();

    private void TrackExecution(object message)
    {
        var (venue, account) = message switch
        {
            OrderEvent e => (e.MarketKey.Venue, e.AccountId),
            PositionEvent e => (e.MarketKey.Venue, e.AccountId),
            _ => throw new ArgumentException("Expected an execution event.", nameof(message)),
        };
        if (account is { } id)
        {
            _executionRevisions.AddOrUpdate(id, 1, (_, value) => value + 1);
            return;
        }

        foreach (var client in _executionClients.Where(c => c.Venue == venue))
        {
            _executionRevisions.AddOrUpdate(client.AccountId, 1, (_, value) => value + 1);
        }
    }

    private bool RecentInflight(IExecutionClient client, UnixNanos now) =>
        _tradingRuntime.Cache.OrdersInflight().Any(o =>
            (o.AccountId is { } account ? account == client.AccountId : o.MarketKey.Venue == client.Venue) &&
            o.TsLast.Add(_config.AcknowledgementTimeout) > now);

    /// <summary>
    /// The periodic check. It runs on the tradingRuntime thread, where the cache can be read, and does the venue calls on a
    /// thread of its own, because the tradingRuntime thread must not wait on a network.
    /// </summary>
    private void ReconcileAgain()
    {
        if (!_running)
        {
            return;
        }

        if (Interlocked.CompareExchange(ref _reconciling, 1, 0) != 0)
        {
            _log.LogDebug("Skipping the check against the venues: the one before it has not finished");
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await ReconcileAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                _log.LogError(e, "The periodic check against the venues failed");

                // Counted, not only logged: a node whose every check fails otherwise looks exactly like one
                // reconciling cleanly with nothing to correct - checks nothing, differences nothing, running.
                try
                {
                    await _loop.InvokeAsync(() => _tradingRuntime.OrderCoordinator.RecordReconciliationFailure(e.Message)).ConfigureAwait(false);
                }
                catch (System.Threading.Channels.ChannelClosedException) { /* Stop drained the runtime loop. */ }
            }
            finally
            {
                Interlocked.Exchange(ref _reconciling, 0);
            }
        });
    }

    private async Task ReconcileAsync(CancellationToken ct)
    {
        // The first check looks back over the whole lookback; every one after it carries on from where the last one
        // looked, with an interval of overlap so nothing falls between two checks.
        UnixNanos now = _clock.Timestamp;
        UnixNanos since = _unverifiedFrom ?? (_reconciledTo is { } last && _config.ReconciliationInterval > TimeSpan.Zero
            ? last - _config.ReconciliationInterval
            : now - _config.ReconciliationLookback);
        _unverifiedFrom = since;
        bool complete = true;
        bool periodic = _running;
        foreach (IExecutionClient client in _executionClients)
        {
            try
            {
                long revision = _executionRevisions.GetValueOrDefault(client.AccountId);
                if (periodic && await _loop.InvokeAsync(() => RecentInflight(client, _clock.Timestamp)).ConfigureAwait(false))
                {
                    complete = false;
                    continue;
                }
                ExecutionMassStatus? status = await client.GenerateMassStatusAsync(since, ct).ConfigureAwait(false);
                if (status is null)
                {
                    if (client is Sandbox.SandboxExecutionClient { OwnsDurableStore: true })
                    {
                        throw new InvalidDataException("Durable sandbox did not provide its reconciliation report.");
                    }
                    _log.LogInformation("Execution client {ClientId} provided no mass status; skipping reconciliation", client.ClientId);
                    continue;
                }

                status = await WithClosedOrdersAsync(client, status, ct).ConfigureAwait(false);
                bool applied = await _loop.InvokeAsync(() =>
                {
                    if (periodic && (!_running || revision != _executionRevisions.GetValueOrDefault(client.AccountId)
                        || RecentInflight(client, _clock.Timestamp)))
                    {
                        _log.LogDebug("Discarding an outdated reconciliation report from {ClientId}", client.ClientId);
                        return false;
                    }

                    var coordinator = _tradingRuntime.OrderCoordinator;
                    long failures = coordinator.ReconciliationFailures;
                    coordinator.ReconcileMassStatus(status);
                    if (client is Sandbox.SandboxExecutionClient sandbox) { sandbox.OnHostReconciled(); }
                    return failures == coordinator.ReconciliationFailures;
                }).ConfigureAwait(false);
                complete &= applied;
            }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _log.LogError(e, "Reconciliation with {ClientId} failed", client.ClientId);
                if (client is Sandbox.SandboxExecutionClient { OwnsDurableStore: true }) { throw; }
                complete = false;
                await _loop.InvokeAsync(() => _tradingRuntime.OrderCoordinator.RecordReconciliationFailure(e.Message)).ConfigureAwait(false);
            }
        }

        if (complete)
        {
            _reconciledTo = now;
            _unverifiedFrom = null;
        }
    }

    /// <summary>
    /// A mass status lists what the venue is working. An order this node holds open that is no longer on that list
    /// may have been cancelled while nobody was listening, and only asking for it by name says so.
    /// <para>
    /// Only a cancellation that brings no quantity this check cannot show is taken. The positions of the mass status
    /// were read before the question was asked: a fill learnt from the answer would be booked and then counted
    /// again against a position that does not have it yet.
    /// </para>
    /// </summary>
    private async Task<ExecutionMassStatus> WithClosedOrdersAsync(IExecutionClient client, ExecutionMassStatus status, CancellationToken ct)
    {
        var unlisted = await _loop.InvokeAsync(() => _tradingRuntime.Cache.OrdersOpen()
            .Where(o => o.AccountId == client.AccountId && o.MarketKey.Venue == client.Venue && o.VenueOrderId is { } venueId
                && !status.OrderReports.Any(r => r.ClientOrderId == o.ClientOrderId || (r.MarketKey == o.MarketKey && r.VenueOrderId == venueId)))
            .Select(o => (o.MarketKey, o.ClientOrderId, VenueOrderId: o.VenueOrderId!.Value,
                Filled: o.FilledQuantity.Value + status.FillsForOrder(o.VenueOrderId!.Value)
                    .Where(f => f.MarketKey == o.MarketKey && !o.Events.OfType<OrderFilled>().Any(applied => applied.TradeId == f.TradeId))
                    .DistinctBy(f => f.TradeId)
                    .Sum(f => f.LastQty.Value)))
            .ToList()).ConfigureAwait(false);

        List<OrderStatusReport> closed = new();
        foreach (var (marketKey, clientOrderId, venueOrderId, filled) in unlisted)
        {
            try
            {
                OrderStatusReport? report = await client.GenerateOrderStatusReportAsync(marketKey, clientOrderId, venueOrderId, ct).ConfigureAwait(false);

                // Only the very order asked about: an answer about a replaced leg of the same client order id must
                // not close the one that is working now.
                if (report is { OrderStatus: OrderStatus.Canceled or OrderStatus.Expired or OrderStatus.Rejected }
                    && report.MarketKey == marketKey && report.VenueOrderId == venueOrderId && report.FilledQuantity.Value <= filled)
                {
                    closed.Add(report with { ClientOrderId = clientOrderId });
                }
            }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                // The order stays as it is and is asked about again at the next check.
                _log.LogWarning(e, "{ClientId} could not say what became of {ClientOrderId}", client.ClientId, clientOrderId);
            }
        }

        return closed.Count == 0 ? status : status with { OrderReports = [.. status.OrderReports, .. closed] };
    }

    private void StopJournal()
    {
        foreach ((string topic, Action<object> handler) in _journalTopics)
        {
            _tradingRuntime.MessageBus.Unsubscribe(topic, handler);
        }
        _journalTopics.Clear();
    }

    // Journal only after clients connect. Subscriptions belong to this startup attempt
    // and stay on the runtime thread through its last acknowledgement.
    private void JournalEvents()
    {
        NodeStore store = _store!;
        Journal(Topics.AllOrderEvents, "orderEvent");
        Journal(Topics.AllPositionEvents, "positionEvent");
        Journal(Topics.AllAccountEvents, "accountEvent");
        Journal("data.custom.*", "strategyData");

        void Journal(string topic, string kind)
        {
            void Handler(object message) => store.Append(new JournalRecord(_clock.Timestamp, kind, Topic: topic,
                Source: message.GetType().Name, Message: message.ToString(), Payload: Payload(message)));

            _tradingRuntime.MessageBus.Subscribe(topic, Handler);
            _journalTopics.Add((topic, Handler));
        }

        JsonElement? Payload(object message)
        {
            try
            {
                return JsonSerializer.SerializeToElement(message, message.GetType(), BytexJson.Options);
            }
            catch (Exception e) when (e is JsonException or NotSupportedException)
            {
                return null;
            }
        }
    }

    /// <summary>
    /// What every runtimeModule and strategy knows, read on the tradingRuntime loop because that is the only thread allowed to ask
    /// them. Writing it is the caller's business and happens off the loop: a node must not stall because a disk is
    /// slow, which is the rule the journal already follows.
    /// </summary>
    private List<(RuntimeModuleId Id, IDictionary<string, byte[]> State)> CollectState()
    {
        List<(RuntimeModuleId, IDictionary<string, byte[]>)> collected = [];
        if (!_config.TradingRuntime.SaveState) { return collected; }
        foreach (RuntimeModule runtimeModule in _tradingRuntime.ModuleHost.Strategies.Cast<RuntimeModule>().Concat(_tradingRuntime.ModuleHost.RuntimeModules))
        {
            // A newly registered strategy has not loaded its stored checkpoint yet.
            if (runtimeModule.State == ComponentState.Ready) { continue; }
            try
            {
                collected.Add((runtimeModule.RuntimeModuleId, runtimeModule.Save()));
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                // One runtimeModule that cannot describe itself must not cost the others their memory.
                _log.LogError(e, "State of {RuntimeModuleId} could not be collected", runtimeModule.RuntimeModuleId);
            }
        }

        return collected;
    }

    /// <summary>
    /// The periodic save. It runs while the node runs, so what a crash loses is bounded by the interval rather than
    /// being everything since the node started.
    /// </summary>
    private void SaveStateNow()
    {
        if (!_running || _store is null)
        {
            return;
        }

        SaveClock();

        if (_stateWrites.IsCompleted)
        {
            _ = SaveStatesAsync(CollectState());
        }
    }

    // Captures are ordered by the runtime thread. Write off-thread in that same order,
    // so a delayed periodic write cannot overwrite a later controller stop.
    private Task _stateWrites = Task.CompletedTask;

    internal Task SaveStatesAsync(IReadOnlyList<(RuntimeModuleId Id, IDictionary<string, byte[]> State)> states)
    {
        if (_store is null) { return Task.CompletedTask; }
        Task previous = _stateWrites;
        _stateWrites = Task.Run(async () =>
        {
            await previous.ConfigureAwait(false);
            foreach (var (id, state) in states)
            {
                try { _store.SaveState(id, state); }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    _log.LogError(e, "Failed to write saved state for {RuntimeModuleId}", id);
                }
            }
        });
        return _stateWrites;
    }

    /// <summary>
    /// Where the clock's repeating timers stood, so that a schedule survives the process. A strategy re-registers its
    /// timers as it starts and <c>SetTimer</c> anchors an interval to "now" when nothing says otherwise - so without
    /// this a four-hourly rule on a node restarted at 03:59 next runs at 07:59 rather than 04:00, and drifts again at
    /// every restart.
    /// </summary>
    private void SaveClock()
    {
        try
        {
            _store!.SaveComponentState(ClockState, JsonSerializer.Serialize(_clock.Schedules(), BytexJson.Options));
        }
        catch (Exception e) when (e is NotSupportedException or JsonException)
        {
            _log.LogError(e, "The clock's schedules could not be saved; timers will start from now if this node restarts");
        }
    }

    /// <summary>
    /// Read before the tradingRuntime starts, because that is when the components owning those timers set them. Firings that
    /// fell while the node was down are not replayed - acting on a four-hour rule hours late acts on a market that
    /// has moved - so the clock lands on the first boundary still ahead and reports how many it passed over.
    /// </summary>
    private void RestoreClock()
    {
        if (_store!.LoadComponentState(ClockState) is not { } json)
        {
            return;
        }

        try
        {
            if (JsonSerializer.Deserialize<Dictionary<string, TimerSchedule>>(json, BytexJson.Options) is { Count: > 0 } schedules)
            {
                _clock.Resume(schedules);
                _log.LogInformation("Trading node {ModuleHostId} resumes {Count} timer schedule(s) where they stood", ModuleHostId, schedules.Count);
            }
        }
        catch (JsonException e)
        {
            _log.LogError(e, "The clock's saved schedules could not be read; timers start from now");
        }
    }

    // Saved state goes into the cache first, which is where an runtimeModule reads it from, and only then is the runtimeModule told to
    // load it: a strategy that saved nothing, or whose state cannot be read, simply starts fresh.
    private void RestoreSavedState()
    {
        RestoreClock();
        foreach (RuntimeModule runtimeModule in _tradingRuntime.ModuleHost.Strategies.Cast<RuntimeModule>().Concat(_tradingRuntime.ModuleHost.RuntimeModules))
        {
            if (_store!.LoadState(runtimeModule.RuntimeModuleId) is not { } state)
            {
                continue;
            }

            try
            {
                _tradingRuntime.Cache.SaveRuntimeModuleState(runtimeModule.RuntimeModuleId, state);
                if (!_config.TradingRuntime.LoadState)
                {
                    runtimeModule.Load();
                }
                _log.LogInformation("Restored the saved state of {RuntimeModuleId}", runtimeModule.RuntimeModuleId);
            }
            catch (Exception e) when (e is InvalidOperationException or NotSupportedException or JsonException or FormatException)
            {
                _log.LogError(e, "Saved state of {RuntimeModuleId} could not be restored; it runs without it", runtimeModule.RuntimeModuleId);
            }
        }
    }

    private void Heartbeat() =>
        _log.LogInformation("Heartbeat: queue {Pending} pending / {Processed} processed, orders open {Open}, positions open {Positions}, data {Data}, events {Events}",
            _loop.Pending, _loop.Processed, _tradingRuntime.Cache.OrdersOpenCount(), _tradingRuntime.Cache.PositionsOpenCount(), _tradingRuntime.MarketDataService.DataCount, _tradingRuntime.OrderCoordinator.EventCount);

    public Task StopAsync(CancellationToken ct = default)
    {
        lock (_lifecycle)
        {
            if (_stopping is { IsCompleted: false })
            {
                return _stopping.WaitAsync(ct);
            }

            return _stopping = StopCoreAsync(ct);
        }
    }

    private async Task StopCoreAsync(CancellationToken ct)
    {
        if (!_running)
        {
            return;
        }

        _log.LogInformation("Stopping trading node {ModuleHostId}", ModuleHostId);
        _clock.CancelTimer("node-heartbeat");
        _clock.CancelTimer(ReconcileTimer);
        _clock.CancelTimer(SaveTimer);

        _tradingRuntime.OrderCoordinator.BeginShutdown();
        int requested = Interlocked.Exchange(ref _requestedShutdown, 0);
        bool cancel = _config.CancelOrdersOnStop || (requested & 1) != 0;
        bool close = _config.ClosePositionsOnStop || (requested & 2) != 0;
        if (cancel || close)
        {
            await _loop.InvokeAsync(() => FlattenOnLoop(cancel, close)).ConfigureAwait(false);
            // Keep the connection and the dispatch loop open for venue acknowledgements.
            await Task.Delay(TimeSpan.FromSeconds(2), ct).ConfigureAwait(false);
            await _loop.InvokeAsync(() =>
            {
                int positions = _tradingRuntime.Cache.PositionsOpenCount();
                int orders = _tradingRuntime.Cache.Orders().Count(o => !o.IsClosed);
                if ((cancel && orders != 0) || (close && positions != 0))
                {
                    _log.LogError("Shutdown deadline reached with {Positions} open positions and {Orders} outstanding orders. Check venue state before restarting.", positions, orders);
                }
            }).ConfigureAwait(false);
        }

        if (_displayPrices.Count > 0)
        {
            await _loop.InvokeAsync(UnsubscribeDisplayPrices).ConfigureAwait(false);
        }

        if (_store is not null)
        {
            SaveClock();
            await _loop.InvokeAsync(() => SaveStatesAsync(CollectState())).Unwrap().ConfigureAwait(false);
        }

        await _loop.InvokeAsync(_tradingRuntime.Stop).ConfigureAwait(false);

        foreach (IExecutionClient client in _executionClients)
        {
            try
            {
                await client.DisconnectAsync(ct).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                _log.LogWarning(e, "Execution client {ClientId} failed to disconnect", client.ClientId);
            }
        }

        foreach (IDataClient client in _dataClients)
        {
            try
            {
                await client.DisconnectAsync(ct).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                _log.LogWarning(e, "Data client {ClientId} failed to disconnect", client.ClientId);
            }
        }

        await _loop.StopAsync().ConfigureAwait(false);
        // Keep journaling through OnStop and the last queued acknowledgements.
        StopJournal();
        _running = false;
        _log.LogInformation("Trading node {ModuleHostId} stopped", ModuleHostId);
        if (_store is not null)
        {
            // The journal is complete by the time the node says it has stopped.
            await _store.FlushAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Starts the node and runs until cancellation, then stops it.
    /// </summary>
    public async Task RunAsync(CancellationToken ct)
    {
        await StartAsync(ct).ConfigureAwait(false);
        try
        {
            await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Shutdown requested.
        }

        await StopAsync(CancellationToken.None).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_running)
        {
            await StopAsync(CancellationToken.None).ConfigureAwait(false);
        }
        else
        {
            // A node that never finished starting still has a tradingRuntime thread waiting for work.
            try
            {
                await _loop.StopAsync().ConfigureAwait(false);
            }
            catch (Exception e)
            {
                _log.LogWarning(e, "TradingRuntime loop failed to stop while disposing a node that was not running");
            }
        }

        if (_store is not null)
        {
            await _store.DisposeAsync().ConfigureAwait(false);
        }

        foreach (var sandbox in _executionClients.OfType<Sandbox.SandboxExecutionClient>()) { sandbox.Dispose(); }
        _tradingRuntime.Dispose();
        _loop.Dispose();
        _clock.Dispose();
    }
}

/// <summary>
/// Helpers for flattening strategies at shutdown without exposing protected strategy members.
/// </summary>
public static class ShutdownHelper
{
    public static void Flatten(Strategy strategy, TradingRuntime tradingRuntime, bool cancelOrders, bool closePositions) =>
        Flatten(strategy, tradingRuntime, cancelOrders, closePositions, null);

    internal static void Flatten(Strategy strategy, TradingRuntime tradingRuntime, bool cancelOrders, bool closePositions,
        Sandbox.SandboxExecutionClient? recovery) =>
        Backtest.PaperShutdown.Flatten(strategy, tradingRuntime, cancelOrders, closePositions,
            recovery is null ? null : recovery.SendRecoveryReduction);
}
