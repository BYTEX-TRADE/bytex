using Bytex.Core.Common;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Model.Reports;
using Microsoft.Extensions.Logging;

namespace Bytex.Core.Adapters;

/// <summary>
/// Base class for data clients: sink plumbing, connection state, and default no-op command handlers.
/// </summary>
public abstract class DataClientBase : Component, IDataClient
{
    private IDataClientSink? _sink;

    protected DataClientBase(ClientId clientId, Venue? venue, TradingRuntimeServices services)
        : base(new ComponentId($"DataClient-{clientId}"))
    {
        ArgumentNullException.ThrowIfNull(services);
        ClientId = clientId;
        Venue = venue;
        Services = services;
        Initialize(services.Clock, services.Logging);
    }

    public ClientId ClientId { get; }

    public Venue? Venue { get; }

    public bool IsConnected { get; protected set; }

    protected TradingRuntimeServices Services { get; }

    protected IDataClientSink Sink => _sink ?? throw new InvalidOperationException($"Data client {ClientId} has no sink attached.");

    public void AttachSink(IDataClientSink sink) => _sink = sink ?? throw new ArgumentNullException(nameof(sink));

    public virtual Task ConnectAsync(CancellationToken ct)
    {
        IsConnected = true;
        Sink.OnConnected(ClientId);
        return Task.CompletedTask;
    }

    public virtual Task DisconnectAsync(CancellationToken ct)
    {
        IsConnected = false;
        Sink.OnDisconnected(ClientId, "disconnect requested");
        return Task.CompletedTask;
    }

    public virtual Task SubscribeAsync(SubscribeCommand command, CancellationToken ct) => Task.CompletedTask;

    public virtual Task UnsubscribeAsync(UnsubscribeCommand command, CancellationToken ct) => Task.CompletedTask;

    internal Func<RequestCommand, CancellationToken, Task>? HistoricalRequestHandler { get; set; }

    public virtual Task RequestAsync(RequestCommand command, CancellationToken ct)
    {
        if (HistoricalRequestHandler is { } handle) { return handle(command, ct); }
        Sink.OnResponse(new DataResponse(command.CommandId, ClientId, Venue, typeof(IData), [], Clock.Timestamp, command.Requester, "Historical requests are not supported by this client."));
        return Task.CompletedTask;
    }

    protected void HandleData(IData data) => Sink.OnData(data);

    protected void HandleInstrument(Instrument instrument) => Sink.OnInstrument(instrument);

    protected void HandleResponse(DataResponse response) => Sink.OnResponse(response);

    protected void SendResponse(RequestCommand request, Type dataType, IReadOnlyList<IData> data) =>
        Sink.OnResponse(new DataResponse(request.CommandId, ClientId, Venue, dataType, data, Clock.Timestamp, request.Requester));

    protected void SendErrorResponse(RequestCommand request, string error) =>
        Sink.OnResponse(new DataResponse(request.CommandId, ClientId, Venue, typeof(IData), [], Clock.Timestamp, request.Requester, error));

    /// <summary>
    /// The instrument a historical request is about, or a refusal naming the one that could not be resolved.
    ///
    /// <para>
    /// Every fetch used to answer an unresolved instrument with an empty list, which is the same answer as "the
    /// venue holds no history for that period". A caller could not tell the two apart, and the one that means
    /// "I never asked the venue anything" is the one worth knowing about: a chart that draws nothing and a
    /// warm-up that finds no bars look identical to a person, and neither says the instrument was simply not
    /// loaded. The request paths already turn a thrown exception into a logged error and an error response, so
    /// the refusal reaches the requester rather than the log alone.
    /// </para>
    /// </summary>
    protected Instrument RequireLoaded(Instrument? instrument, MarketKey marketKey) =>
        instrument ?? throw new InvalidOperationException(
            $"{marketKey} is not loaded by the {Venue} data client, so its history was never requested from the "
            + "venue. This is a refusal and not an empty result. Load the instrument first: a node does it at "
            + "start-up, and a client driven on its own does it with RequestInstrument.");

    protected void NotifyConnected()
    {
        IsConnected = true;
        Sink.OnConnected(ClientId);
    }

    protected void NotifyDisconnected(string reason)
    {
        IsConnected = false;
        Sink.OnDisconnected(ClientId, reason);
    }
}

