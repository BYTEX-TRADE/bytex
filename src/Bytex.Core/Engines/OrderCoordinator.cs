using System.Globalization;
using Bytex.Core.Adapters;
using Bytex.Core.Caching;
using Bytex.Core.Common;
using Bytex.Core.Messaging;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Model.Reports;
using Microsoft.Extensions.Logging;

namespace Bytex.Core.Engines;

public sealed record OrderCoordinatorConfig
{
    /// <summary>Allow orders for instruments not in the cache (they are rejected otherwise).</summary>
    public bool AllowUnknownInstruments { get; init; }

    /// <summary>Generate position events for fills of orders claimed as external.</summary>
    public bool ManageExternalOrders { get; init; } = true;

    public bool LogEvents { get; init; } = true;

    /// <summary>How far back reconciliation looks for fills when no cached state exists.</summary>
    public TimeSpan ReconciliationLookback { get; init; } = TimeSpan.FromDays(1);
}

/// <summary>
/// Routes trading commands to execution clients, applies execution events to orders and positions,
/// and reconciles cached state with venue reports.
/// </summary>
public sealed class OrderCoordinator : Component, IExecutionClientSink
{
    private const string SplitCloseSuffix = "-C";
    private const string SplitOpenSuffix = "-O";

    private readonly IMessageBus _bus;
    private readonly Cache _cache;
    private readonly OrderCoordinatorConfig _config;
    private readonly Dictionary<ClientId, IExecutionClient> _clients = new();
    private readonly Dictionary<Venue, IExecutionClient> _routing = new();
    private readonly Dictionary<StrategyId, OmsType> _omsTypes = new();
    private readonly Dictionary<MarketKey, StrategyId> _externalClaims = new();
    private int _reconciledPositions;
    private readonly Dictionary<string, int> _positionCounters = new(StringComparer.Ordinal);
    private readonly Dictionary<OrderScheduleId, Action<object>> _orderSchedules = new();
    private IExecutionClient? _defaultClient;
    private int _positionSequence;
    private volatile bool _shuttingDown;

    /// <summary>Stops entry dispatch during shutdown, while permitting bounded position closes.</summary>
    internal void BeginShutdown() => _shuttingDown = true;

    public OrderCoordinator(IMessageBus bus, Cache cache, OrderCoordinatorConfig? config = null)
        : base(new ComponentId("OrderCoordinator"))
    {
        ArgumentNullException.ThrowIfNull(bus);
        ArgumentNullException.ThrowIfNull(cache);
        _bus = bus;
        _cache = cache;
        _config = config ?? new OrderCoordinatorConfig();
        RegisterEndpoint(_bus, Endpoints.OrderCoordinatorExecute, Execute);
        RegisterEndpoint(_bus, Endpoints.OrderCoordinatorProcess, message =>
        {
            if (message is QueryOrderAnswer && Post is { } enqueue)
            {
                enqueue(() => Process(message));
            }
            else
            {
                Process(message);
            }
        });
        foreach (string topic in EmulationTopics)
        {
            _bus.Subscribe(topic, OnPriceForEmulation);
        }
    }

    internal Action<Action>? Post { get; init; }

    public OrderCoordinatorConfig Config => _config;

    public IReadOnlyCollection<ClientId> RegisteredClients => _clients.Keys;

    public IReadOnlyCollection<IExecutionClient> Clients => _clients.Values;

    public long CommandCount { get; private set; }

    public long EventCount { get; private set; }

    /// <summary>How many mass statuses from a venue the engine has reconciled itself against.</summary>
    public long ReconciliationCount { get; private set; }

    /// <summary>
    /// How many times a venue's report and this engine's own record disagreed and the engine took the venue's word:
    /// an order it had never heard of, an order whose state it had wrong, a position it was not carrying. A number
    /// that keeps climbing while a node runs is the node and its venue drifting apart, which is what a host watches.
    /// </summary>
    public long ReconciledDifferences { get; private set; }

    /// <summary>When the engine last reconciled itself against a venue; null until it has.</summary>
    public UnixNanos? LastReconciliation { get; private set; }

    /// <summary>
    /// How many attempts to reconcile against a venue FAILED - the venue refused, the request threw, the node
    /// could not ask at all.
    ///
    /// <para>
    /// Counted separately from <see cref="ReconciliationCount"/> on purpose, because an attempt that never
    /// produced a report is not a reconciliation that found nothing to correct. Without this they are the same
    /// picture: checks nothing, differences nothing, status running - which is exactly how a node that could not
    /// place an order for an hour looked healthy on a page while every signed request was being refused. A number
    /// climbing here is a node that has stopped agreeing with its venue and does not know it.
    /// </para>
    /// </summary>
    public long ReconciliationFailures { get; private set; }

    /// <summary>Why the last attempt failed, or null if none has. Kept so a page can say what went wrong, not only that something did.</summary>
    public string? LastReconciliationError { get; private set; }

    /// <summary>When the last failed attempt was, or null if none has failed.</summary>
    public UnixNanos? LastReconciliationFailure { get; private set; }

    public long PositionIdCount => _positionSequence;

    // ----- Registration -----

    public void RegisterClient(IExecutionClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        if (_clients.ContainsKey(client.ClientId))
        {
            throw new InvalidOperationException($"Execution client {client.ClientId} is already registered.");
        }

        client.AttachSink(this);
        if (client is ExecutionClientBase adapter)
        {
            adapter.CoordinatedFills = true;
        }

        _clients[client.ClientId] = client;
        _routing.TryAdd(client.Venue, client);
        Log.LogInformation("Registered execution client {ClientId} for {Venue}", client.ClientId, client.Venue);
    }

    public void RegisterDefaultClient(IExecutionClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        if (!_clients.ContainsKey(client.ClientId))
        {
            RegisterClient(client);
        }

        _defaultClient = client;
    }

    public void RegisterVenueRouting(Venue venue, IExecutionClient client) => _routing[venue] = client ?? throw new ArgumentNullException(nameof(client));

    public void DeregisterClient(IExecutionClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        _clients.Remove(client.ClientId);
        foreach (Venue venue in _routing.Where(kv => ReferenceEquals(kv.Value, client)).Select(kv => kv.Key).ToList())
        {
            _routing.Remove(venue);
        }

        if (ReferenceEquals(_defaultClient, client))
        {
            _defaultClient = null;
        }
    }

    public void RegisterOmsType(StrategyId strategyId, OmsType omsType) => _omsTypes[strategyId] = omsType;

    public void RegisterExternalOrderClaims(StrategyId strategyId, IEnumerable<MarketKey> marketKeys)
    {
        MarketKey[] requested = marketKeys.ToArray();
        foreach (MarketKey id in requested)
        {
            if (_externalClaims.TryGetValue(id, out StrategyId existing) && existing != strategyId)
            {
                throw new InvalidOperationException($"Instrument {id} is already claimed by {existing}.");
            }
        }

        foreach (MarketKey id in requested)
        {
            _externalClaims[id] = strategyId;
        }
    }

    /// <summary>
    /// Forgets what was registered for a strategy: its position model and the instruments it claimed orders on.
    ///
    /// <para>
    /// The claims are the reason this exists. They are keyed by instrument and refuse a second claimant by name, so a
    /// strategy taken off a running node without this leaves its instruments claimed by something that is no longer
    /// there - and the strategy put on in its place is refused, naming a strategy the operator cannot see.
    /// </para>
    /// </summary>
    public void DeregisterStrategy(StrategyId strategyId)
    {
        _omsTypes.Remove(strategyId);
        foreach (MarketKey claimed in _externalClaims.Where(c => c.Value == strategyId).Select(c => c.Key).ToList())
        {
            _externalClaims.Remove(claimed);
        }
    }

    public void RegisterOrderSchedule(OrderScheduleId id, Action<object> handler) => _orderSchedules[id] = handler ?? throw new ArgumentNullException(nameof(handler));

    public void DeregisterOrderSchedule(OrderScheduleId id) => _orderSchedules.Remove(id);

    public IExecutionClient? ClientFor(ClientId? clientId, Venue venue)
    {
        if (clientId is { } id)
        {
            return _clients.GetValueOrDefault(id);
        }

        if (_routing.TryGetValue(venue, out IExecutionClient? byVenue))
        {
            return byVenue;
        }

        if (_clients.TryGetValue(new ClientId(venue.Value), out IExecutionClient? byName))
        {
            return byName;
        }

        return _defaultClient;
    }

    protected override void OnStart()
    {
        _shuttingDown = false;
        foreach (IExecutionClient client in _clients.Values)
        {
            if (client.State is ComponentState.Ready or ComponentState.Stopped)
            {
                client.Start();
            }
        }

        foreach (Order held in _cache.OrdersEmulated())
        {
            TrackHeld(held);
        }

        foreach (MarketKey key in _emulated.Keys.ToArray())
        {
            Review(key);
        }
    }

    protected override void OnStop()
    {
        ClearHeldTimers();
        foreach (IExecutionClient client in _clients.Values)
        {
            if (client.State is ComponentState.Running or ComponentState.Degraded)
            {
                client.Stop();
            }
        }
    }

    protected override void OnReset()
    {
        _positionCounters.Clear();
        _positionSequence = 0;
        CommandCount = 0;
        EventCount = 0;
        ReconciliationCount = 0;
        ReconciledDifferences = 0;
        LastReconciliation = null;
        ReconciliationFailures = 0;
        LastReconciliationError = null;
        LastReconciliationFailure = null;
        ClearHeldTimers();
        _emulated.Clear();
        _triggerMoved.Clear();
        _cancelOnArrival.Clear();
        _scheduledEntries.Clear();
        _routed.Clear();
        _owners.Clear();
        _reconciledPositions = 0;
    }

    private void ClearHeldTimers()
    {
        foreach (Order held in _cache.OrdersEmulated())
        {
            string timer = HeldExpiryTimer(held);
            if (Clock.TimerNames.Contains(timer)) { Clock.CancelTimer(timer); }
        }
    }

    internal override void DisposeOwnedState()
    {
        ClearHeldTimers();
        foreach (string topic in EmulationTopics)
        {
            _bus.Unsubscribe(topic, OnPriceForEmulation);
        }
    }

