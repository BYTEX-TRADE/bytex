using Bytex.Core.Caching;
using Bytex.Core.Messaging;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Portfolios;
using Bytex.Core.Timing;
using Microsoft.Extensions.Logging;

namespace Bytex.Core.Trading;

public record StrategyConfig : RuntimeModuleConfig
{
    public StrategyId? StrategyId { get; init; }

    /// <summary>Tag segment used in generated order identifiers; defaults to the strategy id tag.</summary>
    public string? OrderIdTag { get; init; }

    public OmsType OmsType { get; init; } = OmsType.Unspecified;

    /// <summary>Instruments whose external (venue-originated) orders this strategy owns.</summary>
    public IReadOnlyList<MarketKey> ExternalOrderClaims { get; init; } = [];

    /// <summary>Cancel linked OCO/OUO orders locally when one fills, for venues without native support.</summary>
    public bool ManageContingentOrders { get; init; }

    /// <summary>Expire GTD orders locally using clock timers.</summary>
    public bool ManageGtdExpiry { get; init; }

    public bool UseHyphensInClientOrderIds { get; init; } = true;
}

/// <summary>
/// An runtimeModule that can trade: submits and manages orders and reacts to execution and position events.
/// </summary>
public abstract class Strategy : RuntimeModule
{
    private readonly Dictionary<ClientOrderId, string> _gtdTimers = new();
    private readonly Dictionary<ClientOrderId, Quantity> _pendingRemainders = new();
    private readonly HashSet<ClientOrderId> _ocoCancellations = new();
    private OrderFactory? _orderFactory;

    protected Strategy(StrategyConfig? config = null)
        : base(config ?? new StrategyConfig())
    {
        Config = (StrategyConfig)base.Config;
        StrategyId = Config.StrategyId ?? new StrategyId(DefaultId(GetType(), null));
        RuntimeModuleId = new RuntimeModuleId(StrategyId.Value);
        Id = new Model.Identifiers.ComponentId(StrategyId.Value);
        OmsType = Config.OmsType;
        if (Config.ManageGtdExpiry)
        {
            StateChanged += _ =>
            {
                if (IsRunning)
                {
                    RestoreGtdTimers();
                }
            };
        }
    }

    public new StrategyConfig Config { get; }

    public StrategyId StrategyId { get; }

    public OmsType OmsType { get; }

    public IReadOnlyList<MarketKey> ExternalOrderClaims => Config.ExternalOrderClaims;

    protected OrderFactory OrderFactory => _orderFactory ?? throw new InvalidOperationException($"Strategy {StrategyId} has not been registered with a moduleHost.");

    public override void Register(ModuleHostId moduleHostId, IClock clock, ICache cache, IMessageBus bus, IPortfolio portfolio, ILoggerFactory loggerFactory, Action<Action>? post = null)
    {
        base.Register(moduleHostId, clock, cache, bus, portfolio, loggerFactory, post);
        // The tag shapes the client order ids the venue sees; the orders stay this strategy's, so its own events reach it.
        StrategyId idForOrders = Config.OrderIdTag is { } tag ? new StrategyId($"{StrategyId.Value.Split('-')[0]}-{tag}") : StrategyId;
        _orderFactory = new OrderFactory(moduleHostId, StrategyId, clock, useHyphens: Config.UseHyphensInClientOrderIds, idOwner: idForOrders) { OwnershipCache = cache };

        // Seed identifier counters from cached orders so ids never repeat after a restart.
        int count = cache.Orders(strategyId: StrategyId).Count;
        _orderFactory.SetOrderIdCount(count);
        _orderFactory.SetListIdCount(cache.OrderLists(strategyId: StrategyId).Count);

        SubscribeTopic(Topics.OrderEvents(StrategyId), m => HandleOrderEvent((OrderEvent)m));
        SubscribeTopic(Topics.PositionEvents(StrategyId), m => HandlePositionEvent((PositionEvent)m));
    }