/// <summary>
/// Base class for execution clients: sink plumbing and event construction helpers that keep events consistent.
/// </summary>
public abstract class ExecutionClientBase : Component, IExecutionClient
{
    private IExecutionClientSink? _sink;

    protected ExecutionClientBase(ClientId clientId, Venue venue, AccountId accountId, AccountType accountType, Currency? baseCurrency, OmsType omsType, TradingRuntimeServices services)
        : base(new ComponentId($"ExecClient-{clientId}"))
    {
        ArgumentNullException.ThrowIfNull(services);
        ClientId = clientId;
        Venue = venue;
        AccountId = accountId;
        AccountType = accountType;
        BaseCurrency = baseCurrency;
        OmsType = omsType;
        Services = services;
        Initialize(services.Clock, services.Logging);
    }

    public ClientId ClientId { get; }

    public Venue Venue { get; }

    public AccountId AccountId { get; }

    public AccountType AccountType { get; }

    public Currency? BaseCurrency { get; }

    public OmsType OmsType { get; }

    public bool IsConnected { get; protected set; }

    protected TradingRuntimeServices Services { get; }

    protected ModuleHostId ModuleHostId => Services.ModuleHostId;

    /// <summary>
    /// The order a venue's execution message is about, or null when this node did not place it.
    ///
    /// <para>
    /// A stream carries everything that happens to an ACCOUNT, not everything that happens to this node's orders: a
    /// person trading the same account by hand, another node on the same key, an order left behind by a previous run.
    /// There is nothing here to report such a message against, and reporting it under an invented strategy attaches
    /// the venue's activity to an order that does not exist - which the engine then drops with a warning, so all it
    /// ever produces is a log line about somebody else's order.
    /// </para>
    ///
    /// <para>
    /// Both ids are tried, and that is the part worth getting right: a venue may echo a client order id that is not
    /// the one it was sent - a broker prefix, a venue that rewrites ids - and the engine keeps an index by venue
    /// order id for exactly that. An adapter that refused on the client id alone would throw away events for its OWN
    /// orders, which is a worse failure than the noise it set out to remove.
    /// </para>
    /// </summary>
    /// <param name="clientOrderId">The client order id the message carries, if any.</param>
    /// <param name="venueOrderId">The venue's own id for the order, if the message carries one.</param>
    protected Order? OrderPlacedHere(string? clientOrderId, string? venueOrderId)
    {
        if (!string.IsNullOrWhiteSpace(clientOrderId) && Services.Cache.Order(new ClientOrderId(clientOrderId)) is { } own &&
            own.MarketKey.Venue == Venue)
        {
            return own;
        }

        return !string.IsNullOrWhiteSpace(venueOrderId) && Services.Cache.OrderForVenueId(new VenueOrderId(venueOrderId)) is { } matched &&
            matched.MarketKey.Venue == Venue ? matched : null;
    }

    protected IExecutionClientSink Sink => _sink ?? throw new InvalidOperationException($"Execution client {ClientId} has no sink attached.");

    public void AttachSink(IExecutionClientSink sink) => _sink = sink ?? throw new ArgumentNullException(nameof(sink));

    public virtual Task ConnectAsync(CancellationToken ct)
    {
        IsConnected = true;
        Sink.OnConnected(ClientId);
        return Task.CompletedTask;
    }

    public virtual Task DisconnectAsync(CancellationToken ct)
    {
        IsConnected = false;
        Sink.OnDisconnected(ClientId, "disconnect requested");
        return Task.CompletedTask;
    }

    public abstract Task SubmitOrderAsync(SubmitOrder command, CancellationToken ct);

    /// <summary>
    /// Orders held back until the order that triggers them fills, keyed by that order. A one-triggers-other list is
    /// an entry and the exits that only make sense once it is on: sending the exits with the entry puts working
    /// orders at the venue against a position that does not exist yet.
    ///
    /// <para>
    /// A child is released sized to what the parent has filled so far, in proportion to the size it was built at -
    /// a bracket's exits are built at the entry's full quantity, so an entry of 10 that has filled 1 releases exits
    /// of 1, not 10. Releasing at full size on the first partial fill puts exits at the venue for a position nine
    /// times larger than the one held: a reduce-only venue rejects or clamps them unpredictably, and one that does
    /// not enforce it fills them into a position nobody asked for. As the parent fills further, a released child is
    /// resized up to match through the execution engine; if a venue refuses that resize the child stays at the
    /// smaller size, which under-protects rather than over-sells.
    /// </para>
    /// </summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<ClientOrderId, SubmitOrderList> _heldChildren = new();