    protected override void OnDispose()
    {
        _defaultClient = null;
        foreach (IExecutionClient client in _clients.Values)
        {
            client.Dispose();
        }

        _clients.Clear();
        _routing.Clear();
    }

    // ----- Commands -----

    public void Execute(object message)
    {
        CommandCount++;
        if (message is not TradingCommand command)
        {
            Log.LogError("OrderCoordinator cannot handle {MessageType}", message.GetType().Name);
            return;
        }

        switch (command)
        {
            case SubmitOrder submit:
                HandleSubmitOrder(submit);
                break;
            case SubmitOrderList list:
                HandleSubmitOrderList(list);
                break;
            case ModifyOrder modify:
                HandleModifyOrder(modify);
                break;
            case CancelOrder cancel:
                HandleCancelOrder(cancel);
                break;
            case CancelAllOrders cancelAll:
                HandleCancelAll(cancelAll);
                break;
            case BatchCancelOrders batch:
                HandleBatchCancel(batch);
                break;
            case QueryOrder query:
                Route(query, (c, ct) => c.QueryOrderAsync(query, ct));
                break;
        }
    }

    /// <summary>
    /// Orders whose submission has gone to a venue and which the venue has not answered for yet. Such an order cannot be
    /// cancelled locally: the venue is about to work it, and a local cancel would leave the two sides disagreeing.
    /// </summary>
    private readonly HashSet<ClientOrderId> _routed = new();
    private readonly Dictionary<ClientOrderId, ClientId> _owners = new();

    // Restored orders can predate the routing map. Only a client for the exact account may own them.
    private ClientId? Owner(Order order) =>
        _owners.TryGetValue(order.ClientOrderId, out ClientId routed) ? routed :
        order.AccountId is { } account ? AccountClient(account, order.MarketKey.Venue)?.ClientId : null;

    private IExecutionClient? AccountClient(AccountId account, Venue venue)
    {
        if (ClientFor(null, venue) is { } routed && routed.AccountId == account)
        {
            return routed;
        }

        IExecutionClient[] candidates = _clients.Values.Where(c => c.AccountId == account).Take(2).ToArray();
        return candidates is [var only] ? only : null;
    }

    private CancelOrder WithOwner(CancelOrder command) =>
        command.ClientId is null && _cache.Order(command.ClientOrderId) is { } order &&
        Owner(order) is { } owner && owner != ClientFor(null, command.MarketKey.Venue)?.ClientId
            ? command with { ClientId = owner } : command;

    /// <summary>
    /// Orders whose cancel the venue refused because it did not hold the order yet. The cancel is sent again the moment
    /// the venue accepts the order, so an order its owner has given up on does not go on working.
    /// </summary>
    private readonly HashSet<ClientOrderId> _cancelOnArrival = new();

    private readonly Dictionary<ClientOrderId, SubmitOrderList> _scheduledEntries = new();

    private void HandleSubmitOrder(SubmitOrder command)
    {
        Order order = command.Order;
        if (!_cache.OrderExists(order.ClientOrderId))
        {
            _cache.AddOrder(order, command.PositionId);
        }

        if (_shuttingDown && (!order.IsReduceOnly || command.PositionId is not { } closingId ||
            _cache.Position(closingId) is not { IsOpen: true } closing || !closing.IsOppositeSide(order.Side) ||
            order.IsQuoteQuantity || order.Quantity > closing.Quantity))
        {
            Deny(order, "NODE_STOPPING");
            return;
        }

        if (command.PositionId is { } positionId && order.ParentOrderId is not null &&
            order.PositionId is null && _cache.PositionIdFor(order.ClientOrderId) != positionId)
        {
            _cache.BindPosition(order, positionId);
        }

        if (!_config.AllowUnknownInstruments && _cache.Instrument(order.MarketKey) is null)
        {
            Deny(order, $"Instrument {order.MarketKey} not found in cache");
            return;
        }

        if (command.PositionId is { } target && _cache.Position(target) is { } lot)
        {
            IExecutionClient? owner = command.ClientId is { } selected
                ? ClientFor(selected, command.MarketKey.Venue) : AccountClient(lot.AccountId, command.MarketKey.Venue);
            if (owner is null || owner.AccountId != lot.AccountId || lot.MarketKey != command.MarketKey || lot.StrategyId != command.StrategyId)
            {
                Deny(order, $"Cannot route {target} to its owning account");
                return;
            }

            if (command.ClientId is null && owner != ClientFor(null, command.MarketKey.Venue))
            {
                command = command with { ClientId = owner.ClientId };
            }
        }

        if (command.OrderScheduleId is { } algId && order.ExecSpawnId is null)
        {
            if (_orderSchedules.TryGetValue(algId, out Action<object>? handler))
            {
                handler(command);
                return;
            }

            Deny(order, $"Execution algorithm {algId} not registered");
            return;
        }

        if (AsksForEmulation(order))
        {
            Hold(command);
            return;
        }

        Route(command, (c, ct) => c.SubmitOrderAsync(command, ct));
    }

    private void HandleSubmitOrderList(SubmitOrderList command)
    {
        foreach (Order order in command.OrderList.Orders)
        {
            if (!_cache.OrderExists(order.ClientOrderId))
            {
                _cache.AddOrder(order, command.PositionId);
            }
        }

        if (_shuttingDown)
        {
            foreach (Order order in command.OrderList.Orders)
            {
                Deny(order, "NODE_STOPPING");
            }

            return;
        }

        if (!_config.AllowUnknownInstruments && command.OrderList.Orders.Any(o => _cache.Instrument(o.MarketKey) is null))
        {
            foreach (Order order in command.OrderList.Orders)
            {
                Deny(order, "Unknown instrument in order list");
            }

            return;
        }

        // A list goes to the venue as a list, so its legs are the venue's to trigger. An order asking to be held here
        // inside one would have to be sent on its own, which would break the contingency the list was submitted for:
        // the list is refused rather than half sent, and every order in it is told so.
        if (command.OrderList.Orders.Any(AsksForEmulation))
        {
            foreach (Order order in command.OrderList.Orders)
            {
                Deny(order, "EMULATION_IN_LIST: an order list is sent to the venue as a list; an order triggered here is submitted on its own");
            }

            return;
        }

        _cache.AddOrderList(command.OrderList);
        var orders = command.OrderList.Orders;
        if (command.OrderScheduleId is null && orders.All(o => o.OrderScheduleId is null))
        {
            Route(command, (c, ct) => c.SubmitOrderListAsync(command, ct));
            return;
        }

        // A schedule works individual roots. Register all holds before calling a
        // schedule, since the first slice can fill before its submit call returns.
        OrderScheduleId? Schedule(Order leg) =>
            leg.OrderScheduleId ?? (leg == command.OrderList.First ? command.OrderScheduleId : null);

        if (orders.Any(o => Schedule(o) is { } id && !_orderSchedules.ContainsKey(id)) ||
            ClientFor(command.ClientId, command.MarketKey.Venue) is null)
        {
            foreach (Order leg in orders)
            {
                Deny(leg, "Order list requires an unavailable execution schedule or client");
            }

            return;
        }

        foreach (Order leg in orders.Where(o => o.Contingency == ContingencyType.Oto))
        {
            _scheduledEntries[leg.ClientOrderId] = command;
        }

        foreach (Order leg in orders)
        {
            if (leg.ParentOrderId is null && leg.Status == OrderStatus.Initialized)
            {
                HandleSubmitOrder(new SubmitOrder(leg.ModuleHostId, leg.StrategyId, leg, command.PositionId,
                    Schedule(leg), command.ClientId, Guid.NewGuid(), Clock.Timestamp));
            }
        }
    }

    private void HandleModifyOrder(ModifyOrder command)
    {
        Order? existing = _cache.Order(command.ClientOrderId);
        if (existing is null)
        {
            // This reply belongs to the command. A reused venue ID must never resolve it to another order.
            EventCount++;
            _bus.Publish(Topics.OrderEvents(command.StrategyId), new OrderModifyRejected(command.ModuleHostId, command.StrategyId, command.MarketKey,
                command.ClientOrderId, command.VenueOrderId, null, "order not found", Guid.NewGuid(), Clock.Timestamp, Clock.Timestamp));
            return;
        }

        if (existing.ModuleHostId != command.ModuleHostId || existing.StrategyId != command.StrategyId ||
            existing.MarketKey != command.MarketKey)
        {
            Log.LogWarning("Cannot amend {Order}: owner or market mismatch", command.ClientOrderId);
            return;
        }

        if (existing is not { IsEmulated: true } held)
        {
            if (command.ClientId is null && Owner(existing) is { } id && id != ClientFor(null, command.MarketKey.Venue)?.ClientId)
            {
                command = command with { ClientId = id };
            }

            Route(command, (c, ct) => c.ModifyOrderAsync(command, ct));
            return;
        }

        if (held.MarketKey != command.MarketKey || held.StrategyId != command.StrategyId ||
            command.Quantity is { IsZero: true } || (command.Price is not null && held.Price is null))
        {
            Process(new OrderModifyRejected(held.ModuleHostId, held.StrategyId, held.MarketKey, held.ClientOrderId, null, null,
                "Invalid local amendment", Guid.NewGuid(), Clock.Timestamp, Clock.Timestamp));
            return;
        }

        if (command.TriggerPrice is { } moved && moved != held.TriggerPrice)
        {
            _triggerMoved[held.ClientOrderId] = Clock.Timestamp;
        }

        Process(new OrderUpdated(held.ModuleHostId, held.StrategyId, held.MarketKey, held.ClientOrderId, null, null,
            command.Quantity ?? held.Quantity, command.Price ?? held.Price, command.TriggerPrice ?? held.TriggerPrice,
            Guid.NewGuid(), Clock.Timestamp, Clock.Timestamp));
        Review(held.TriggerMarketKey ?? held.MarketKey);
    }

    private void HandleCancelOrder(CancelOrder command)
    {
        command = WithOwner(command);
        if (PrepareCancel(command))
        {
            Route(command, (c, ct) => c.CancelOrderAsync(command, ct));
        }
    }

