using Bytex.Core.Caching;
using Bytex.Core.Messaging;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Portfolios;
using Bytex.Core.Timing;
using Microsoft.Extensions.Logging;

namespace Bytex.Core.Trading;

public record OrderScheduleConfig : RuntimeModuleConfig
{
    public OrderScheduleId? OrderScheduleId { get; init; }
}

/// <summary>
/// A strategy that cannot do what it was written to do unless certain execution algorithms are running - a strategy
/// document whose order nodes ask to be worked in slices, for one: the order it sends names an algorithm, and an order
/// naming an algorithm nobody registered is denied.
/// <para>
/// The moduleHost registers what is asked for when the strategy is added, and a host's own algorithm under the same id
/// wins whichever order the two were added in: what the strategy asked for is the id, not this instance of it.
/// </para>
/// </summary>
public interface INeedsOrderSchedules
{
    /// <summary>
    /// The algorithms this strategy's orders name, built ready to register. Called once, when the strategy is added
    /// to a moduleHost.
    /// </summary>
    IEnumerable<OrderSchedule> RequiredOrderSchedules();
}

/// <summary>
/// Receives parent orders routed by execution algorithm id and works them by spawning child orders.
/// </summary>
public abstract class OrderSchedule : RuntimeModule
{
    private readonly Dictionary<ClientOrderId, (int Count, bool Compact)> _spawnCounts = new();
    private readonly Dictionary<ClientOrderId, ClientId> _clients = new();

    internal override void ResetOwnedState()
    {
        base.ResetOwnedState();
        _spawnCounts.Clear();
        _clients.Clear();
    }

    private void Dispatch(Order order, ClientId? clientId)
    {
        if (clientId is { } client)
        {
            _clients[order.ClientOrderId] = client;
        }

        // A host-owned schedule can outlive the submitting strategy. Capture
        // its ID format once, before the first or any deferred slice is sent.
        _spawnCounts.TryAdd(order.ClientOrderId, (0, StrategySettings?.Invoke(order.StrategyId)?.UseHyphensInClientOrderIds == false));
        OnOrder(order);
    }

    private ClientId? ClientFor(Order order) =>
        _clients.TryGetValue(order.ExecSpawnId ?? order.ClientOrderId, out ClientId id) ? id : null;

    protected OrderSchedule(OrderScheduleConfig? config = null)
        : base(config ?? new OrderScheduleConfig())
    {
        Config = (OrderScheduleConfig)base.Config;
        OrderScheduleId = Config.OrderScheduleId ?? new OrderScheduleId(GetType().Name);
        RuntimeModuleId = new RuntimeModuleId(OrderScheduleId.Value);
        Id = new ComponentId(OrderScheduleId.Value);
    }

    public new OrderScheduleConfig Config { get; }

    public OrderScheduleId OrderScheduleId { get; }

    /// <summary>Called when a parent order carrying this algorithm's id is submitted.</summary>
    protected abstract void OnOrder(Order order);

    protected virtual void OnOrderEvent(OrderEvent e)
    {
    }

    public void HandleCommand(object message)
    {
        if (message is SubmitOrder submit)
        {
            Work(submit.Order, submit.ClientId);
        }
        else if (message is SubmitOrderList list)
        {
            foreach (Order order in list.OrderList.Orders)
            {
                Work(order, list.ClientId);
            }
        }
    }

    private void Work(Order order, ClientId? clientId)
    {
        Guarded(() => Dispatch(order, clientId));

        // A schedule that is stopped or faulted sends nothing. An instruction with no slice out is withdrawn rather than left looking alive.
        if (!IsRunning && Cache.Order(order.ClientOrderId) is { IsClosed: false } instruction && Cache.OrdersForExecSpawn(order.ClientOrderId).Count == 0)
        {
            Log.LogError("{Algorithm} is {State} and cannot work {ClientOrderId}", OrderScheduleId, State, order.ClientOrderId);

            // Cancelling one of a linked pair would take its sibling with it, and a stop must not fall to a broken schedule.
            if (instruction.Contingency is not (ContingencyType.Oco or ContingencyType.Ouo))
            {
                CancelOrder(instruction, clientId);
            }
        }
    }

    public void HandleOrderEvent(OrderEvent e) => Guarded(() =>
    {
        OnOrderEvent(e);
        OnEvent(e);
    });

    internal Func<StrategyId, StrategyConfig?>? StrategySettings { get; set; }