    /// <summary>How much of each held parent has filled, and how much of each child has gone out at that size.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<ClientOrderId, HeldSizing> _heldSizing = new();

    private sealed class HeldSizing(decimal parentQuantity)
    {
        public object Gate { get; } = new();

        public decimal ParentQuantity { get; set; } = parentQuantity;

        public decimal FilledQuantity { get; set; }

        public HashSet<TradeId> SeenTrades { get; } = new();

        public Dictionary<ClientOrderId, HeldChildSizing> Children { get; } = new();
    }

    private sealed class HeldChildSizing(Quantity originalQuantity)
    {
        public Quantity OriginalQuantity { get; } = originalQuantity;

        /// <summary>The size last sent to the venue, or zero while the child is still held.</summary>
        public Quantity ReleasedQuantity { get; set; } = Quantity.Zero(originalQuantity.Precision);

        public bool Released { get; set; }

        /// <summary>The released child ended without filling (rejected/canceled/expired/denied): never resize it.</summary>
        public bool Dead { get; set; }
    }

    private HeldSizing SizingFor(ClientOrderId parent, SubmitOrderList list)
    {
        return _heldSizing.GetOrAdd(parent, _ =>
        {
            // The parent's own quantity is what a child's size is proportioned against. It is in the same list in
            // every bracket the factory builds; a child whose parent is not listed is proportioned against its own
            // size, which is the bracket shape anyway. A quote-quantity parent's quantity is in currency while its
            // fills are in base units, so no proportion can be derived: sizing is left at the full child size,
            // exactly as before this tracking existed.
            Order? entry = list.OrderList.Orders.FirstOrDefault(o => o.ClientOrderId == parent);
            HeldSizing sizing = new(entry is { IsQuoteQuantity: false } ? entry.Quantity.Value : 0m);
            foreach (Order child in list.OrderList.Orders)
            {
                if (child.ParentOrderId == parent)
                {
                    sizing.Children[child.ClientOrderId] = new HeldChildSizing(child.Quantity);
                }
            }

            return sizing;
        });
    }

    // A live sink may post messages to the runtime loop. In that case the coordinator owns
    // the release decision once the fill is applied, not the thread that queued the message.
    internal bool CoordinatedFills { get; set; }

    internal bool HasHeldChildren(ClientOrderId parent) => _heldChildren.ContainsKey(parent);

    internal void RestoreHeldChildren(Order entry, OrderList list, PositionId? positionId)
    {
        if (entry.ModuleHostId == ModuleHostId && list.Orders.Any(o => o.ParentOrderId == entry.ClientOrderId && o.Status == OrderStatus.Initialized))
        {
            SubmitOrderList restored = new(entry.ModuleHostId, entry.StrategyId, list,
                positionId, entry.OrderScheduleId, ClientId, Guid.NewGuid(), Clock.Timestamp);
            if (_heldChildren.TryAdd(entry.ClientOrderId, restored))
            {
                SizingFor(entry.ClientOrderId, restored);
            }
        }
    }

    public virtual async Task SubmitOrderListAsync(SubmitOrderList command, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(command);

        // One-triggers-other: the parents go now, the children wait for the fill that triggers them. Any other
        // contingency - one-cancels-other, one-updates-other - is a set of orders that belong at the venue together.
        bool oto = command.OrderList.Orders.Any(o => o.Contingency == ContingencyType.Oto);
        HashSet<ClientOrderId> registeredParents = new();
        if (oto)
        {
            // Register every leg before the first call out. The stream may beat the REST reply.
            foreach (Order child in command.OrderList.Orders)
            {
                if (child.ParentOrderId is { } parent && _heldChildren.TryAdd(parent, command))
                {
                    registeredParents.Add(parent);
                    SizingFor(parent, command);
                }
            }
        }

        foreach (Order order in command.OrderList.Orders)
        {
            if (oto && order.ParentOrderId is not null) { continue; }
            bool registered = registeredParents.Contains(order.ClientOrderId);
            try
            {
                await SubmitOrderAsync(new SubmitOrder(command.ModuleHostId, command.StrategyId, order, command.PositionId,
                    order.OrderScheduleId, command.ClientId, Guid.NewGuid(), Clock.Timestamp), ct).ConfigureAwait(false);
            }
            catch
            {
                if (registered)
                {
                    _heldChildren.TryRemove(new KeyValuePair<ClientOrderId, SubmitOrderList>(order.ClientOrderId, command));
                    _heldSizing.TryRemove(order.ClientOrderId, out _);
                }
                throw;
            }
        }
    }