    private bool PrepareCancel(CancelOrder command)
    {
        Order? order = _cache.Order(command.ClientOrderId);
        if (order is null || order.MarketKey != command.MarketKey || order.StrategyId != command.StrategyId)
        {
            Log.LogError("Cannot cancel {ClientOrderId}: matching order not found", command.ClientOrderId);
            return false;
        }

        if (order.IsClosed || order.Status == OrderStatus.PendingCancel || _cache.IsOrderPendingCancelLocal(order.ClientOrderId))
        {
            return false;
        }

        if (order.IsActiveLocal && !_routed.Contains(order.ClientOrderId))
        {
            Process(new OrderCanceled(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId, order.VenueOrderId, order.AccountId, Guid.NewGuid(), Clock.Timestamp, Clock.Timestamp));
            return false;
        }

        if (ClientFor(command.ClientId, command.MarketKey.Venue) is null)
        {
            Log.LogError("No execution client for cancellation of {ClientOrderId}", order.ClientOrderId);
            return false;
        }

        _cache.UpdateOrderPendingCancelLocal(order);
        return true;
    }

    private void HandleBatchCancel(BatchCancelOrders command)
    {
        var groups = command.Cancels
            .Where(c => c.StrategyId == command.StrategyId && c.ModuleHostId == command.ModuleHostId)
            .Select(c => c.ClientId is null && command.ClientId is not null ? c with { ClientId = command.ClientId } : c)
            .Select(WithOwner)
            .Where(PrepareCancel)
            .GroupBy(c => (c.MarketKey, c.ClientId));
        foreach (var group in groups)
        {
            var batch = command with { MarketKey = group.Key.MarketKey, ClientId = group.Key.ClientId, Cancels = group.ToList() };
            Route(batch, (c, ct) => c.BatchCancelOrdersAsync(batch, ct));
        }
    }

    private void HandleCancelAll(CancelAllOrders command)
    {
        bool individual = _clients.Count > 1 || command.ClientId is not null;
        foreach (Order order in _cache.Orders(marketKey: command.MarketKey, strategyId: command.StrategyId, side: command.OrderSide).ToArray())
        {
            if (individual)
            {
                ClientId? id = Owner(order);
                if (command.ClientId is null || command.ClientId == (id ?? ClientFor(null, command.MarketKey.Venue)?.ClientId))
                {
                    HandleCancelOrder(new CancelOrder(command.ModuleHostId, command.StrategyId, command.MarketKey,
                        order.ClientOrderId, order.VenueOrderId, id, Guid.NewGuid(), Clock.Timestamp));
                }

                continue;
            }

            if (_routed.Contains(order.ClientOrderId) && !order.IsOpen && !order.IsClosed)
            {
                _cancelOnArrival.Add(order.ClientOrderId);
            }
            else if (order.IsActiveLocal && !_routed.Contains(order.ClientOrderId))
            {
                Process(new OrderCanceled(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId, order.VenueOrderId, order.AccountId, Guid.NewGuid(), Clock.Timestamp, Clock.Timestamp));
            }
        }

        if (!individual)
        {
            Route(command, (c, ct) => c.CancelAllOrdersAsync(command, ct));
        }
    }

    // ----- Order emulation -----

    /// <summary>What the emulator listens to: everything that carries a price a local trigger can be judged against.</summary>
    private static readonly string[] EmulationTopics =
        [Topics.AllQuotes, Topics.AllTrades, Topics.AllBars, Topics.AllMarkPrices, Topics.AllIndexPrices, "data.book.*"];

    /// <summary>The orders held here instead of at the venue, by the instrument whose price will release them.</summary>
    private readonly Dictionary<MarketKey, HashSet<ClientOrderId>> _emulated = new();

    /// <summary>When a held order's trigger was last moved: prices printed before then were never tested against it.</summary>
    private readonly Dictionary<ClientOrderId, UnixNanos> _triggerMoved = new();

    /// <summary>How many orders the engine is holding locally: what a venue has not been told about yet.</summary>
    public int OrdersHeldLocally => _emulated.Values.Sum(held => held.Count);

    /// <summary>
    /// An order asks to be triggered here rather than at the venue by naming the price its trigger is judged against.
    /// <see cref="TriggerType.Default"/>, which is what an order carries unless it says otherwise, leaves the trigger
    /// to the venue.
    /// </summary>
    private static bool AsksForEmulation(Order order) => order.EmulationTrigger != TriggerType.Default;

    /// <summary>
    /// Holds an order here instead of sending it. The venue is told nothing until the trigger is reached, and what it
    /// is told then is a market or a limit order, which every venue can hold - that is what emulation is for: a stop
    /// on a venue that has no stops, and a trigger that is this engine's business rather than something a strategy has
    /// to poll for. Returns false when the order was denied instead, and then there is nothing left to do with it.
    /// </summary>
    private bool Hold(SubmitOrder command)
    {
        Order order = command.Order;
        if (order.Type is not (OrderType.StopMarket or OrderType.StopLimit or OrderType.MarketIfTouched or OrderType.LimitIfTouched))
        {
            Deny(order, $"EMULATION_UNSUPPORTED: a {order.Type} order cannot be triggered here; stop-market, stop-limit, market-if-touched and limit-if-touched can");
            return false;
        }

        if (order.TriggerPrice is null)
        {
            Deny(order, "EMULATION_UNSUPPORTED: an order triggered here needs a trigger price");
            return false;
        }

        Process(new OrderEmulated(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId, Guid.NewGuid(), Clock.Timestamp, Clock.Timestamp)
        {
            ExecutionClient = command.ClientId,
        });
        if (!order.IsEmulated)
        {
            // The order refused the transition, which is logged where it was refused. The venue is told nothing: an
            // order the engine cannot account for is not one to send.
            return false;
        }

        TrackHeld(order);
        Log.LogInformation("Holding {ClientOrderId} here: {Type} triggered on {Trigger} at {Price}", order.ClientOrderId, order.Type, order.EmulationTrigger, order.TriggerPrice);
        Review(order.TriggerMarketKey ?? order.MarketKey);
        return true;
    }

    private void TrackHeld(Order order)
    {
        MarketKey key = order.TriggerMarketKey ?? order.MarketKey;
        if (!_emulated.TryGetValue(key, out HashSet<ClientOrderId>? held))
        {
            held = new HashSet<ClientOrderId>();
            _emulated[key] = held;
        }

        held.Add(order.ClientOrderId);
        if (order.TimeInForce == TimeInForce.Gtd && order.ExpireTime is { } deadline && deadline > Clock.Timestamp)
        {
            string timer = HeldExpiryTimer(order);
            if (!Clock.TimerNames.Contains(timer))
            {
                Clock.SetTimeAlert(timer, deadline, e =>
                {
                    if (Post is { } enqueue) { enqueue(Expire); } else { Expire(); }

                    void Expire()
                    {
                        if (_cache.Order(order.ClientOrderId) is { IsEmulated: true } current && current.ExpireTime == deadline)
                        {
                            Process(new OrderExpired(current.ModuleHostId, current.StrategyId, current.MarketKey, current.ClientOrderId,
                                current.VenueOrderId, current.AccountId, Guid.NewGuid(), e.EventTime, Clock.Timestamp));
                        }
                    }
                });
            }
        }
    }

    private static string HeldExpiryTimer(Order order) => "emulated-expiry-" + order.ClientOrderId.Value;

    private void NoLongerHeld(Order order)
    {
        if (order.TimeInForce == TimeInForce.Gtd && Clock.TimerNames.Contains(HeldExpiryTimer(order)))
        {
            Clock.CancelTimer(HeldExpiryTimer(order));
        }
        _triggerMoved.Remove(order.ClientOrderId);
        MarketKey key = order.TriggerMarketKey ?? order.MarketKey;
        if (_emulated.TryGetValue(key, out HashSet<ClientOrderId>? held) && held.Remove(order.ClientOrderId) && held.Count == 0)
        {
            _emulated.Remove(key);
        }
    }

    /// <summary>A price arrived: whatever is held on that instrument is judged against it.</summary>
    private void OnPriceForEmulation(object message)
    {
        if (_emulated.Count == 0)
        {
            return;
        }

        MarketKey? marketKey = message switch
        {
            QuoteTick quote => quote.MarketKey,
            TradeTick trade => trade.MarketKey,
            Bar bar => bar.CandleSeries.MarketKey,
            MarkPriceUpdate mark => mark.MarketKey,
            IndexPriceUpdate index => index.MarketKey,
            OrderBook book => book.MarketKey,
            OrderBookDeltas deltas => deltas.MarketKey,
            _ => null,
        };

        if (marketKey is { } id)
        {
            Review(id, message);
        }
    }

    /// <summary>
    /// Everything held on one instrument, judged once: released if its trigger has been reached, expired if its own
    /// time has passed, and forgotten if it is no longer this engine's to release - a cancelled order leaves through
    /// the cancel path, which needs no venue because nothing was ever sent.
    /// </summary>
    private void Review(MarketKey marketKey, object? update = null)
    {
        if (!_emulated.TryGetValue(marketKey, out HashSet<ClientOrderId>? held) || held.Count == 0)
        {
            return;
        }

        foreach (ClientOrderId id in held.ToList())
        {
            Order? order = _cache.Order(id);
            if (order is null || !order.IsEmulated)
            {
                // An order that was cancelled or that expired was dropped when it closed, so this is the second line
                // of defence: whatever is here and no longer emulated is not this engine's to release.
                held.Remove(id);
                continue;
            }

            if ((order.ExpireTime is { } expiry && Clock.Timestamp >= expiry) ||
                (order.TimeInForce == TimeInForce.Day && Clock.Timestamp.ToDateTimeUtc().Date > order.CreatedTime.ToDateTimeUtc().Date))
            {
                Log.LogInformation("{ClientOrderId} expired here at {Expiry} without its trigger being reached", id, Clock.Timestamp);
                Process(new OrderExpired(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId, order.VenueOrderId, order.AccountId, Guid.NewGuid(), Clock.Timestamp, Clock.Timestamp));
                continue;
            }

            if (Touched(order, update) is { } price)
            {
                ClientId? selected = order.Events.OfType<OrderEmulated>().LastOrDefault()?.ExecutionClient;
                if (selected is { } client && !_clients.ContainsKey(client))
                {
                    Log.LogError("Cannot release {ClientOrderId}: selected client {ClientId} unavailable", id, client);
                    continue;
                }

                NoLongerHeld(order);
                Release(order, price, selected);
            }
        }
    }