    private ClientOrderId SpawnId(Order primary)
    {
        var (previous, compact) = _spawnCounts.GetValueOrDefault(primary.ClientOrderId);
        string separator = compact ? "" : "-";
        ClientOrderId next;
        do
        {
            previous = checked(previous + 1);
            next = new ClientOrderId($"{primary.ClientOrderId}{separator}E{previous}");
        }
        while (Cache.OrderExists(next));

        _spawnCounts[primary.ClientOrderId] = (previous, compact);
        return next;
    }

    private OrderParams SpawnParams(Order primary, Quantity quantity, TimeInForce tif, bool reduceOnly, IReadOnlyList<string>? tags) => new()
    {
        ModuleHostId = primary.ModuleHostId,
        StrategyId = primary.StrategyId,
        MarketKey = primary.MarketKey,
        ClientOrderId = SpawnId(primary),
        Side = primary.Side,
        Quantity = quantity,
        TimeInForce = tif,
        ReduceOnly = reduceOnly,
        QuoteQuantity = primary.IsQuoteQuantity,
        OrderScheduleId = OrderScheduleId,
        ExecSpawnId = primary.ClientOrderId,
        Tags = tags ?? primary.Tags,
        InitId = Guid.NewGuid(),
        CreatedTime = Clock.Timestamp,
    };

    protected MarketOrder SpawnMarket(Order primary, Quantity quantity, TimeInForce timeInForce = TimeInForce.Gtc, bool reduceOnly = false, IReadOnlyList<string>? tags = null)
    {
        ArgumentNullException.ThrowIfNull(primary);
        return MarketOrder.Create(SpawnParams(primary, quantity, timeInForce, reduceOnly, tags));
    }

    protected LimitOrder SpawnLimit(Order primary, Quantity quantity, Price price, TimeInForce timeInForce = TimeInForce.Gtc, UnixNanos? expireTime = null, bool postOnly = false, bool reduceOnly = false, IReadOnlyList<string>? tags = null)
    {
        ArgumentNullException.ThrowIfNull(primary);
        return LimitOrder.Create(SpawnParams(primary, quantity, timeInForce, reduceOnly, tags) with { PostOnly = postOnly }, price, expireTime);
    }

    protected MarketToLimitOrder SpawnMarketToLimit(Order primary, Quantity quantity, TimeInForce timeInForce = TimeInForce.Gtc, UnixNanos? expireTime = null, bool reduceOnly = false, IReadOnlyList<string>? tags = null)
    {
        ArgumentNullException.ThrowIfNull(primary);
        return MarketToLimitOrder.Create(SpawnParams(primary, quantity, timeInForce, reduceOnly, tags), expireTime);
    }

    protected void SubmitOrder(Order order, PositionId? positionId = null, ClientId? clientId = null)
    {
        ArgumentNullException.ThrowIfNull(order);
        if (!Cache.OrderExists(order.ClientOrderId))
        {
            ((Cache)Cache).AddOrder(order, positionId);
        }

        MessageBus.Send(Endpoints.OrderPolicyExecute, new SubmitOrder(order.ModuleHostId, order.StrategyId, order, positionId, null, clientId ?? ClientFor(order), Guid.NewGuid(), Clock.Timestamp));
    }

    protected void ModifyOrder(Order order, Quantity? quantity = null, Price? price = null, Price? triggerPrice = null, ClientId? clientId = null)
    {
        ArgumentNullException.ThrowIfNull(order);
        MessageBus.Send(Endpoints.OrderPolicyExecute, new ModifyOrder(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId, order.VenueOrderId, quantity, price, triggerPrice, clientId ?? ClientFor(order), Guid.NewGuid(), Clock.Timestamp));
    }

    protected void CancelOrder(Order order, ClientId? clientId = null)
    {
        ArgumentNullException.ThrowIfNull(order);
        MessageBus.Send(Endpoints.OrderPolicyExecute, new CancelOrder(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId, order.VenueOrderId, clientId ?? ClientFor(order), Guid.NewGuid(), Clock.Timestamp));
    }

    public override void Register(ModuleHostId moduleHostId, IClock clock, ICache cache, IMessageBus bus, IPortfolio portfolio, ILoggerFactory loggerFactory, Action<Action>? post = null)
    {
        base.Register(moduleHostId, clock, cache, bus, portfolio, loggerFactory, post);
        SubscribeTopic(Topics.AllOrderEvents, m =>
        {
            if (m is OrderEvent e && cache.Order(e.ClientOrderId) is { OrderScheduleId: { } alg } && alg == OrderScheduleId)
            {
                HandleOrderEvent(e);
            }
        });
    }
}