    /// <summary>
    /// Releases what was waiting on an order, sized to what that order has filled, and resizes what was already
    /// released as it fills further. The children go back through the execution engine rather than straight at the
    /// venue, so they are judged by the same rules as any other order the strategy sends - a child released into an
    /// account that can no longer carry it is refused, not quietly worked. Callers that know the parent's
    /// cumulative filled quantity pass it; the direct fill path accumulates it trade by trade instead.
    /// </summary>
    internal void ReleaseHeldChildren(ClientOrderId parent, UnixNanos ts, PositionId? position = null,
        Quantity? filledQuantity = null, Quantity? parentQuantity = null)
    {
        if (!_heldChildren.TryGetValue(parent, out SubmitOrderList? list))
        {
            return;
        }

        HeldSizing sizing = SizingFor(parent, list);
        lock (sizing.Gate)
        {
            if (parentQuantity is { } knownParent && knownParent.IsPositive)
            {
                sizing.ParentQuantity = knownParent.Value;
            }

            if (filledQuantity is { } cumulative)
            {
                sizing.FilledQuantity = Math.Max(sizing.FilledQuantity, cumulative.Value);
            }

            decimal fraction = sizing.ParentQuantity <= 0m
                ? 1m
                : Math.Min(1m, sizing.FilledQuantity / sizing.ParentQuantity);

            foreach (Order order in list.OrderList.Orders)
            {
                if (order.ParentOrderId != parent || order.StrategyId != list.StrategyId || order.MarketKey != list.MarketKey)
                {
                    continue;
                }

                if (!sizing.Children.TryGetValue(order.ClientOrderId, out HeldChildSizing? child))
                {
                    child = sizing.Children[order.ClientOrderId] = new HeldChildSizing(order.Quantity);
                }

                if (!child.Released && order.Status != OrderStatus.Initialized)
                {
                    continue;
                }

                if (child.Dead || (child.Released && order.IsClosed && order.Status != OrderStatus.Filled))
                {
                    // The exit already ended: a ModifyOrder at a dead child protects nothing and only
                    // hides that the position is short an exit. Surface it once, then leave it alone.
                    if (!child.Dead)
                    {
                        child.Dead = true;
                        Log.LogWarning(
                            "Released exit {ClientOrderId} at {Venue} ended ({Status}) before {Parent} finished filling; it will not be resized",
                            order.ClientOrderId, Venue, order.Status, parent);
                    }

                    continue;
                }

                // Rounded down, never up: a child a fraction larger than the filled proportion is the oversizing
                // this exists to prevent, in miniature.
                Quantity target = FloorToPrecision(child.OriginalQuantity.Value * fraction, child.OriginalQuantity.Precision);
                if (target <= child.ReleasedQuantity)
                {
                    continue;
                }

                if (!child.Released)
                {
                    if (target != order.Quantity)
                    {
                        order.ResizeUnsubmitted(target);
                        GenerateOrderUpdated(list.StrategyId, order.MarketKey, order.ClientOrderId, order.VenueOrderId,
                            target, order.Price, order.TriggerPrice, ts);
                    }

                    Log.LogInformation(
                        "Releasing {ClientOrderId} at {Venue} sized {Quantity}: {Parent} has filled {Filled} of {ParentQuantity}",
                        order.ClientOrderId, Venue, target, parent, sizing.FilledQuantity, sizing.ParentQuantity);
                    SubmitOrder submit = new(list.ModuleHostId, list.StrategyId, order, position ?? list.PositionId,
                        order.OrderScheduleId, ClientId, Guid.NewGuid(), ts);
                    if (Services.MessageBus.IsRegistered(Endpoints.OrderPolicyExecute))
                    {
                        Services.MessageBus.Send(Endpoints.OrderPolicyExecute, new ReleaseHeldOrder(submit));
                    }
                    else
                    {
                        Services.MessageBus.Send(Endpoints.OrderCoordinatorExecute, submit);
                    }
                    child.Released = true;
                }
                else
                {
                    Log.LogInformation(
                        "Resizing {ClientOrderId} at {Venue} to {Quantity}: {Parent} has filled {Filled} of {ParentQuantity}",
                        order.ClientOrderId, Venue, target, parent, sizing.FilledQuantity, sizing.ParentQuantity);
                    ModifyOrder modify = new(list.ModuleHostId, list.StrategyId, order.MarketKey, order.ClientOrderId,
                        order.VenueOrderId, target, null, null, ClientId, Guid.NewGuid(), ts);
                    Services.MessageBus.Send(
                        Services.MessageBus.IsRegistered(Endpoints.OrderPolicyExecute)
                            ? Endpoints.OrderPolicyExecute
                            : Endpoints.OrderCoordinatorExecute,
                        modify);
                }

                child.ReleasedQuantity = target;
            }

            if (fraction >= 1m)
            {
                _heldChildren.TryRemove(parent, out _);
                _heldSizing.TryRemove(parent, out _);
            }
        }
    }