    /// <summary>
    /// The price that reached the order's trigger, or null. A stop is reached when the market trades at its trigger or
    /// through it; an if-touched order is the mirror, reached when the market comes back to it. Which price counts is
    /// what the order asked for: the last trade, the side of the book it would have to cross, the mark, or the index.
    /// </summary>
    private Price? Touched(Order order, object? update)
    {
        if (order.TriggerPrice is not { } trigger)
        {
            return null;
        }

        MarketKey id = order.TriggerMarketKey ?? order.MarketKey;
        bool rising = order.Type is OrderType.StopMarket or OrderType.StopLimit ? order.IsBuy : !order.IsBuy;
        Price? seen = order.EmulationTrigger switch
        {
            TriggerType.LastPrice when update is Bar bar => bar.CandleSeries.Spec.PriceType == PriceType.Last &&
                !bar.IsRevision && bar.EventTime >= order.CreatedTime
                    ? HoldsOlderPrices(bar, order) ? bar.Close : rising ? bar.High : bar.Low
                    : null,
            TriggerType.LastPrice => _cache.TradeTick(id)?.Price ?? _cache.CandleSeriesDefinitions(id)
                .Where(s => s.Spec.PriceType == PriceType.Last).Select(s => _cache.Bar(s))
                .OfType<Bar>().OrderByDescending(b => b.EventTime).Select(b => (Price?)b.Close).FirstOrDefault(),
            TriggerType.BidAsk when _cache.OrderBook(id) is { } book &&
                (_cache.QuoteTick(id) is not { } latest || book.TsLast > latest.EventTime ||
                (book.TsLast == latest.EventTime && update is OrderBook or OrderBookDeltas)) =>
                order.IsBuy ? book.BestAskPrice : book.BestBidPrice,
            TriggerType.BidAsk => _cache.QuoteTick(id)?.ExtractPrice(order.IsBuy ? PriceType.Ask : PriceType.Bid),
            TriggerType.MarkPrice => _cache.MarkPrice(id)?.Value,
            TriggerType.IndexPrice => _cache.IndexPrice(id)?.Value,
            _ => null,
        };

        if (seen is not { } price)
        {
            return null;
        }

        bool reached = rising ? price.Value >= trigger.Value : price.Value <= trigger.Value;
        return reached ? price : null;
    }

    /// <summary>
    /// Whether a bar's high and low may come from before the order's trigger was in place, so that only its close can
    /// be judged. That is so for a bar already over by then, and for one already under way while finer data was also
    /// arriving: the finer data has judged everything since. A bar under way with nothing finer is read in full, as the
    /// simulated venue reads it.
    /// </summary>
    private bool HoldsOlderPrices(Bar bar, Order order)
    {
        UnixNanos since = _triggerMoved.TryGetValue(order.ClientOrderId, out UnixNanos moved) ? moved
            : order.Events.OfType<OrderEmulated>().FirstOrDefault()?.EventTime ?? order.CreatedTime;
        SamplingRule rule = bar.CandleSeries.Spec;

        // A bar that closes on a count or an amount does not say when it began; the one before it bounds that.
        UnixNanos? opened = bar.TimestampOnOpen ? bar.EventTime
            : !rule.IsTimeAggregated ? _cache.Bar(bar.CandleSeries, 1)?.EventTime
            : rule.Aggregation == SamplingMethod.Month
                ? UnixNanos.FromDateTimeOffset(bar.EventTime.ToDateTimeOffset().AddMonths(-rule.Step))
                : bar.EventTime.AddNanos(-rule.IntervalNanos);
        if (opened >= since)
        {
            return false;
        }

        if (!bar.TimestampOnOpen && bar.EventTime <= since)
        {
            return true;
        }

        MarketKey id = bar.CandleSeries.MarketKey;
        if (opened is not { } from)
        {
            return _cache.TradeTick(id) is not null;
        }

        return _cache.TradeTick(id)?.EventTime > from || (rule.IsTimeAggregated && _cache.CandleSeriesDefinitions(id).Any(series =>
            series.Spec.PriceType == PriceType.Last && series.Spec.IsTimeAggregated && series.Spec.IntervalNanos < rule.IntervalNanos &&
            _cache.Bar(series) is { IsRevision: false } finer && finer.EventTime > from));
    }

    /// <summary>
    /// Sends the venue what it can hold. The released order keeps the id its owner submitted - everything that refers
    /// to that order refers to it by that id, and the fill has to come back on it - so the market or limit order that
    /// goes out takes the held order's place in the cache and carries the same history: initialised, emulated,
    /// released. A stop-market and a market-if-touched leave as market orders, a stop-limit and a limit-if-touched as
    /// limit orders at the price they were holding.
    /// </summary>
    private void Release(Order held, Price at, ClientId? clientId)
    {
        OrderReleased released = new(held.ModuleHostId, held.StrategyId, held.MarketKey, held.ClientOrderId, at, Guid.NewGuid(), Clock.Timestamp, Clock.Timestamp)
        { OriginType = held.Type };
        Process(released);
        if (held.Status != OrderStatus.Released)
        {
            return;
        }

        bool asMarket = held.Type is OrderType.StopMarket or OrderType.MarketIfTouched;
        OrderParams p = new()
        {
            ModuleHostId = held.ModuleHostId,
            StrategyId = held.StrategyId,
            MarketKey = held.MarketKey,
            ClientOrderId = held.ClientOrderId,
            Side = held.Side,
            Quantity = held.Quantity,

            // A market order cannot carry the times in force that need a resting order; a released stop keeps its own.
            TimeInForce = asMarket && held.TimeInForce is TimeInForce.Gtd or TimeInForce.AtTheOpen or TimeInForce.AtTheClose
                ? TimeInForce.Gtc
                : held.TimeInForce,
            PostOnly = held.IsPostOnly,
            ReduceOnly = held.IsReduceOnly,
            QuoteQuantity = held.IsQuoteQuantity,

            // Left at Default deliberately: this is the order that goes to the venue, not one to hold again.
            EmulationTrigger = TriggerType.Default,
            Contingency = held.Contingency,
            OrderListId = held.OrderListId,
            LinkedOrderIds = held.LinkedOrderIds,
            ParentOrderId = held.ParentOrderId,
            OrderScheduleId = held.OrderScheduleId,
            OrderScheduleParams = held.OrderScheduleParams,
            ExecSpawnId = held.ExecSpawnId,
            Tags = held.Tags,
            InitId = Guid.NewGuid(),
            CreatedTime = Clock.Timestamp,
        };

        Order replacement = asMarket
            ? MarketOrder.Create(p)
            : LimitOrder.Create(p, held.Price ?? at, held.TimeInForce == TimeInForce.Gtd ? held.ExpireTime : null, held.DisplayQuantity);

        replacement.Apply(new OrderEmulated(held.ModuleHostId, held.StrategyId, held.MarketKey, held.ClientOrderId, Guid.NewGuid(), Clock.Timestamp, Clock.Timestamp));
        replacement.Apply(released);
        _cache.ReplaceOrder(replacement);

        Log.LogInformation("Releasing {ClientOrderId} to the venue as a {Type}: {Trigger} reached at {Price}", held.ClientOrderId, replacement.Type, held.TriggerPrice, at);
        // The position the held order was submitted under, which a hedging venue is told about: it lives in the cache
        // rather than on the order, because that is where it was put when the order was first submitted.
        PositionId? positionId = _cache.PositionIdFor(replacement.ClientOrderId) ?? replacement.PositionId;
        SubmitOrder submit = new(replacement.ModuleHostId, replacement.StrategyId, replacement, positionId, null, clientId, Guid.NewGuid(), Clock.Timestamp);
        RecheckRelease(submit);
    }

    private void RecheckRelease(SubmitOrder submit)
    {
        if (_bus.IsRegistered(Endpoints.OrderPolicyExecute))
        {
            _bus.Send(Endpoints.OrderPolicyExecute, new ReleaseHeldOrder(submit));
        }
        else
        {
            HandleSubmitOrder(submit);
        }
    }

    private void Route(TradingCommand command, Func<IExecutionClient, CancellationToken, Task> action)
    {
        IExecutionClient? client = ClientFor(command.ClientId, command.MarketKey.Venue);
        if (client is null)
        {
            Log.LogError("No execution client for {Venue} (client={ClientId}); cannot execute {Command}", command.MarketKey.Venue, command.ClientId, command.GetType().Name);
            if (command is SubmitOrder submit)
            {
                Deny(submit.Order, $"No execution client for {command.MarketKey.Venue}");
            }
            else if (command is SubmitOrderList unroutable)
            {
                foreach (Order order in unroutable.OrderList.Orders)
                {
                    Deny(order, $"No execution client for {command.MarketKey.Venue}");
                }
            }

            return;
        }

        switch (command)
        {
            case SubmitOrder submitted:
                _owners[submitted.Order.ClientOrderId] = client.ClientId;
                _routed.Add(submitted.Order.ClientOrderId);
                break;
            case SubmitOrderList list:
                foreach (Order order in list.OrderList.Orders)
                {
                    _owners[order.ClientOrderId] = client.ClientId;
                    if (order.ParentOrderId is null || !list.OrderList.Orders.Any(o => o.Contingency == ContingencyType.Oto))
                    {
                        _routed.Add(order.ClientOrderId);
                    }
                }

                break;
        }

        try
        {
            Task task = action(client, CancellationToken.None);
            if (task.IsCompleted)
            {
                if (task.IsFaulted)
                {
                    Log.LogError(task.Exception, "Execution client {ClientId} failed {Command}", client.ClientId, command.GetType().Name);
                }

                return;
            }

            task.ContinueWith(t => Log.LogError(t.Exception, "Execution client {ClientId} failed {Command}", client.ClientId, command.GetType().Name), TaskContinuationOptions.OnlyOnFaulted);
        }
        catch (Exception e)
        {
            Log.LogError(e, "Execution client {ClientId} threw for {Command}", client.ClientId, command.GetType().Name);
        }
    }

    private void Deny(Order order, string reason) =>
        Process(new OrderDenied(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId, reason, Guid.NewGuid(), Clock.Timestamp, Clock.Timestamp));