    protected override void OnReset()
    {
        base.OnReset();
        ResetIdSequence();
    }

    /// <summary>
    /// Starts the client order id sequence over, so a re-run of the same backtest numbers its orders exactly as the first
    /// run did. The moduleHost calls this as well as the strategy's own reset, because a strategy that overrides OnReset and
    /// forgets to call the base would otherwise lose the determinism the engine promises.
    /// </summary>
    internal void ResetIdSequence() => _orderFactory?.Reset();

    // ----- Event handlers -----

    protected virtual void OnOrderInitialized(OrderInitialized e)
    {
    }

    protected virtual void OnOrderDenied(OrderDenied e)
    {
    }

    protected virtual void OnOrderEmulated(OrderEmulated e)
    {
    }

    protected virtual void OnOrderReleased(OrderReleased e)
    {
    }

    protected virtual void OnOrderSubmitted(OrderSubmitted e)
    {
    }

    protected virtual void OnOrderRejected(OrderRejected e)
    {
    }

    protected virtual void OnOrderAccepted(OrderAccepted e)
    {
    }

    protected virtual void OnOrderCanceled(OrderCanceled e)
    {
    }

    protected virtual void OnOrderExpired(OrderExpired e)
    {
    }

    protected virtual void OnOrderTriggered(OrderTriggered e)
    {
    }

    protected virtual void OnOrderPendingUpdate(OrderPendingUpdate e)
    {
    }

    protected virtual void OnOrderPendingCancel(OrderPendingCancel e)
    {
    }

    protected virtual void OnOrderModifyRejected(OrderModifyRejected e)
    {
    }

    protected virtual void OnOrderCancelRejected(OrderCancelRejected e)
    {
    }

    protected virtual void OnOrderUpdated(OrderUpdated e)
    {
    }

    protected virtual void OnOrderFilled(OrderFilled e)
    {
    }

    protected virtual void OnOrderEvent(OrderEvent e)
    {
    }

    protected virtual void OnPositionOpened(PositionOpened e)
    {
    }

    protected virtual void OnPositionChanged(PositionChanged e)
    {
    }

    protected virtual void OnPositionClosed(PositionClosed e)
    {
    }

    protected virtual void OnPositionEvent(PositionEvent e)
    {
    }

    public void HandleOrderEvent(OrderEvent e)
    {
        if (Config.LogEvents)
        {
            Log.LogDebug("{Strategy} received {Event}", StrategyId, e.GetType().Name);
        }

        if (e is OrderCanceled or OrderExpired or OrderRejected or OrderDenied
            || (e is OrderFilled && Cache.Order(e.ClientOrderId) is not { IsOpen: true }))
        {
            CancelGtdTimer(e.ClientOrderId);
        }

        if (Config.ManageContingentOrders && e is OrderFilled or OrderCanceled or OrderExpired or OrderRejected or OrderDenied
            or OrderUpdated or OrderModifyRejected or OrderCancelRejected)
        {
            ManageContingencies(e);
        }

        Guarded(() =>
        {
            switch (e)
            {
                case OrderInitialized x:
                    OnOrderInitialized(x);
                    break;
                case OrderDenied x:
                    OnOrderDenied(x);
                    break;
                case OrderEmulated x:
                    OnOrderEmulated(x);
                    break;
                case OrderReleased x:
                    OnOrderReleased(x);
                    break;
                case OrderSubmitted x:
                    OnOrderSubmitted(x);
                    break;
                case OrderRejected x:
                    OnOrderRejected(x);
                    break;
                case OrderAccepted x:
                    OnOrderAccepted(x);
                    break;
                case OrderCanceled x:
                    OnOrderCanceled(x);
                    break;
                case OrderExpired x:
                    OnOrderExpired(x);
                    break;
                case OrderTriggered x:
                    OnOrderTriggered(x);
                    break;
                case OrderPendingUpdate x:
                    OnOrderPendingUpdate(x);
                    break;
                case OrderPendingCancel x:
                    OnOrderPendingCancel(x);
                    break;
                case OrderModifyRejected x:
                    OnOrderModifyRejected(x);
                    break;
                case OrderCancelRejected x:
                    OnOrderCancelRejected(x);
                    break;
                case OrderUpdated x:
                    OnOrderUpdated(x);
                    break;
                case OrderFilled x:
                    OnOrderFilled(x);
                    break;
            }

            OnOrderEvent(e);
            OnEvent(e);
        });
    }