    private static Quantity FloorToPrecision(decimal value, byte precision)
    {
        decimal scale = 1m;
        for (int i = 0; i < precision; i++)
        {
            scale *= 10m;
        }

        return new Quantity(Math.Floor(value * scale) / scale, precision);
    }

    private void MarkReleasedChildDead(ClientOrderId clientOrderId)
    {
        foreach (HeldSizing sizing in _heldSizing.Values)
        {
            lock (sizing.Gate)
            {
                if (sizing.Children.TryGetValue(clientOrderId, out HeldChildSizing? child) && child.Released && !child.Dead)
                {
                    child.Dead = true;
                    Log.LogWarning(
                        "Released exit {ClientOrderId} at {Venue} ended before its parent finished filling; it will not be resized",
                        clientOrderId, Venue);
                }
            }
        }
    }

    private void DropHeldChildren(ClientOrderId parent, UnixNanos ts)
    {
        if (!CoordinatedFills)
        {
            foreach (Order child in TakeHeldChildren(parent))
            {
                Sink.OnOrderEvent(new OrderCanceled(child.ModuleHostId, child.StrategyId, child.MarketKey,
                    child.ClientOrderId, null, null, Guid.NewGuid(), ts, Clock.Timestamp));
            }
        }
    }

    internal IEnumerable<Order> TakeHeldChildren(ClientOrderId parent)
    {
        _heldSizing.TryRemove(parent, out _);
        return _heldChildren.TryRemove(parent, out SubmitOrderList? list)
            ? list.OrderList.Orders.Where(o => o.ParentOrderId == parent && o.Status == OrderStatus.Initialized)
            : [];
    }

    public abstract Task ModifyOrderAsync(ModifyOrder command, CancellationToken ct);

    public abstract Task CancelOrderAsync(CancelOrder command, CancellationToken ct);

    public virtual async Task CancelAllOrdersAsync(CancelAllOrders command, CancellationToken ct)
    {
        foreach (Order order in Services.Cache.Orders(marketKey: command.MarketKey, strategyId: command.StrategyId, side: command.OrderSide))
        {
            // A submitted order can already be working at the venue before its
            // acknowledgement arrives. Cancel it by client order ID.
            if (order.ModuleHostId != command.ModuleHostId || (order.AccountId is { } account && account != AccountId) ||
                (!order.IsOpen && order.Status != OrderStatus.Submitted))
            {
                continue;
            }

            await CancelOrderAsync(new CancelOrder(command.ModuleHostId, command.StrategyId, command.MarketKey, order.ClientOrderId, order.VenueOrderId, command.ClientId, Guid.NewGuid(), Clock.Timestamp), ct).ConfigureAwait(false);
        }
    }