    // ----- Events -----

    public void Process(object message)
    {
        EventCount++;
        switch (message)
        {
            case OrderEvent orderEvent:
                HandleOrderEvent(orderEvent);
                break;
            case AccountState accountState:
                _bus.Send(Endpoints.PortfolioUpdateAccount, accountState);
                break;
            case QueryOrderAnswer answer:
                // A strategy asked what became of one order. Whatever the venue said is applied the way a start-up
                // reconciliation applies it, so an order whose events were lost catches up here instead of waiting
                // for the next restart - which is the only thing asking was ever going to be good for.
                ReconcileOrderReport(answer.Report, answer.Fills);
                break;
            default:
                Log.LogError("OrderCoordinator cannot process {MessageType}", message.GetType().Name);
                break;
        }
    }

    private void HandleOrderEvent(OrderEvent e)
    {
        Order? order = _cache.Order(e.ClientOrderId);
        if (order is null && e.VenueOrderId is { } venueOrderId)
        {
            order = _cache.OrderForVenueId(venueOrderId);
            // A venue can echo a foreign client ID. Only a matching pending amendment can own this rejection.
            if (e is OrderModifyRejected && order is not null &&
                (order.Status != OrderStatus.PendingUpdate || order.ModuleHostId != e.ModuleHostId ||
                 order.StrategyId != e.StrategyId || order.MarketKey != e.MarketKey ||
                 (e.AccountId is { } account && order.AccountId != account)))
            {
                order = null;
            }
        }

        if (order is null)
        {
            if (e is OrderModifyRejected)
            {
                _bus.Publish(Topics.OrderEvents(e.StrategyId), e);
                return;
            }

            Log.LogWarning("{EventType} for unknown order {ClientOrderId} (venue id {VenueOrderId})", e.GetType().Name, e.ClientOrderId, e.VenueOrderId);
            return;
        }

        // The order was found by its venue id, so the event carries an id the venue made up rather than the one this
        // order was submitted under. It is stamped with the order's own id: the lookup by venue id exists for exactly
        // this case, and applying the event as it arrived threw on the mismatch, which took the handler down.
        if (e.ClientOrderId != order.ClientOrderId)
        {
            Log.LogInformation("{EventType} arrived under {Foreign}; it belongs to {ClientOrderId} by venue id {VenueOrderId}",
                e.GetType().Name, e.ClientOrderId, order.ClientOrderId, e.VenueOrderId);
            e = e with { ClientOrderId = order.ClientOrderId };
        }

        if (e is OrderCancelRejected && !order.IsOpen && !order.IsClosed && _cache.IsOrderPendingCancelLocal(order.ClientOrderId))
        {
            // The cancel overtook the order it belongs to: the venue refused it because it had nothing under that id
            // yet. The order is still coming, so the cancel is owed to it.
            _cancelOnArrival.Add(order.ClientOrderId);
        }

        if (e is OrderFilled fill)
        {
            HandleFill(order, fill);
            RetryEarlyCancel(order);
            return;
        }

        if (!ApplyEvent(order, e))
        {
            return;
        }

        _cache.UpdateOrder(order);
        if (order.IsClosed)
        {
            _cancelOnArrival.Remove(order.ClientOrderId);
            // An order that is done is not one this engine is still holding for a trigger. Dropped the moment it is
            // done rather than when the next price happens to arrive, so what the engine says it holds is what it holds.
            NoLongerHeld(order);
        }

        Publish(order, e);
        if (order.IsClosed && order.Contingency == ContingencyType.Oto && order.FilledQuantity.IsZero)
        {
            CancelHeldExits(order, e.EventTime);
        }

        RetryEarlyCancel(order);
    }

    private void RetryEarlyCancel(Order order)
    {
        if (order.IsOpen && _cancelOnArrival.Remove(order.ClientOrderId))
        {
            HandleCancelOrder(new CancelOrder(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId,
                order.VenueOrderId, null, Guid.NewGuid(), Clock.Timestamp));
        }
    }

    /// <summary>
    /// Applies the event to the order. False when the order refused it, and then nothing is published: a strategy that
    /// is told its cancelled order was accepted acts on an order that does not exist.
    /// </summary>
    private bool ApplyEvent(Order order, OrderEvent e)
    {
        try
        {
            order.Apply(e);
            if (!order.IsActiveLocal)
            {
                _routed.Remove(order.ClientOrderId);
            }

            if (order.IsClosed)
            {
                _owners.Remove(order.ClientOrderId);
            }

            return true;
        }
        catch (InvalidOrderTransitionException ex)
        {
            Log.LogWarning("{Message}", ex.Message);
            return false;
        }
        catch (ArgumentException ex)
        {
            Log.LogError(ex, "{EventType} could not be applied to {ClientOrderId}", e.GetType().Name, order.ClientOrderId);
            return false;
        }
    }

    private void CancelHeldExits(Order entry, UnixNanos ts)
    {
        var children = _clients.Values.OfType<ExecutionClientBase>()
            .SelectMany(c => c.TakeHeldChildren(entry.ClientOrderId)).ToList();
        if (_scheduledEntries.Remove(entry.ClientOrderId, out var scheduled))
        {
            children.AddRange(scheduled.OrderList.Orders.Where(o => o.ParentOrderId == entry.ClientOrderId));
        }

        foreach (Order child in children.Where(o => o.Status == OrderStatus.Initialized))
        {
            Process(new OrderCanceled(child.ModuleHostId, child.StrategyId, child.MarketKey, child.ClientOrderId,
                null, null, Guid.NewGuid(), ts, Clock.Timestamp));
        }
    }

    private void HandleFill(Order order, OrderFilled fill)
    {
        // A venue may deliver the same trade again (reconnect, reconciliation). A flipping fill was booked as two parts under
        // derived trade ids, so the original id is looked for in that form too.
        if (AlreadyApplied(order, fill.TradeId))
        {
            Log.LogDebug("Duplicate fill {TradeId} for {ClientOrderId} ignored", fill.TradeId, order.ClientOrderId);
            return;
        }

        if (fill.AccountId is null || fill.StrategyId != order.StrategyId || fill.MarketKey != order.MarketKey ||
            fill.OrderSide != order.Side || fill.LastQty.Value <= 0m || (order.AccountId is { } account && fill.AccountId != account))
        {
            Log.LogWarning("Ignoring inconsistent fill {TradeId} for {ClientOrderId}", fill.TradeId, order.ClientOrderId);
            return;
        }

        // A delayed stream can repeat execution already included in a cumulative status.
        // Do not infer extra exposure from it. A newer cumulative report supplies any delta.
        if (!fill.Reconciliation && order.SyntheticThrough is { } through && fill.EventTime <= through)
        {
            Log.LogWarning("Deferring late trade {TradeId} for {ClientOrderId} to cumulative reconciliation", fill.TradeId, order.ClientOrderId);
            return;
        }

        Instrument? instrument = _cache.Instrument(fill.MarketKey);
        if (instrument is null)
        {
            Log.LogError("Cannot process fill for {MarketKey}: instrument not in cache", fill.MarketKey);
            return;
        }

        if (!order.QuantityInBase)
        {
            fill = fill with { QuotePerUnit = instrument.Multiplier.Value * (instrument.IsInverse ? 1m : fill.LastPx.Value) };
        }

        OmsType oms = ResolveOms(order.StrategyId, Owner(order) ?? AccountClient(fill.AccountId.Value, fill.MarketKey.Venue)?.ClientId, fill.MarketKey.Venue);
        PositionId positionId = ResolvePositionId(order, fill, oms);
        Position? position = _cache.Position(positionId);
        if ((oms == OmsType.Hedging && fill.PositionId is { } supplied && supplied != positionId) ||
            (position is not null && (position.StrategyId != fill.StrategyId || position.MarketKey != fill.MarketKey || position.AccountId != fill.AccountId)))
        {
            Log.LogWarning("Fill {TradeId} does not belong to position {PositionId}", fill.TradeId, positionId);
            return;
        }

        // Netting: a fill that is larger than the open position flips it; split into close and open fills.
        if (oms == OmsType.Netting && position is { IsOpen: true } && position.IsOppositeSide(fill.OrderSide) && fill.LastQty > position.Quantity)
        {
            Quantity closeQty = position.Quantity;
            Quantity openQty = fill.LastQty - closeQty;
            decimal closeFraction = closeQty.Value / fill.LastQty.Value;
            Money closeCommission = new(fill.Commission.Amount * closeFraction, fill.Commission.Currency);
            Money openCommission = fill.Commission - closeCommission;

            OrderFilled closeFill = fill with { LastQty = closeQty, Commission = closeCommission, PositionId = positionId, TradeId = new TradeId(fill.TradeId.Value + SplitCloseSuffix), EventId = Guid.NewGuid() };
            if (!ApplyFill(order, instrument, closeFill, position, closingSplit: true))
            {
                return;
            }

            PositionId newId = NextNettingPositionId(order);
            OrderFilled openFill = fill with { LastQty = openQty, Commission = openCommission, PositionId = newId, TradeId = new TradeId(fill.TradeId.Value + SplitOpenSuffix), EventId = Guid.NewGuid() };
            ApplyFill(order, instrument, openFill, null, flip: true, openingSplit: true);
            return;
        }

        if (position is { IsClosed: true } && oms == OmsType.Netting)
        {
            positionId = NextNettingPositionId(order);
            position = null;
        }

        ApplyFill(order, instrument, fill with { PositionId = positionId }, position,
            flip: oms == OmsType.Netting && order.PositionId is { } previous && previous != positionId);
    }