    public void HandlePositionEvent(PositionEvent e) => Guarded(() =>
    {
        switch (e)
        {
            case PositionOpened x:
                OnPositionOpened(x);
                break;
            case PositionChanged x:
                OnPositionChanged(x);
                break;
            case PositionClosed x:
                OnPositionClosed(x);
                break;
        }

        OnPositionEvent(e);
        OnEvent(e);
    });

    // ----- Trading commands -----

    private void SendTradingCommand(TradingCommand command)
    {
        if (Config.LogCommands)
        {
            Log.LogDebug("{Strategy} sending {Command}", StrategyId, command.GetType().Name);
        }

        MessageBus.Send(Endpoints.OrderPolicyExecute, command);
    }

    protected void SubmitOrder(Order order, PositionId? positionId = null, ClientId? clientId = null)
    {
        ArgumentNullException.ThrowIfNull(order);
        if (order.StrategyId != StrategyId && order.StrategyId.Value != OrderFactory.StrategyId.Value)
        {
            throw new ArgumentException($"Order {order.ClientOrderId} belongs to {order.StrategyId}, not {StrategyId}.", nameof(order));
        }

        if (Cache.Order(order.ClientOrderId) is { } existing)
        {
            if (!ReferenceEquals(existing, order))
            {
                // Two orders cannot share a client order id: every event is routed by that id, so submitting the
                // second would land its rejection on the first and leave the venue holding an order its owner
                // believes is dead. Refuse it here, where nothing has been sent yet.
                Log.LogWarning("SubmitOrder ignored: client order id {ClientOrderId} already belongs to another order", order.ClientOrderId);
                return;
            }
        }
        else
        {
            ((Cache)Cache).AddOrder(order, positionId);
        }

        HandleOrderEvent(order.InitEvent);
        ScheduleGtdExpiry(order);
        SendTradingCommand(new SubmitOrder(ModuleHostId, StrategyId, order, positionId, order.OrderScheduleId, clientId, Guid.NewGuid(), Clock.Timestamp));
    }

    protected void SubmitOrderList(OrderList list, PositionId? positionId = null, ClientId? clientId = null)
    {
        ArgumentNullException.ThrowIfNull(list);
        if (list.Orders.Any(o => o.ModuleHostId != ModuleHostId ||
            (o.StrategyId != StrategyId && o.StrategyId.Value != OrderFactory.StrategyId.Value)))
        {
            throw new ArgumentException("All orders in a list must belong to this strategy.", nameof(list));
        }

        HashSet<ClientOrderId> seen = new();
        HashSet<ClientOrderId> duplicated = new();
        foreach (Order order in list.Orders)
        {
            // Legs of one list are not in the cache yet, so the cache check below cannot see two legs sharing an
            // id. Across instruments nothing downstream would catch it either - duplicate detection is per
            // instrument - and the second leg's events and reservation would land on the first.
            if (!seen.Add(order.ClientOrderId))
            {
                duplicated.Add(order.ClientOrderId);
            }
            else if (Cache.Order(order.ClientOrderId) is { } existing && !ReferenceEquals(existing, order))
            {
                duplicated.Add(order.ClientOrderId);
            }
        }

        if (duplicated.Count > 0)
        {
            // The whole list is refused, but silently dropping the clean legs leaves the strategy believing
            // they may still go out. Deny every leg whose id is uniquely its own; a leg sharing an id gets
            // no event, because that event would land on the order that already owns the id.
            Log.LogWarning(
                "SubmitOrderList refused: client order id(s) {ClientOrderIds} already in use",
                string.Join(", ", duplicated.Select(id => id.Value)));
            List<OrderDenied> denials = new();
            foreach (Order order in list.Orders)
            {
                if (duplicated.Contains(order.ClientOrderId) || Cache.OrderExists(order.ClientOrderId))
                {
                    continue;
                }

                ((Cache)Cache).AddOrder(order, positionId);
                HandleOrderEvent(order.InitEvent);
                OrderDenied denied = new(
                    ModuleHostId, StrategyId, order.MarketKey, order.ClientOrderId,
                    "Order list refused: another leg's client order id is already in use",
                    Guid.NewGuid(), Clock.Timestamp, Clock.Timestamp);
                order.Apply(denied);
                denials.Add(denied);
            }

            // Deliver after every clean leg is closed, so contingency handling cannot try to cancel a
            // sibling that was never sent.
            foreach (OrderDenied denied in denials)
            {
                HandleOrderEvent(denied);
            }

            return;
        }

        foreach (Order order in list.Orders)
        {
            if (!Cache.OrderExists(order.ClientOrderId))
            {
                ((Cache)Cache).AddOrder(order, positionId);
            }

            HandleOrderEvent(order.InitEvent);
            ScheduleGtdExpiry(order);
        }

        ((Cache)Cache).AddOrderList(list);
        SendTradingCommand(new SubmitOrderList(ModuleHostId, StrategyId, list, positionId, list.First.OrderScheduleId, clientId, Guid.NewGuid(), Clock.Timestamp));
    }