    public virtual async Task BatchCancelOrdersAsync(BatchCancelOrders command, CancellationToken ct)
    {
        foreach (CancelOrder cancel in command.Cancels)
        {
            await CancelOrderAsync(cancel, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Asks the venue what became of one order. Answering this with a completed task - as this did until a count of
    /// what each venue implements found it - tells the caller the query worked and leaves it waiting for an answer
    /// that is never coming. A venue that reports orders at all can answer it, so the answer is fetched here rather
    /// than left to each adapter to remember: Binance had it and Bybit and KuCoin did not, for no reason either of
    /// them could have given.
    /// </summary>
    public virtual async Task QueryOrderAsync(QueryOrder command, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(command);
        OrderStatusReport? report = await GenerateOrderStatusReportAsync(command.MarketKey, command.ClientOrderId, command.VenueOrderId, ct).ConfigureAwait(false);
        if (report is null)
        {
            // Either the venue has never heard of this order or this client cannot ask. Both are worth saying out
            // loud, because the caller asked a question and there is no answer to it.
            Log.LogWarning(
                "Order status {ClientOrderId} at {Venue}: nothing came back, so either the venue does not know this order or this client cannot ask after one",
                command.ClientOrderId, Venue);
            return;
        }

        // The order's own fills, so that anything this node missed is applied with the venue's trade ids instead of
        // being worked out by subtraction. One extra request, and the difference between a real trade and a
        // synthesised one is the difference between a report that can be audited and one that cannot.
        IReadOnlyList<FillReport> fills = await GenerateFillReportsAsync(command.MarketKey, report.VenueOrderId, null, null, ct).ConfigureAwait(false);

        Log.LogInformation(
            "Order status {ClientOrderId}: {Status} filled {Filled}/{Quantity}, {Fills} fill(s) reported",
            report.ClientOrderId, report.OrderStatus, report.FilledQuantity, report.Quantity, fills.Count);

        // Answering only the log would leave the caller exactly where it was: the point of asking is that the order
        // this node holds catches up with the one the venue holds.
        Services.MessageBus.Send(Endpoints.OrderCoordinatorProcess, new QueryOrderAnswer(report, fills));
    }

    public virtual Task<ExecutionMassStatus?> GenerateMassStatusAsync(UnixNanos? since, CancellationToken ct) => Task.FromResult<ExecutionMassStatus?>(null);

    public virtual Task<OrderStatusReport?> GenerateOrderStatusReportAsync(MarketKey marketKey, ClientOrderId? clientOrderId, VenueOrderId? venueOrderId, CancellationToken ct) => Task.FromResult<OrderStatusReport?>(null);

    public virtual Task<IReadOnlyList<OrderStatusReport>> GenerateOrderStatusReportsAsync(MarketKey? marketKey, UnixNanos? start, UnixNanos? end, bool openOnly, CancellationToken ct) => Task.FromResult<IReadOnlyList<OrderStatusReport>>([]);

    public virtual Task<IReadOnlyList<FillReport>> GenerateFillReportsAsync(MarketKey? marketKey, VenueOrderId? venueOrderId, UnixNanos? start, UnixNanos? end, CancellationToken ct) => Task.FromResult<IReadOnlyList<FillReport>>([]);

    public virtual Task<IReadOnlyList<PositionStatusReport>> GeneratePositionStatusReportsAsync(MarketKey? marketKey, UnixNanos? start, UnixNanos? end, CancellationToken ct) => Task.FromResult<IReadOnlyList<PositionStatusReport>>([]);

    // ----- Event generation helpers -----

    protected void GenerateOrderSubmitted(StrategyId strategyId, MarketKey marketKey, ClientOrderId clientOrderId, UnixNanos eventTime) =>
        Sink.OnOrderEvent(new OrderSubmitted(ModuleHostId, strategyId, marketKey, clientOrderId, AccountId, Guid.NewGuid(), eventTime, Clock.Timestamp));

    protected void GenerateOrderAccepted(StrategyId strategyId, MarketKey marketKey, ClientOrderId clientOrderId, VenueOrderId venueOrderId, UnixNanos eventTime, bool reconciliation = false) =>
        Sink.OnOrderEvent(new OrderAccepted(ModuleHostId, strategyId, marketKey, clientOrderId, venueOrderId, AccountId, Guid.NewGuid(), eventTime, Clock.Timestamp, reconciliation));

    protected void GenerateOrderRejected(StrategyId strategyId, MarketKey marketKey, ClientOrderId clientOrderId, string reason, UnixNanos eventTime, bool reconciliation = false)
    {
        SinkRejected(strategyId, marketKey, clientOrderId, reason, eventTime, reconciliation);
        MarkReleasedChildDead(clientOrderId);
        DropHeldChildren(clientOrderId, eventTime);
    }

    private void SinkRejected(StrategyId strategyId, MarketKey marketKey, ClientOrderId clientOrderId, string reason, UnixNanos eventTime, bool reconciliation) =>
        Sink.OnOrderEvent(new OrderRejected(ModuleHostId, strategyId, marketKey, clientOrderId, AccountId, reason, Guid.NewGuid(), eventTime, Clock.Timestamp, reconciliation));

    protected void GenerateOrderCanceled(StrategyId strategyId, MarketKey marketKey, ClientOrderId clientOrderId, VenueOrderId? venueOrderId, UnixNanos eventTime, bool reconciliation = false)
    {
        SinkCanceled(strategyId, marketKey, clientOrderId, venueOrderId, eventTime, reconciliation);
        MarkReleasedChildDead(clientOrderId);
        DropHeldChildren(clientOrderId, eventTime);
    }

    private void SinkCanceled(StrategyId strategyId, MarketKey marketKey, ClientOrderId clientOrderId, VenueOrderId? venueOrderId, UnixNanos eventTime, bool reconciliation) =>
        Sink.OnOrderEvent(new OrderCanceled(ModuleHostId, strategyId, marketKey, clientOrderId, venueOrderId, AccountId, Guid.NewGuid(), eventTime, Clock.Timestamp, reconciliation));

    protected void GenerateOrderExpired(StrategyId strategyId, MarketKey marketKey, ClientOrderId clientOrderId, VenueOrderId? venueOrderId, UnixNanos eventTime, bool reconciliation = false)
    {
        SinkExpired(strategyId, marketKey, clientOrderId, venueOrderId, eventTime, reconciliation);
        MarkReleasedChildDead(clientOrderId);
        DropHeldChildren(clientOrderId, eventTime);
    }

    private void SinkExpired(StrategyId strategyId, MarketKey marketKey, ClientOrderId clientOrderId, VenueOrderId? venueOrderId, UnixNanos eventTime, bool reconciliation) =>
        Sink.OnOrderEvent(new OrderExpired(ModuleHostId, strategyId, marketKey, clientOrderId, venueOrderId, AccountId, Guid.NewGuid(), eventTime, Clock.Timestamp, reconciliation));

    protected void GenerateOrderTriggered(StrategyId strategyId, MarketKey marketKey, ClientOrderId clientOrderId, VenueOrderId? venueOrderId, UnixNanos eventTime, bool reconciliation = false) =>
        Sink.OnOrderEvent(new OrderTriggered(ModuleHostId, strategyId, marketKey, clientOrderId, venueOrderId, AccountId, Guid.NewGuid(), eventTime, Clock.Timestamp, reconciliation));

    protected void GenerateOrderPendingUpdate(StrategyId strategyId, MarketKey marketKey, ClientOrderId clientOrderId, VenueOrderId? venueOrderId, UnixNanos eventTime) =>
        Sink.OnOrderEvent(new OrderPendingUpdate(ModuleHostId, strategyId, marketKey, clientOrderId, venueOrderId, AccountId, Guid.NewGuid(), eventTime, Clock.Timestamp));

    protected void GenerateOrderPendingCancel(StrategyId strategyId, MarketKey marketKey, ClientOrderId clientOrderId, VenueOrderId? venueOrderId, UnixNanos eventTime) =>
        Sink.OnOrderEvent(new OrderPendingCancel(ModuleHostId, strategyId, marketKey, clientOrderId, venueOrderId, AccountId, Guid.NewGuid(), eventTime, Clock.Timestamp));

    protected void GenerateOrderModifyRejected(StrategyId strategyId, MarketKey marketKey, ClientOrderId clientOrderId, VenueOrderId? venueOrderId, string reason, UnixNanos eventTime) =>
        Sink.OnOrderEvent(new OrderModifyRejected(ModuleHostId, strategyId, marketKey, clientOrderId, venueOrderId, AccountId, reason, Guid.NewGuid(), eventTime, Clock.Timestamp));

    protected void GenerateOrderCancelRejected(StrategyId strategyId, MarketKey marketKey, ClientOrderId clientOrderId, VenueOrderId? venueOrderId, string reason, UnixNanos eventTime) =>
        Sink.OnOrderEvent(new OrderCancelRejected(ModuleHostId, strategyId, marketKey, clientOrderId, venueOrderId, AccountId, reason, Guid.NewGuid(), eventTime, Clock.Timestamp));

    protected void GenerateOrderUpdated(StrategyId strategyId, MarketKey marketKey, ClientOrderId clientOrderId, VenueOrderId? venueOrderId, Quantity quantity, Price? price, Price? triggerPrice, UnixNanos eventTime, bool reconciliation = false) =>
        Sink.OnOrderEvent(new OrderUpdated(ModuleHostId, strategyId, marketKey, clientOrderId, venueOrderId, AccountId, quantity, price, triggerPrice, Guid.NewGuid(), eventTime, Clock.Timestamp, reconciliation));

    protected void GenerateOrderFilled(StrategyId strategyId, MarketKey marketKey, ClientOrderId clientOrderId, VenueOrderId venueOrderId, PositionId? venuePositionId,
        TradeId tradeId, OrderSide orderSide, OrderType orderType, Quantity lastQty, Price lastPx, Currency quoteCurrency, Money commission, LiquiditySide liquiditySide, UnixNanos eventTime, bool reconciliation = false) =>
        GenerateOrderFilled(strategyId, marketKey, clientOrderId, venueOrderId, venuePositionId, tradeId, orderSide, orderType, lastQty, lastPx, quoteCurrency, commission, liquiditySide, eventTime, reconciliation, null);

    protected void GenerateOrderFilled(StrategyId strategyId, MarketKey marketKey, ClientOrderId clientOrderId, VenueOrderId venueOrderId, PositionId? venuePositionId,
        TradeId tradeId, OrderSide orderSide, OrderType orderType, Quantity lastQty, Price lastPx, Currency quoteCurrency, Money commission, LiquiditySide liquiditySide, UnixNanos eventTime, bool reconciliation, decimal? fillReferencePrice)
    {
        Sink.OnOrderEvent(new OrderFilled(ModuleHostId, strategyId, marketKey, clientOrderId, venueOrderId, AccountId, tradeId, venuePositionId, orderSide, orderType, lastQty, lastPx, quoteCurrency, commission, liquiditySide, Guid.NewGuid(), eventTime, Clock.Timestamp, reconciliation)
        {
            FillReferencePrice = fillReferencePrice,
        });

        // The fill is reported before the children go out, so whoever is listening sees the entry on before it sees
        // the exits that protect it.
        if (!CoordinatedFills)
        {
            // Accumulate the parent's filled quantity trade by trade, so a fill reported twice (reconnect,
            // reconciliation) does not grow the exits twice.
            if (_heldChildren.TryGetValue(clientOrderId, out SubmitOrderList? held))
            {
                HeldSizing sizing = SizingFor(clientOrderId, held);
                lock (sizing.Gate)
                {
                    if (sizing.SeenTrades.Add(tradeId))
                    {
                        sizing.FilledQuantity += lastQty.Value;
                    }
                }
            }

            ReleaseHeldChildren(clientOrderId, eventTime, venuePositionId);
        }
    }

    protected void GenerateAccountState(
        IReadOnlyList<AccountBalance> balances,
        IReadOnlyList<MarginBalance> margins,
        bool reported,
        UnixNanos eventTime,
        IReadOnlyDictionary<string, string>? info = null,
        IReadOnlyDictionary<MarketKey, decimal>? leverages = null,
        decimal? defaultLeverage = null) =>
        Sink.OnAccountState(new AccountState(
            AccountId, AccountType, BaseCurrency, reported, balances, margins, info ?? new Dictionary<string, string>(StringComparer.Ordinal),
            Guid.NewGuid(), eventTime, Clock.Timestamp, leverages, defaultLeverage));

    protected void NotifyConnected()
    {
        IsConnected = true;
        Sink.OnConnected(ClientId);
    }

    protected void NotifyDisconnected(string reason)
    {
        IsConnected = false;
        Sink.OnDisconnected(ClientId, reason);
    }
}