    private bool ApplyFill(Order order, Instrument instrument, OrderFilled fill, Position? position, bool flip = false,
        bool closingSplit = false, bool openingSplit = false)
    {
        bool firstEntryFill = order.Contingency == ContingencyType.Oto && (order.FilledQuantity.Value == 0m || openingSplit);
        if (!ApplyEvent(order, fill))
        {
            return false;
        }

        if (flip)
        {
            order.SetPosition(fill.PositionId!.Value);
        }
        else
        {
            order.AssignPosition(fill.PositionId!.Value);
        }

        _cache.UpdateOrder(order);

        PositionEvent positionEvent;
        if (position is null)
        {
            position = new Position(instrument, fill);
            _cache.AddPosition(position);
            positionEvent = new PositionOpened(position.ModuleHostId, position.StrategyId, position.MarketKey, position.Id, position.AccountId,
                position.OpeningOrderId, position.EntrySide, position.Side, new Quantity(Math.Abs(position.SignedQuantity), position.Quantity.Precision), position.Quantity,
                position.PeakQuantity, fill.LastQty, fill.LastPx, position.SettlementCurrency, position.AvgPxOpen, position.RealizedPnl,
                position.UnrealizedPnl(fill.LastPx), position.TsOpened, Guid.NewGuid(), fill.EventTime, Clock.Timestamp);
        }
        else
        {
            position.Apply(fill);
            _cache.UpdatePosition(position);
            if (position.IsClosed)
            {
                // Kept at the moment it happened (R6.6): everything realised can be worked out again from the fills, and
                // the price it closed at cannot once the market has moved on.
                _cache.SnapshotPosition(position, fill.LastPx);
                positionEvent = new PositionClosed(position.ModuleHostId, position.StrategyId, position.MarketKey, position.Id, position.AccountId,
                    position.OpeningOrderId, position.ClosingOrderId, position.EntrySide, position.PeakQuantity, fill.LastQty, fill.LastPx,
                    position.SettlementCurrency, position.AvgPxOpen, position.AvgPxClose, position.RealizedPnl, position.TsOpened,
                    position.TsClosed, position.Duration, Guid.NewGuid(), fill.EventTime, Clock.Timestamp);
            }
            else
            {
                positionEvent = new PositionChanged(position.ModuleHostId, position.StrategyId, position.MarketKey, position.Id, position.AccountId,
                    position.OpeningOrderId, position.EntrySide, position.Side, new Quantity(Math.Abs(position.SignedQuantity), position.Quantity.Precision), position.Quantity,
                    position.PeakQuantity, fill.LastQty, fill.LastPx, position.SettlementCurrency, position.AvgPxOpen, position.AvgPxClose,
                    position.RealizedPnl, position.UnrealizedPnl(fill.LastPx), position.TsOpened, Guid.NewGuid(), fill.EventTime, Clock.Timestamp);
            }
        }

        if (order.IsClosed)
        {
            _cancelOnArrival.Remove(order.ClientOrderId);
        }

        if (order.ExecSpawnId is { } spawn && _cache.Order(spawn) is { } instruction &&
            instruction.StrategyId == order.StrategyId && instruction.MarketKey == order.MarketKey && !closingSplit)
        {
            _cache.BindPosition(instruction, position.Id);
        }

        Publish(order, fill);
        _bus.Publish(Topics.PositionEvents(position.StrategyId), positionEvent);
        // A single reversal has two accounting legs. Only its new exposure needs the attached exits.
        if (closingSplit)
        {
            return true;
        }

        ClientOrderId root = order.ExecSpawnId ?? order.ClientOrderId;
        if (_scheduledEntries.Remove(root, out SubmitOrderList? scheduled))
        {
            foreach (Order exit in scheduled.OrderList.Orders)
            {
                if (exit.ParentOrderId == root && exit.Status == OrderStatus.Initialized)
                {
                    if (openingSplit && exit.IsReduceOnly && !exit.IsQuoteQuantity)
                    {
                        exit.TrimQuantity(position.Quantity);
                    }

                    RecheckRelease(new SubmitOrder(exit.ModuleHostId, exit.StrategyId, exit, position.Id,
                        exit.OrderScheduleId, scheduled.ClientId, Guid.NewGuid(), Clock.Timestamp));
                }
            }
        }
        else if (firstEntryFill)
        {
            // Startup reconciliation precedes OnStart. Restore a missing hold at the first
            // accepted fill so streamed, queried and startup fills take the same path.
            var owners = _clients.Values.OfType<ExecutionClientBase>()
                .Where(c => c.AccountId == fill.AccountId && c.HasHeldChildren(root)).ToArray();
            if (owners.Length == 0 && AccountClient(position.AccountId, order.MarketKey.Venue) is ExecutionClientBase restored)
            {
                owners = [restored];
            }

            if (order.OrderListId is { } id && _cache.OrderList(id) is { } list &&
                list.Orders.Any(o => o.ParentOrderId == order.ClientOrderId && o.Status == OrderStatus.Initialized))
            {
                if (owners is [var owner])
                {
                    if (openingSplit)
                    {
                        foreach (Order exit in list.Orders.Where(o => o.ParentOrderId == root && o.IsReduceOnly && !o.IsQuoteQuantity))
                        {
                            exit.TrimQuantity(position.Quantity);
                        }
                    }

                    owner.RestoreHeldChildren(order, list, order.PositionId);
                }
                else
                {
                    RecordReconciliationFailure($"No unique client to restore protective orders for {order.ClientOrderId}.");
                }
            }

            if (owners is [var client])
            {
                client.ReleaseHeldChildren(order.ClientOrderId, fill.EventTime, position.Id);
            }
        }

        return true;
    }

    internal OmsType ResolveOms(StrategyId strategyId, ClientId? clientId, Venue venue)
    {
        if (_omsTypes.TryGetValue(strategyId, out OmsType strategyOms) && strategyOms != OmsType.Unspecified)
        {
            return strategyOms;
        }

        IExecutionClient? client = ClientFor(clientId, venue);
        if (client is not null && client.OmsType != OmsType.Unspecified)
        {
            return client.OmsType;
        }

        return OmsType.Netting;
    }

    private PositionId ResolvePositionId(Order order, OrderFilled fill, OmsType oms)
    {
        // The position an order was submitted against is kept by the cache until the first fill assigns it to the order.
        PositionId? assigned = order.PositionId ?? _cache.PositionIdFor(order.ClientOrderId);
        if (oms == OmsType.Hedging && assigned is null && order.ExecSpawnId is { } root &&
            _cache.Order(root) is { } instruction && instruction.StrategyId == order.StrategyId && instruction.MarketKey == order.MarketKey)
        {
            assigned = _cache.PositionIdFor(root);
        }
        if (oms == OmsType.Hedging && assigned is null && order.ParentOrderId is { } parent &&
            _cache.Order(parent) is { Contingency: ContingencyType.Oto } entry &&
            entry.StrategyId == order.StrategyId && entry.MarketKey == order.MarketKey)
        {
            assigned = entry.PositionId ?? _cache.PositionIdFor(parent);
        }

        if (assigned is { } existing && (oms == OmsType.Hedging || _cache.Position(existing) is { IsOpen: true }))
        {
            return existing;
        }

        if (oms == OmsType.Hedging)
        {
            if (fill.PositionId is { } venuePositionId)
            {
                return venuePositionId;
            }

            PositionId candidate;
            do
            {
                candidate = new PositionId($"P-{Clock.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}-{++_positionSequence:000}");
            }
            while (_cache.PositionExists(candidate));
            return candidate;
        }

        // Netting: the open position for this instrument and strategy, if any.
        Position? open = _cache.PositionsOpen(marketKey: order.MarketKey, strategyId: order.StrategyId)
            .FirstOrDefault(p => p.AccountId == fill.AccountId);
        if (open is not null)
        {
            return open.Id;
        }

        return NextNettingPositionId(order);
    }

    private PositionId NextNettingPositionId(Order order)
    {
        string key = $"{order.MarketKey}-{order.StrategyId}";
        int count = _positionCounters.GetValueOrDefault(key);
        while (true)
        {
            count++;
            PositionId candidate = new(count == 1 ? key : $"{key}-{count}");
            if (!_cache.PositionExists(candidate))
            {
                _positionCounters[key] = count;
                return candidate;
            }
        }
    }

    private void Publish(Order order, OrderEvent e)
    {
        if (_config.LogEvents)
        {
            Log.LogInformation("{Event}", Describe(e));
        }

        _bus.Publish(Topics.OrderEvents(order.StrategyId), e);
    }

    private static string Describe(OrderEvent e) => e switch
    {
        OrderFilled f => $"OrderFilled({f.ClientOrderId}, {f.OrderSide} {f.LastQty} @ {f.LastPx}, commission={f.Commission}, {f.LiquiditySide})",
        OrderDenied d => $"OrderDenied({d.ClientOrderId}, {d.Reason})",
        OrderRejected r => $"OrderRejected({r.ClientOrderId}, {r.Reason})",
        OrderModifyRejected r => $"OrderModifyRejected({r.ClientOrderId}, {r.Reason})",
        OrderCancelRejected r => $"OrderCancelRejected({r.ClientOrderId}, {r.Reason})",
        _ => $"{e.GetType().Name}({e.ClientOrderId})",
    };

    // ----- IExecutionClientSink -----

    public void OnOrderEvent(OrderEvent e) => Process(e);

    public void OnAccountState(AccountState state) => Process(state);

    public void OnConnected(ClientId clientId) => Log.LogInformation("Execution client {ClientId} connected", clientId);

    public void OnDisconnected(ClientId clientId, string reason) => Log.LogWarning("Execution client {ClientId} disconnected: {Reason}", clientId, reason);

    // ----- Reconciliation -----

    /// <summary>
    /// Reconciles cached orders and positions with a venue's mass status report.
    /// </summary>
    /// <summary>
    /// Records that an attempt to reconcile did not happen. Called by whatever drives the attempt, because the
    /// failure is in the asking rather than in this engine - a venue that refuses the request never reaches here.
    /// </summary>
    public void RecordReconciliationFailure(string reason)
    {
        ReconciliationFailures++;
        LastReconciliationError = string.IsNullOrWhiteSpace(reason) ? "the attempt failed without saying why" : reason;
        LastReconciliationFailure = Clock.Timestamp;
        Log.LogWarning("Reconciling against the venues failed ({Failures} so far): {Reason}", ReconciliationFailures, LastReconciliationError);
    }

    public void ReconcileMassStatus(ExecutionMassStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);
        ReconciliationCount++;
        LastReconciliation = Clock.Timestamp;
        long differencesBefore = ReconciledDifferences;
        Log.LogInformation("Reconciling {Venue}: {Orders} orders, {Fills} fills, {Positions} positions", status.Venue, status.OrderReports.Count, status.FillReports.Count, status.PositionReports.Count);