    protected void ModifyOrder(Order order, Quantity? quantity = null, Price? price = null, Price? triggerPrice = null, ClientId? clientId = null)
    {
        ArgumentNullException.ThrowIfNull(order);
        if (quantity is null && price is null && triggerPrice is null)
        {
            Log.LogWarning("ModifyOrder for {ClientOrderId} ignored: nothing to change", order.ClientOrderId);
            return;
        }

        if (order.IsClosed || order.IsPending)
        {
            Log.LogWarning("Cannot modify {ClientOrderId}: state {Status}", order.ClientOrderId, order.Status);
            return;
        }

        SendTradingCommand(new ModifyOrder(ModuleHostId, StrategyId, order.MarketKey, order.ClientOrderId, order.VenueOrderId, quantity, price, triggerPrice, clientId, Guid.NewGuid(), Clock.Timestamp));
    }

    protected void CancelOrder(Order order, ClientId? clientId = null)
    {
        ArgumentNullException.ThrowIfNull(order);
        if (order.IsClosed || order.Status == OrderStatus.PendingCancel)
        {
            Log.LogWarning("Cannot cancel {ClientOrderId}: state {Status}", order.ClientOrderId, order.Status);
            return;
        }

        SendTradingCommand(new CancelOrder(ModuleHostId, StrategyId, order.MarketKey, order.ClientOrderId, order.VenueOrderId, clientId, Guid.NewGuid(), Clock.Timestamp));
    }

    protected void CancelOrders(IReadOnlyList<Order> orders, ClientId? clientId = null)
    {
        ArgumentNullException.ThrowIfNull(orders);
        if (orders.Count == 0)
        {
            return;
        }

        List<CancelOrder> cancels = new();
        foreach (Order order in orders)
        {
            if (order.IsClosed || order.Status == OrderStatus.PendingCancel)
            {
                continue;
            }

            cancels.Add(new CancelOrder(ModuleHostId, StrategyId, order.MarketKey, order.ClientOrderId, order.VenueOrderId, clientId, Guid.NewGuid(), Clock.Timestamp));
        }

        foreach (var group in cancels.GroupBy(c => c.MarketKey))
        {
            SendTradingCommand(new BatchCancelOrders(ModuleHostId, StrategyId, group.Key, group.ToList(), clientId, Guid.NewGuid(), Clock.Timestamp));
        }
    }

    protected void CancelAllOrders(MarketKey marketKey, OrderSide? side = null, ClientId? clientId = null)
    {
        IReadOnlyList<Order> open = Cache.OrdersOpen(marketKey: marketKey, strategyId: StrategyId, side: side);
        IReadOnlyList<Order> local = Cache.Orders(marketKey: marketKey, strategyId: StrategyId, side: side).Where(o => o.IsActiveLocal || o.IsInflight).ToList();
        if (open.Count == 0 && local.Count == 0)
        {
            return;
        }

        SendTradingCommand(new CancelAllOrders(ModuleHostId, StrategyId, marketKey, side, clientId, Guid.NewGuid(), Clock.Timestamp));
    }

    protected void CancelAllOrdersAllInstruments(ClientId? clientId = null)
    {
        foreach (MarketKey marketKey in Cache.Orders(strategyId: StrategyId).Where(o => !o.IsClosed).Select(o => o.MarketKey).Distinct().ToList())
        {
            CancelAllOrders(marketKey, null, clientId);
        }
    }

    protected void ClosePosition(Position position, ClientId? clientId = null, IReadOnlyList<string>? tags = null, bool reduceOnly = true, TimeInForce timeInForce = TimeInForce.Gtc)
    {
        ArgumentNullException.ThrowIfNull(position);
        if (position.IsClosed)
        {
            Log.LogWarning("Cannot close {PositionId}: already closed", position.Id);
            return;
        }

        MarketOrder order = OrderFactory.Market(position.MarketKey, position.Side.ClosingSide(), position.Quantity, timeInForce, reduceOnly, tags: tags ?? ["CLOSE"]);
        SubmitOrder(order, position.Id, clientId);
    }

    protected void CloseAllPositions(MarketKey marketKey, PositionSide? side = null, ClientId? clientId = null, IReadOnlyList<string>? tags = null, bool reduceOnly = true)
    {
        foreach (Position position in Cache.PositionsOpen(marketKey: marketKey, strategyId: StrategyId, side: side))
        {
            ClosePosition(position, clientId, tags, reduceOnly);
        }
    }

    protected void CloseAllPositionsAllInstruments(ClientId? clientId = null, bool reduceOnly = true)
    {
        foreach (Position position in Cache.PositionsOpen(strategyId: StrategyId))
        {
            ClosePosition(position, clientId, null, reduceOnly);
        }
    }

    protected void QueryOrder(Order order, ClientId? clientId = null)
    {
        ArgumentNullException.ThrowIfNull(order);
        SendTradingCommand(new QueryOrder(ModuleHostId, StrategyId, order.MarketKey, order.ClientOrderId, order.VenueOrderId, clientId, Guid.NewGuid(), Clock.Timestamp));
    }

    // ----- GTD expiry management -----

    internal override void ResetOwnedState()
    {
        base.ResetOwnedState();
        foreach (string timer in _gtdTimers.Values)
        {
            CancelTimer(timer);
        }

        _gtdTimers.Clear();
        _pendingRemainders.Clear();
        _ocoCancellations.Clear();
    }

    private void RestoreGtdTimers()
    {
        // Only restore alerts still owned by this strategy. Explicitly abandoned orders stay unmanaged.
        foreach (ClientOrderId id in _gtdTimers.Keys.ToArray())
        {
            CancelGtdTimer(id);
            if (Cache.Order(id) is not { IsClosed: false, ExpireTime: { } due } order)
            {
                continue;
            }

            if (due <= Clock.Timestamp)
            {
                CancelOrder(order);
            }
            else
            {
                ScheduleGtdExpiry(order);
            }
        }
    }

    private void ScheduleGtdExpiry(Order order)
    {
        if (!Config.ManageGtdExpiry || order.TimeInForce != TimeInForce.Gtd || order.ExpireTime is not { } expireTime)
        {
            return;
        }

        string name = $"gtd:{order.ClientOrderId}";
        _gtdTimers[order.ClientOrderId] = name;
        SetTimeAlert(name, expireTime, _ =>
        {
            _gtdTimers.Remove(order.ClientOrderId);
            Order? current = Cache.Order(order.ClientOrderId);
            if (current is { IsClosed: false })
            {
                CancelOrder(current);
            }
        });
    }