        // Prepare identities and acknowledgements first. Actual trades from all orders then
        // share one chronology, including fills whose orders have left the venue's open list.
        List<(UnixNanos At, Action Apply)> timeline = new();
        foreach (OrderStatusReport report in status.OrderReports)
        {
            PrepareReport(report, status.FillsForOrder(report.VenueOrderId), timeline);
        }

        // Closed orders can disappear from open-order snapshots before their
        // executions have been delivered. Apply known trades before position repair.
        var included = status.OrderReports.Select(r => (r.AccountId, r.MarketKey, r.VenueOrderId)).ToHashSet();
        foreach (FillReport trade in status.FillReports.OrderBy(t => t.EventTime))
        {
            if (trade.AccountId != status.AccountId || trade.MarketKey.Venue != status.Venue ||
                included.Contains((trade.AccountId, trade.MarketKey, trade.VenueOrderId)))
            {
                continue;
            }

            Order? cached = trade.ClientOrderId is { } id ? _cache.Order(id) : null;
            cached ??= _cache.OrderForVenueId(trade.VenueOrderId);
            if (cached is not null && (cached.SyntheticThrough is not { } through || trade.EventTime > through))
            {
                timeline.Add((trade.EventTime, () => ReconcileTrade(cached, trade)));
            }
        }

        Replay(timeline);

        foreach (PositionStatusReport report in status.PositionReports)
        {
            ReconcilePositionReport(report);
        }