    private void CancelGtdTimer(ClientOrderId clientOrderId)
    {
        if (_gtdTimers.Remove(clientOrderId, out string? name))
        {
            CancelTimer(name);
        }
    }

    protected void CancelGtdExpiry(Order order)
    {
        ArgumentNullException.ThrowIfNull(order);
        CancelGtdTimer(order.ClientOrderId);
    }

    // ----- Contingency management -----

    private void ManageContingencies(OrderEvent e)
    {
        Order? order = Cache.Order(e.ClientOrderId);
        if (order is null || order.Contingency == ContingencyType.None)
        {
            return;
        }

        if (e is OrderCancelRejected)
        {
            _ocoCancellations.Remove(order.ClientOrderId);
            return;
        }

        if (order.IsClosed)
        {
            _pendingRemainders.Remove(order.ClientOrderId);
            if (_ocoCancellations.Remove(order.ClientOrderId) && e is OrderCanceled)
            {
                return;
            }
        }

        if (e is OrderUpdated or OrderModifyRejected)
        {
            if (order.IsOpen && !order.IsPending && _pendingRemainders.Remove(order.ClientOrderId, out Quantity target) &&
                order.LeavesQuantity > target)
            {
                ModifyOrder(order, order.FilledQuantity + target);
            }

            return;
        }

        switch (order.Contingency)
        {
            case ContingencyType.Oco:
                if (e is OrderFilled || order.IsClosed)
                {
                    foreach (ClientOrderId linkedId in order.LinkedOrderIds)
                    {
                        Order? linked = Cache.Order(linkedId);
                        if (linked is { IsClosed: false })
                        {
                            if (e is OrderFilled)
                            {
                                _ocoCancellations.Add(linkedId);
                            }

                            CancelOrder(linked);
                        }
                    }
                }

                break;

            case ContingencyType.Ouo:
                if (e is OrderFilled fill)
                {
                    foreach (ClientOrderId linkedId in order.LinkedOrderIds)
                    {
                        Order? linked = Cache.Order(linkedId);
                        if (linked is null || linked.IsClosed)
                        {
                            continue;
                        }

                        if (order.IsClosed)
                        {
                            CancelOrder(linked);
                        }
                        else if (linked.LeavesQuantity.Value > order.LeavesQuantity.Value)
                        {
                            if (linked.Status == OrderStatus.PendingUpdate)
                            {
                                _pendingRemainders[linkedId] = order.LeavesQuantity;
                            }
                            else
                            {
                                ModifyOrder(linked, linked.FilledQuantity + order.LeavesQuantity);
                            }
                        }
                    }
                }
                else if (order.IsClosed)
                {
                    foreach (ClientOrderId linkedId in order.LinkedOrderIds)
                    {
                        Order? linked = Cache.Order(linkedId);
                        if (linked is { IsClosed: false })
                        {
                            CancelOrder(linked);
                        }
                    }
                }

                break;

            case ContingencyType.Oto:
                // A canceled remainder does not undo the position opened by the earlier fills.
                if (order.FilledQuantity.Value == 0m && e is OrderCanceled or OrderExpired or OrderRejected or OrderDenied)
                {
                    foreach (ClientOrderId linkedId in order.LinkedOrderIds)
                    {
                        Order? linked = Cache.Order(linkedId);
                        if (linked is { IsClosed: false })
                        {
                            CancelOrder(linked);
                        }
                    }
                }

                break;
        }
    }

    public override string ToString() => $"{GetType().Name}({StrategyId}, {State})";
}

/// <summary>
/// A strategy with a typed configuration.
/// </summary>
public abstract class Strategy<TConfig> : Strategy where TConfig : StrategyConfig
{
    protected Strategy(TConfig config)
        : base(config)
    {
        Config = config;
    }

    public new TConfig Config { get; }
}