        long differences = ReconciledDifferences - differencesBefore;
        if (differences > 0)
        {
            Log.LogWarning("Reconciled {Venue} with {Differences} difference(s) between what it reported and what this node held", status.Venue, differences);
        }
    }

    private void ReconcileTrade(Order order, FillReport fill)
    {
        if (fill.MarketKey != order.MarketKey || fill.OrderSide != order.Side ||
            (order.AccountId is { } account && account != fill.AccountId) ||
            (order.VenueOrderId is { } venue && venue != fill.VenueOrderId && !order.VenueOrderIds.Contains(fill.VenueOrderId)) ||
            AlreadyApplied(order, fill.TradeId))
        {
            return;
        }

        if (order.Status == OrderStatus.Released)
        {
            Process(new OrderSubmitted(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId,
                fill.AccountId, Guid.NewGuid(), fill.EventTime, Clock.Timestamp));
        }

        Currency quote = _cache.Instrument(order.MarketKey)?.QuoteCurrency ?? fill.Commission.Currency;
        Process(new OrderFilled(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId, fill.VenueOrderId, fill.AccountId, fill.TradeId,
            fill.VenuePositionId, fill.OrderSide, order.Type, fill.LastQty, fill.LastPx, quote, fill.Commission, fill.LiquiditySide,
            Guid.NewGuid(), fill.EventTime, Clock.Timestamp, true));
        if (AlreadyApplied(order, fill.TradeId))
        {
            ReconciledDifferences++;
        }
    }

    public void ReconcileOrderReport(OrderStatusReport report, IReadOnlyList<FillReport> fills)
    {
        ArgumentNullException.ThrowIfNull(fills);
        // Materialize the complete input before the first irreversible change to the order cache.
        var snapshot = fills.ToArray();
        // A zero-size trade cannot be applied by Order.Apply. Ignoring it here would let the
        // cumulative report synthesize the missing quantity and suppress a corrected trade on retry.
        if (Array.Exists(snapshot, fill => fill is null || fill.LastQty.Value <= 0m))
        {
            throw new ArgumentException("Each fill report must be present and have positive size.", nameof(fills));
        }

        List<(UnixNanos At, Action Apply)> timeline = new();
        PrepareReport(report, snapshot, timeline);
        Replay(timeline);
    }

    private static void Replay(List<(UnixNanos At, Action Apply)> timeline)
    {
        foreach (var item in timeline.OrderBy(item => item.At))
        {
            item.Apply();
        }
    }

    private void PrepareReport(OrderStatusReport report, IReadOnlyList<FillReport> fills, List<(UnixNanos At, Action Apply)> timeline)
    {
        ArgumentNullException.ThrowIfNull(report);
        Order? order = report.ClientOrderId is { } clientOrderId ? _cache.Order(clientOrderId) : null;
        order ??= _cache.OrderForVenueId(report.VenueOrderId);

        bool adopted = order is null;
        if (order is null)
        {
            order = CreateExternalOrder(report);
            if (order is null)
            {
                return;
            }
        }

        // Count a corrected order state once per report. An adoption has
        // already been counted by CreateExternalOrder. Actual trades count separately.
        bool stateCounted = adopted;
        void ApplyReported(OrderEvent update)
        {
            int before = order.Events.Count;
            Process(update);
            if (!stateCounted && order.Events.Count > before)
            {
                stateCounted = true;
                ReconciledDifferences++;
            }
        }

        if (order.Status == OrderStatus.Released)
        {
            Process(new OrderSubmitted(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId,
                report.AccountId, Guid.NewGuid(), report.TsAccepted, Clock.Timestamp));
        }

        if (report.OrderStatus == OrderStatus.Rejected && !order.IsClosed && order.FilledQuantity.IsZero)
        {
            ApplyReported(new OrderRejected(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId,
                report.AccountId, report.CancelReason ?? "reported rejected", Guid.NewGuid(), report.TsLast, Clock.Timestamp, true));
            return;
        }

        if (order.Status is OrderStatus.Initialized or OrderStatus.Submitted)
        {
            ApplyReported(new OrderAccepted(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId, report.VenueOrderId,
                report.AccountId, Guid.NewGuid(), report.TsAccepted, Clock.Timestamp, true));
        }

        if ((report.TsTriggered is not null || report.OrderStatus == OrderStatus.Triggered) && order.Status == OrderStatus.Accepted)
        {
            ApplyReported(new OrderTriggered(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId, report.VenueOrderId,
                report.AccountId, Guid.NewGuid(), report.TsTriggered ?? report.TsLast, Clock.Timestamp, true));
        }

        if (!order.IsClosed && (report.Quantity.Value != order.Quantity.Value ||
            (report.Price is { } px && (order.Price is not null || order is MarketToLimitOrder) && order.Price?.Value != px.Value) ||
            (report.TriggerPrice is { } tpx && order.TriggerPrice is { } current && tpx.Value != current.Value)))
        {
            ApplyReported(new OrderUpdated(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId, report.VenueOrderId,
                report.AccountId, report.Quantity, report.Price, report.TriggerPrice, Guid.NewGuid(), report.TsLast, Clock.Timestamp, true));
        }

        // Status may lead the trade page. Once a status delta was synthesised, the previously
        // missing trade ids are not evidence of additional size. Match only whole new trades
        // from the newest end of the page and let the existing delta path cover any shortfall.
        IEnumerable<FillReport> unseen = fills.Where(f => !AlreadyApplied(order, f.TradeId))
            .DistinctBy(f => f.TradeId).OrderBy(f => f.EventTime);
        if (order.SyntheticThrough is { } through)
        {
            decimal available = report.FilledQuantity.Value - order.FilledQuantity.Value;
            Stack<FillReport> recent = new();
            foreach (FillReport trade in unseen.Reverse())
            {
                if (trade.EventTime <= through || trade.LastQty.Value > available)
                {
                    break;
                }

                available -= trade.LastQty.Value;
                recent.Push(trade);
            }

            unseen = recent;
        }

        UnixNanos completeAt = report.TsLast;
        foreach (FillReport fill in unseen)
        {
            timeline.Add((fill.EventTime, () => ReconcileTrade(order, fill)));
            if (fill.EventTime > completeAt)
            {
                completeAt = fill.EventTime;
            }
        }

        timeline.Add((completeAt, () => FinishReport(order, report, ApplyReported)));
    }

    private void FinishReport(Order order, OrderStatusReport report, Action<OrderEvent> applyReported)
    {
        if (report.FilledQuantity > order.FilledQuantity)
        {
            Quantity missing = report.FilledQuantity - order.FilledQuantity;
            decimal? missingPrice = report.AvgPx;
            if (report.AvgPx is { } avg && order.AvgPx is { } previous && missing.Value > 0m)
            {
                decimal residual = (avg * report.FilledQuantity.Value - previous * order.FilledQuantity.Value) / missing.Value;
                if (residual > 0m)
                {
                    missingPrice = residual;
                }
            }

            // The missing slice models a weighted average over possibly many
            // executions and may fall between legal single-order price ticks.
            Price fillPx = missingPrice is { } pxMissing
                ? new Price(pxMissing, Math.Max(Price.InferPrecision(pxMissing), order.Price?.Precision ?? _cache.Instrument(order.MarketKey)?.PricePrecision ?? (byte)8))
                : order.Price ?? report.Price ?? Price.Zero(0);
            Instrument? instrument = _cache.Instrument(order.MarketKey);
            Currency currency = instrument?.QuoteCurrency ?? Currencies.USD;
            decimal before = order.FilledQuantity.Value;
            Process(new OrderFilled(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId, report.VenueOrderId, report.AccountId,
                new TradeId($"RECON-{report.VenueOrderId}-{order.FilledQuantity}"), null, order.Side, order.Type, missing, fillPx, currency, Money.Zero(currency), LiquiditySide.None,
                Guid.NewGuid(), report.TsLast, Clock.Timestamp, true, Order.SyntheticFill));
            if (order.FilledQuantity.Value > before)
            {
                ReconciledDifferences++;
            }
        }

        switch (report.OrderStatus)
        {
            case OrderStatus.Canceled when !order.IsClosed:
                applyReported(new OrderCanceled(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId, report.VenueOrderId, report.AccountId, Guid.NewGuid(), report.TsLast, Clock.Timestamp, true));
                break;
            case OrderStatus.Expired when !order.IsClosed:
                applyReported(new OrderExpired(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId, report.VenueOrderId, report.AccountId, Guid.NewGuid(), report.TsLast, Clock.Timestamp, true));
                break;
        }
    }

    private static bool AlreadyApplied(Order order, TradeId trade) =>
        order.TradeIds.Contains(trade) ||
        (order.TradeIds.Contains(new TradeId(trade.Value + SplitCloseSuffix)) &&
         order.TradeIds.Contains(new TradeId(trade.Value + SplitOpenSuffix)));

    private static decimal RestoredLimitOffset(OrderStatusReport report, Instrument instrument)
    {
        if (report.Price is not { } limit || report.TriggerPrice is not { } trigger)
        {
            return 0m;
        }

        decimal gap = Math.Abs(limit.Value - trigger.Value);
        return report.TrailingOffsetType switch
        {
            TrailingOffsetType.Ticks when instrument.PriceIncrement.Value > 0m => gap / instrument.PriceIncrement.Value,
            TrailingOffsetType.BasisPoints when trigger.Value != 0m => gap * 10000m / Math.Abs(trigger.Value),
            _ => gap,
        };
    }

    private Order? CreateExternalOrder(OrderStatusReport report, StrategyId? owner = null)
    {
        Instrument? instrument = _cache.Instrument(report.MarketKey);
        if (instrument is null)
        {
            RecordReconciliationFailure($"Cannot reconcile external order {report.VenueOrderId}: instrument {report.MarketKey} not in cache.");
            return null;
        }

        StrategyId strategyId = owner ?? (_externalClaims.TryGetValue(report.MarketKey, out StrategyId claimed) ? claimed : StrategyId.External);
        ClientOrderId clientOrderId = report.ClientOrderId ?? new ClientOrderId($"O-{report.VenueOrderId}");
        bool missingExpiry = report.TimeInForce == TimeInForce.Gtd && report.ExpireTime is null;
        if (missingExpiry)
        {
            // Adopt the resting order without inventing a deadline. The venue
            // retains expiry authority and later updates still close this order.
            Log.LogWarning("Venue order {OrderId} reported GTD without an expiry. Tracking as GTC until a venue update.", report.VenueOrderId);
        }

        OrderParams p = new()
        {
            ModuleHostId = _bus.ModuleHostId,
            StrategyId = strategyId,
            MarketKey = report.MarketKey,
            ClientOrderId = clientOrderId,
            Side = report.OrderSide,
            Quantity = report.Quantity,
            TimeInForce = missingExpiry ? TimeInForce.Gtc : report.TimeInForce,
            PostOnly = report.PostOnly,
            ReduceOnly = report.ReduceOnly,
            Contingency = report.Contingency,
            OrderListId = report.OrderListId,
            InitId = Guid.NewGuid(),
            CreatedTime = report.TsAccepted,
            Tags = report.Tags ?? [],
        };

        Order order = report.OrderType switch
        {
            OrderType.Limit => LimitOrder.Create(p, report.Price ?? Price.Zero(instrument.PricePrecision), report.ExpireTime, report.DisplayQuantity),
            OrderType.StopMarket => StopMarketOrder.Create(p, report.TriggerPrice ?? Price.Zero(instrument.PricePrecision), report.TriggerType, report.ExpireTime),
            OrderType.StopLimit => StopLimitOrder.Create(p, report.Price ?? Price.Zero(instrument.PricePrecision), report.TriggerPrice ?? Price.Zero(instrument.PricePrecision), report.TriggerType, report.ExpireTime, report.DisplayQuantity),
            OrderType.MarketIfTouched => MarketIfTouchedOrder.Create(p, report.TriggerPrice ?? Price.Zero(instrument.PricePrecision), report.TriggerType, report.ExpireTime),
            OrderType.LimitIfTouched => LimitIfTouchedOrder.Create(p, report.Price ?? Price.Zero(instrument.PricePrecision), report.TriggerPrice ?? Price.Zero(instrument.PricePrecision), report.TriggerType, report.ExpireTime, report.DisplayQuantity),
            OrderType.TrailingStopMarket => TrailingStopMarketOrder.Create(p, report.TrailingOffset ?? 0m, report.TrailingOffsetType, report.TriggerPrice, null, report.TriggerType, report.ExpireTime),
            OrderType.TrailingStopLimit => TrailingStopLimitOrder.Create(p, report.TrailingOffset ?? 0m, RestoredLimitOffset(report, instrument), report.TrailingOffsetType, report.Price, report.TriggerPrice, null, report.TriggerType, report.ExpireTime),
            OrderType.MarketToLimit => MarketToLimitOrder.Create(p, report.ExpireTime, report.DisplayQuantity),
            _ => MarketOrder.Create(p with { TimeInForce = report.TimeInForce is TimeInForce.Gtd or TimeInForce.AtTheOpen or TimeInForce.AtTheClose ? TimeInForce.Gtc : report.TimeInForce }),
        };

        _cache.AddOrder(order);
        if (owner is null)
        {
            ReconciledDifferences++;
        }
        Log.LogInformation("Reconciled external order {ClientOrderId} ({VenueOrderId}) for {StrategyId}", clientOrderId, report.VenueOrderId, strategyId);
        Publish(order, order.InitEvent);
        return order;
    }

    private void ReconcilePositionReport(PositionStatusReport report)
    {
        Position[] positions = _cache.PositionsOpen(marketKey: report.MarketKey)
            .Where(p => p.AccountId == report.AccountId && (report.VenuePositionId is null || p.Id == report.VenuePositionId))
            .ToArray();
        decimal cached = positions.Sum(p => p.SignedQuantity);
        decimal difference = report.SignedQuantity - cached;
        if (difference == 0m)
        {
            return;
        }

        Log.LogWarning("Position mismatch for {MarketKey}: cached {Cached}, venue {Venue}", report.MarketKey, cached, report.SignedQuantity);
        Instrument? instrument = _cache.Instrument(report.MarketKey);
        if (instrument is null)
        {
            RecordReconciliationFailure($"Cannot adopt position on {report.MarketKey}: missing instrument.");
            return;
        }

        decimal? price = report.AvgPxOpen is > 0m ? report.AvgPxOpen :
            _cache.QuoteTick(report.MarketKey)?.Mid.Value ?? _cache.TradeTick(report.MarketKey)?.Price.Value;
        if (price is not > 0m)
        {
            RecordReconciliationFailure($"Cannot reconcile {report.MarketKey} without a price.");
            return;
        }

        // Reductions belong to the position being reduced. Only genuinely new
        // exposure is adopted under a registered claim or the external strategy.
        var reducing = positions.Where(p => Math.Sign(p.SignedQuantity) != Math.Sign(difference)).ToArray();
        if (reducing.Length > 1 && reducing.Sum(p => Math.Abs(p.SignedQuantity)) > Math.Abs(difference))
        {
            RecordReconciliationFailure($"Unattributed partial reduction across multiple positions for {report.MarketKey}.");
            return;
        }

        foreach (Position held in reducing)
        {
            decimal reduction = Math.Sign(difference) * Math.Min(Math.Abs(held.SignedQuantity), Math.Abs(difference));
            if (!BookPositionDelta(report, instrument, price.Value, reduction, held.StrategyId, held.Id))
            {
                return;
            }

            difference -= reduction;
        }

        if (difference != 0m)
        {
            StrategyId strategy = _externalClaims.TryGetValue(report.MarketKey, out StrategyId claimed) ? claimed : StrategyId.External;
            if (report.VenuePositionId is not null && positions is [var named])
            {
                strategy = named.StrategyId;
                if (report.AvgPxOpen is > 0m && Math.Sign(named.SignedQuantity) == Math.Sign(difference))
                {
                    decimal total = Math.Abs(report.SignedQuantity), held = Math.Abs(named.SignedQuantity);
                    decimal residual = instrument.IsInverse
                        ? total / report.AvgPxOpen.Value - held / named.AvgPxOpen
                        : total * report.AvgPxOpen.Value - held * named.AvgPxOpen;
                    if (residual <= 0m)
                    {
                        RecordReconciliationFailure($"Reported cost basis for {named.Id} is incompatible with its open quantity.");
                        return;
                    }
                    price = instrument.IsInverse ? Math.Abs(difference) / residual : residual / Math.Abs(difference);
                }
            }

            if (!BookPositionDelta(report, instrument, price.Value, difference, strategy, report.VenuePositionId))
            {
                return;
            }
        }

        ReconciledDifferences++;
    }

    private bool BookPositionDelta(PositionStatusReport report, Instrument instrument, decimal price, decimal difference,
        StrategyId strategyId, PositionId? target)
    {
        OrderSide side = difference > 0m ? OrderSide.Buy : OrderSide.Sell;
        Quantity quantity = new(Math.Abs(difference), Math.Max(instrument.SizePrecision, Price.InferPrecision(difference)));
        ClientOrderId clientOrderId;
        VenueOrderId venueOrderId;
        do
        {
            clientOrderId = new ClientOrderId($"RECON-POS-{report.MarketKey.Symbol}-{++_reconciledPositions}");
            venueOrderId = new VenueOrderId($"P-{clientOrderId.Value}");
        }
        while (_cache.OrderExists(clientOrderId) || _cache.OrderForVenueId(venueOrderId) is not null);

        OrderStatusReport adopted = new(report.AccountId, report.MarketKey, clientOrderId, venueOrderId, side, OrderType.Market, TimeInForce.Gtc,
            OrderStatus.Filled, quantity, quantity, report.TsLast, report.TsLast, report.CreatedTime, Guid.NewGuid(), AvgPx: price);
        Order? order = CreateExternalOrder(adopted, strategyId);
        if (order is null)
        {
            return false;
        }

        if (target is { } position)
        {
            _cache.BindPosition(order, position);
        }

        Process(new OrderAccepted(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId, venueOrderId, report.AccountId, Guid.NewGuid(), report.TsLast, Clock.Timestamp, true));
        Process(new OrderFilled(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId, venueOrderId, report.AccountId,
            new TradeId($"RECON-POS-{clientOrderId.Value}"), target, side, OrderType.Market, quantity,
            new Price(price, Math.Max(instrument.PricePrecision, Price.InferPrecision(price))),
            instrument.QuoteCurrency, Money.Zero(instrument.QuoteCurrency), LiquiditySide.None, Guid.NewGuid(), report.TsLast, Clock.Timestamp, true,
            "Adopted from the venue's position report"));
        if (order.Status != OrderStatus.Filled)
        {
            RecordReconciliationFailure($"Could not apply the reported position for {report.MarketKey}.");
            return false;
        }

        return true;
    }
}
