using System.Globalization;
using Bytex.Core.Caching;
using Bytex.Core.Model;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Timing;

namespace Bytex.Core.Trading;

/// <summary>
/// Generates unique client order identifiers: O-{yyyyMMdd}-{HHmmss}-{moduleHost_tag}-{strategy_tag}-{count}.
/// </summary>
public sealed class ClientOrderIdGenerator
{
    private readonly ModuleHostId _moduleHostId;
    private readonly StrategyId _strategyId;
    private readonly IClock _clock;
    private readonly bool _useHyphens;
    private int _count;

    public ClientOrderIdGenerator(ModuleHostId moduleHostId, StrategyId strategyId, IClock clock, int initialCount = 0, bool useHyphens = true)
    {
        ArgumentNullException.ThrowIfNull(clock);
        _moduleHostId = moduleHostId;
        _strategyId = strategyId;
        _clock = clock;
        ArgumentOutOfRangeException.ThrowIfNegative(initialCount);
        _count = initialCount;
        _useHyphens = useHyphens;
    }

    public int Count => _count;

    public void SetCount(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        _count = count;
    }

    public void Reset() => _count = 0;

    public ClientOrderId Generate()
    {
        _count++;
        string stamp = _clock.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        string value = $"O-{stamp}-{_moduleHostId.Tag}-{_strategyId.Tag}-{_count}";
        return new ClientOrderId(_useHyphens ? value : value.Replace("-", string.Empty, StringComparison.Ordinal));
    }
}

public sealed class OrderListIdGenerator
{
    private readonly ModuleHostId _moduleHostId;
    private readonly StrategyId _strategyId;
    private readonly IClock _clock;
    private int _count;

    public OrderListIdGenerator(ModuleHostId moduleHostId, StrategyId strategyId, IClock clock, int initialCount = 0)
    {
        ArgumentNullException.ThrowIfNull(clock);
        _moduleHostId = moduleHostId;
        _strategyId = strategyId;
        _clock = clock;
        ArgumentOutOfRangeException.ThrowIfNegative(initialCount);
        _count = initialCount;
    }

    public int Count => _count;

    public void SetCount(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        _count = count;
    }

    public void Reset() => _count = 0;

    public OrderListId Generate()
    {
        _count++;
        string stamp = _clock.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        return new OrderListId($"OL-{stamp}-{_moduleHostId.Tag}-{_strategyId.Tag}-{_count}");
    }
}

/// <summary>
/// Builds orders with generated identifiers for one strategy.
/// </summary>
public sealed class OrderFactory
{
    internal ICache? OwnershipCache { get; set; }
    private readonly string _tag;
    private readonly ClientOrderIdGenerator _orderIds;
    private readonly OrderListIdGenerator _listIds;
    private readonly IClock _clock;

    /// <summary>
    /// <paramref name="idOwner"/> is the identity the generated ids read as, when it differs from the strategy the orders
    /// belong to (an order id tag). The orders themselves always belong to <paramref name="strategyId"/>, which is what
    /// they are routed and looked up by.
    /// </summary>
    public OrderFactory(ModuleHostId moduleHostId, StrategyId strategyId, IClock clock, int initialOrderCount = 0, int initialListCount = 0, bool useHyphens = true, StrategyId? idOwner = null)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ModuleHostId = moduleHostId;
        StrategyId = strategyId;
        _clock = clock;
        StrategyId forIds = idOwner ?? strategyId;
        _tag = forIds.Tag;
        _orderIds = new ClientOrderIdGenerator(moduleHostId, forIds, clock, initialOrderCount, useHyphens);
        _listIds = new OrderListIdGenerator(moduleHostId, forIds, clock, initialListCount);
    }

    public ModuleHostId ModuleHostId { get; }

    public StrategyId StrategyId { get; }

    public int OrderIdCount => _orderIds.Count;

    public int ListIdCount => _listIds.Count;

    public void SetOrderIdCount(int count) => _orderIds.SetCount(count);

    public void SetListIdCount(int count) => _listIds.SetCount(count);

    public void Reset()
    {
        _orderIds.Reset();
        _listIds.Reset();
    }

    public ClientOrderId GenerateClientOrderId()
    {
        ClientOrderId candidate;
        do
        {
            if (OwnershipCache is Cache cache)
            {
                _orderIds.SetCount(cache.ReserveOrderSequence(ModuleHostId.Tag, _tag, false, _orderIds.Count));
            }

            candidate = _orderIds.Generate();
        }
        while (OwnershipCache?.OrderExists(candidate) == true);
        return candidate;
    }

    public OrderListId GenerateOrderListId()
    {
        OrderListId candidate;
        do
        {
            if (OwnershipCache is Cache cache)
            {
                _listIds.SetCount(cache.ReserveOrderSequence(ModuleHostId.Tag, _tag, true, _listIds.Count));
            }

            candidate = _listIds.Generate();
        }
        while (OwnershipCache?.OrderList(candidate) is not null);
        return candidate;
    }

    private OrderParams Params(MarketKey marketKey, OrderSide side, Quantity quantity, TimeInForce tif, bool postOnly, bool reduceOnly, bool quoteQuantity,
        TriggerType emulationTrigger, MarketKey? triggerMarketKey, ContingencyType contingency, OrderListId? listId, IReadOnlyList<ClientOrderId>? linked,
        ClientOrderId? parent, OrderScheduleId? orderSchedule, IReadOnlyDictionary<string, string>? execParams, ClientOrderId? execSpawn, IReadOnlyList<string>? tags, ClientOrderId? clientOrderId) => new()
    {
        ModuleHostId = ModuleHostId,
        StrategyId = StrategyId,
        MarketKey = marketKey,
        ClientOrderId = clientOrderId ?? GenerateClientOrderId(),
        Side = side,
        Quantity = quantity,
        TimeInForce = tif,
        PostOnly = postOnly,
        ReduceOnly = reduceOnly,
        QuoteQuantity = quoteQuantity,
        EmulationTrigger = emulationTrigger,
        TriggerMarketKey = triggerMarketKey,
        Contingency = contingency,
        OrderListId = listId,
        LinkedOrderIds = linked ?? [],
        ParentOrderId = parent,
        OrderScheduleId = orderSchedule,
        OrderScheduleParams = execParams,
        ExecSpawnId = execSpawn,
        Tags = tags ?? [],
        InitId = Guid.NewGuid(),
        CreatedTime = _clock.Timestamp,
    };

    public MarketOrder Market(MarketKey marketKey, OrderSide side, Quantity quantity, TimeInForce timeInForce = TimeInForce.Gtc, bool reduceOnly = false,
        bool quoteQuantity = false, OrderScheduleId? orderScheduleId = null, IReadOnlyDictionary<string, string>? orderScheduleParams = null, IReadOnlyList<string>? tags = null,
        ClientOrderId? clientOrderId = null) =>
        Construct(() => MarketOrder.Create(Params(marketKey, side, quantity, timeInForce, false, reduceOnly, quoteQuantity, TriggerType.Default, null, ContingencyType.None, null, null, null, orderScheduleId, orderScheduleParams, null, tags, clientOrderId)));

    public LimitOrder Limit(MarketKey marketKey, OrderSide side, Quantity quantity, Price price, TimeInForce timeInForce = TimeInForce.Gtc, UnixNanos? expireTime = null,
        bool postOnly = false, bool reduceOnly = false, bool quoteQuantity = false, Quantity? displayQuantity = null, TriggerType emulationTrigger = TriggerType.Default,
        MarketKey? triggerMarketKey = null, OrderScheduleId? orderScheduleId = null, IReadOnlyDictionary<string, string>? orderScheduleParams = null, IReadOnlyList<string>? tags = null,
        ClientOrderId? clientOrderId = null) =>
        Construct(() => LimitOrder.Create(Params(marketKey, side, quantity, timeInForce, postOnly, reduceOnly, quoteQuantity, emulationTrigger, triggerMarketKey, ContingencyType.None, null, null, null, orderScheduleId, orderScheduleParams, null, tags, clientOrderId), price, expireTime, displayQuantity));

    public StopMarketOrder StopMarket(MarketKey marketKey, OrderSide side, Quantity quantity, Price triggerPrice, TriggerType triggerType = TriggerType.Default,
        TimeInForce timeInForce = TimeInForce.Gtc, UnixNanos? expireTime = null, bool reduceOnly = false, bool quoteQuantity = false, TriggerType emulationTrigger = TriggerType.Default,
        MarketKey? triggerMarketKey = null, OrderScheduleId? orderScheduleId = null, IReadOnlyDictionary<string, string>? orderScheduleParams = null, IReadOnlyList<string>? tags = null,
        ClientOrderId? clientOrderId = null) =>
        Construct(() => StopMarketOrder.Create(Params(marketKey, side, quantity, timeInForce, false, reduceOnly, quoteQuantity, emulationTrigger, triggerMarketKey, ContingencyType.None, null, null, null, orderScheduleId, orderScheduleParams, null, tags, clientOrderId), triggerPrice, triggerType, expireTime));

    public StopLimitOrder StopLimit(MarketKey marketKey, OrderSide side, Quantity quantity, Price price, Price triggerPrice, TriggerType triggerType = TriggerType.Default,
        TimeInForce timeInForce = TimeInForce.Gtc, UnixNanos? expireTime = null, bool postOnly = false, bool reduceOnly = false, bool quoteQuantity = false, Quantity? displayQuantity = null,
        TriggerType emulationTrigger = TriggerType.Default, MarketKey? triggerMarketKey = null, OrderScheduleId? orderScheduleId = null, IReadOnlyDictionary<string, string>? orderScheduleParams = null,
        IReadOnlyList<string>? tags = null, ClientOrderId? clientOrderId = null) =>
        Construct(() => StopLimitOrder.Create(Params(marketKey, side, quantity, timeInForce, postOnly, reduceOnly, quoteQuantity, emulationTrigger, triggerMarketKey, ContingencyType.None, null, null, null, orderScheduleId, orderScheduleParams, null, tags, clientOrderId), price, triggerPrice, triggerType, expireTime, displayQuantity));

    public MarketIfTouchedOrder MarketIfTouched(MarketKey marketKey, OrderSide side, Quantity quantity, Price triggerPrice, TriggerType triggerType = TriggerType.Default,
        TimeInForce timeInForce = TimeInForce.Gtc, UnixNanos? expireTime = null, bool reduceOnly = false, bool quoteQuantity = false, TriggerType emulationTrigger = TriggerType.Default,
        MarketKey? triggerMarketKey = null, OrderScheduleId? orderScheduleId = null, IReadOnlyDictionary<string, string>? orderScheduleParams = null, IReadOnlyList<string>? tags = null,
        ClientOrderId? clientOrderId = null) =>
        Construct(() => MarketIfTouchedOrder.Create(Params(marketKey, side, quantity, timeInForce, false, reduceOnly, quoteQuantity, emulationTrigger, triggerMarketKey, ContingencyType.None, null, null, null, orderScheduleId, orderScheduleParams, null, tags, clientOrderId), triggerPrice, triggerType, expireTime));

    public LimitIfTouchedOrder LimitIfTouched(MarketKey marketKey, OrderSide side, Quantity quantity, Price price, Price triggerPrice, TriggerType triggerType = TriggerType.Default,
        TimeInForce timeInForce = TimeInForce.Gtc, UnixNanos? expireTime = null, bool postOnly = false, bool reduceOnly = false, bool quoteQuantity = false, Quantity? displayQuantity = null,
        TriggerType emulationTrigger = TriggerType.Default, MarketKey? triggerMarketKey = null, OrderScheduleId? orderScheduleId = null, IReadOnlyDictionary<string, string>? orderScheduleParams = null,
        IReadOnlyList<string>? tags = null, ClientOrderId? clientOrderId = null) =>
        Construct(() => LimitIfTouchedOrder.Create(Params(marketKey, side, quantity, timeInForce, postOnly, reduceOnly, quoteQuantity, emulationTrigger, triggerMarketKey, ContingencyType.None, null, null, null, orderScheduleId, orderScheduleParams, null, tags, clientOrderId), price, triggerPrice, triggerType, expireTime, displayQuantity));

    public TrailingStopMarketOrder TrailingStopMarket(MarketKey marketKey, OrderSide side, Quantity quantity, decimal trailingOffset, TrailingOffsetType offsetType = TrailingOffsetType.Price,
        Price? triggerPrice = null, Price? activationPrice = null, TriggerType triggerType = TriggerType.Default, TimeInForce timeInForce = TimeInForce.Gtc, UnixNanos? expireTime = null,
        bool reduceOnly = false, bool quoteQuantity = false, TriggerType emulationTrigger = TriggerType.Default, MarketKey? triggerMarketKey = null, OrderScheduleId? orderScheduleId = null,
        IReadOnlyDictionary<string, string>? orderScheduleParams = null, IReadOnlyList<string>? tags = null, ClientOrderId? clientOrderId = null) =>
        Construct(() => TrailingStopMarketOrder.Create(Params(marketKey, side, quantity, timeInForce, false, reduceOnly, quoteQuantity, emulationTrigger, triggerMarketKey, ContingencyType.None, null, null, null, orderScheduleId, orderScheduleParams, null, tags, clientOrderId), trailingOffset, offsetType, triggerPrice, activationPrice, triggerType, expireTime));

    public TrailingStopLimitOrder TrailingStopLimit(MarketKey marketKey, OrderSide side, Quantity quantity, decimal trailingOffset, decimal limitOffset, TrailingOffsetType offsetType = TrailingOffsetType.Price,
        Price? price = null, Price? triggerPrice = null, Price? activationPrice = null, TriggerType triggerType = TriggerType.Default, TimeInForce timeInForce = TimeInForce.Gtc, UnixNanos? expireTime = null,
        bool postOnly = false, bool reduceOnly = false, bool quoteQuantity = false, TriggerType emulationTrigger = TriggerType.Default, MarketKey? triggerMarketKey = null,
        OrderScheduleId? orderScheduleId = null, IReadOnlyDictionary<string, string>? orderScheduleParams = null, IReadOnlyList<string>? tags = null, ClientOrderId? clientOrderId = null) =>
        Construct(() => TrailingStopLimitOrder.Create(Params(marketKey, side, quantity, timeInForce, postOnly, reduceOnly, quoteQuantity, emulationTrigger, triggerMarketKey, ContingencyType.None, null, null, null, orderScheduleId, orderScheduleParams, null, tags, clientOrderId), trailingOffset, limitOffset, offsetType, price, triggerPrice, activationPrice, triggerType, expireTime));

    public MarketToLimitOrder MarketToLimit(MarketKey marketKey, OrderSide side, Quantity quantity, TimeInForce timeInForce = TimeInForce.Gtc, UnixNanos? expireTime = null,
        bool reduceOnly = false, bool quoteQuantity = false, Quantity? displayQuantity = null, OrderScheduleId? orderScheduleId = null, IReadOnlyDictionary<string, string>? orderScheduleParams = null,
        IReadOnlyList<string>? tags = null, ClientOrderId? clientOrderId = null) =>
        Construct(() => MarketToLimitOrder.Create(Params(marketKey, side, quantity, timeInForce, false, reduceOnly, quoteQuantity, TriggerType.Default, null, ContingencyType.None, null, null, null, orderScheduleId, orderScheduleParams, null, tags, clientOrderId), expireTime, displayQuantity));

    /// <summary>
    /// Creates an entry order with a linked stop-loss and take-profit (OTO entry, OCO exits).
    /// </summary>
    public OrderList BracketOrder(MarketKey marketKey, OrderSide side, Quantity quantity, Price stopLossTrigger, Price takeProfitPrice, Price? entryPrice = null,
        Price? entryTriggerPrice = null, OrderType entryType = OrderType.Market, OrderType stopLossType = OrderType.StopMarket, OrderType takeProfitType = OrderType.Limit,
        TimeInForce timeInForce = TimeInForce.Gtc, UnixNanos? expireTime = null, bool entryPostOnly = false, bool takeProfitPostOnly = true, bool quoteQuantity = false,
        TriggerType emulationTrigger = TriggerType.Default, OrderScheduleId? entryOrderScheduleId = null, IReadOnlyDictionary<string, string>? entryOrderScheduleParams = null,
        IReadOnlyList<string>? entryTags = null, IReadOnlyList<string>? stopLossTags = null, IReadOnlyList<string>? takeProfitTags = null)
    {
        // The exits inherit the entry quantity. A quote-denominated quantity converts to a
        // different base amount at the stop than at the target, so the stop would overshoot
        // the position the entry opened and the target would leave part of it behind.
        if (quoteQuantity)
        {
            throw new ArgumentException(
                "A bracket cannot be quote-sized: its exits must be sized in base quantity so they close exactly what the entry opens.",
                nameof(quoteQuantity));
        }

        // The stop must sit behind the target: a stop on the far side of it (or on it) is not
        // protection, it is a second target that fires first.
        bool stopBehindTarget = side == OrderSide.Buy
            ? stopLossTrigger.Value < takeProfitPrice.Value
            : stopLossTrigger.Value > takeProfitPrice.Value;
        if (!stopBehindTarget)
        {
            throw new ArgumentException(
                $"A {side} bracket needs its stop behind its target, got stop {stopLossTrigger} and target {takeProfitPrice}.",
                nameof(stopLossTrigger));
        }

        return Construct(Build);

        OrderList Build()
        {
            if (quoteQuantity)
            {
                throw new ArgumentException("Bracket exits require a known base quantity.", nameof(quoteQuantity));
            }

            OrderListId listId = GenerateOrderListId();
            if (entryType is OrderType.Market or OrderType.MarketIfTouched) { entryPostOnly = false; }
            if (takeProfitType == OrderType.MarketIfTouched) { takeProfitPostOnly = false; }
            ClientOrderId entryId = GenerateClientOrderId();
            ClientOrderId slId = GenerateClientOrderId();
            ClientOrderId tpId = GenerateClientOrderId();
            OrderSide exitSide = side.Opposite();
            TimeInForce exitTime = timeInForce is TimeInForce.Ioc or TimeInForce.Fok or TimeInForce.AtTheOpen or TimeInForce.AtTheClose
                ? TimeInForce.Gtc : timeInForce;
            if (timeInForce != TimeInForce.Gtd)
            {
                expireTime = null;
            }

            OrderParams entryParams = Params(marketKey, side, quantity, timeInForce, entryPostOnly, false, quoteQuantity, emulationTrigger, null, ContingencyType.Oto, listId, [slId, tpId], null, entryOrderScheduleId, entryOrderScheduleParams, null, entryTags, entryId);
            Order entry = entryType switch
            {
                OrderType.Market => MarketOrder.Create(entryParams with { TimeInForce = timeInForce is TimeInForce.Gtd or TimeInForce.AtTheOpen or TimeInForce.AtTheClose ? TimeInForce.Gtc : timeInForce }),
                OrderType.Limit => LimitOrder.Create(entryParams, entryPrice ?? throw new ArgumentException("Limit entry requires a price.", nameof(entryPrice)), expireTime),
                OrderType.StopLimit => StopLimitOrder.Create(entryParams, entryPrice ?? throw new ArgumentException("Stop-limit entry requires a price.", nameof(entryPrice)), entryTriggerPrice ?? throw new ArgumentException("Stop-limit entry requires a trigger price.", nameof(entryTriggerPrice)), TriggerType.Default, expireTime),
                OrderType.LimitIfTouched => LimitIfTouchedOrder.Create(entryParams, entryPrice ?? throw new ArgumentException("LIT entry requires a price.", nameof(entryPrice)), entryTriggerPrice ?? throw new ArgumentException("LIT entry requires a trigger price.", nameof(entryTriggerPrice)), TriggerType.Default, expireTime),
                OrderType.MarketIfTouched => MarketIfTouchedOrder.Create(entryParams, entryTriggerPrice ?? throw new ArgumentException("MIT entry requires a trigger price.", nameof(entryTriggerPrice)), TriggerType.Default, expireTime),
                _ => throw new ArgumentException($"Entry order type {entryType} is not supported for bracket orders.", nameof(entryType)),
            };

            OrderParams slParams = Params(marketKey, exitSide, quantity, exitTime, false, true, quoteQuantity, emulationTrigger, null, ContingencyType.Ouo, listId, [tpId], entryId, null, null, null, stopLossTags, slId);
            Order stopLoss = stopLossType switch
            {
                OrderType.StopMarket => StopMarketOrder.Create(slParams, stopLossTrigger, TriggerType.Default, expireTime),
                OrderType.StopLimit => StopLimitOrder.Create(slParams, stopLossTrigger, stopLossTrigger, TriggerType.Default, expireTime),
                OrderType.TrailingStopMarket => TrailingStopMarketOrder.Create(slParams, 0m, TrailingOffsetType.Price, stopLossTrigger, null, TriggerType.Default, expireTime),
                _ => throw new ArgumentException($"Stop-loss order type {stopLossType} is not supported for bracket orders.", nameof(stopLossType)),
            };

            if (takeProfitType == OrderType.LimitIfTouched && takeProfitPostOnly)
            {
                throw new ArgumentException("A limit-if-touched bracket target uses its trigger as its limit and cannot be post-only.", nameof(takeProfitPostOnly));
            }

            OrderParams tpParams = Params(marketKey, exitSide, quantity, exitTime, takeProfitPostOnly, true, quoteQuantity, emulationTrigger, null, ContingencyType.Ouo, listId, [slId], entryId, null, null, null, takeProfitTags, tpId);
            Order takeProfit = takeProfitType switch
            {
                OrderType.Limit => LimitOrder.Create(tpParams, takeProfitPrice, expireTime),
                OrderType.LimitIfTouched => LimitIfTouchedOrder.Create(tpParams, takeProfitPrice, takeProfitPrice, TriggerType.Default, expireTime),
                OrderType.MarketIfTouched => MarketIfTouchedOrder.Create(tpParams, takeProfitPrice, TriggerType.Default, expireTime),
                _ => throw new ArgumentException($"Take-profit order type {takeProfitType} is not supported for bracket orders.", nameof(takeProfitType)),
            };

            return new OrderList(listId, [entry, stopLoss, takeProfit]);
        }
    }

    /// <summary>
    /// Groups independently created orders into a list with an OCO/OUO relationship.
    /// </summary>
    public OrderList CreateList(IReadOnlyList<Order> orders)
    {
        ArgumentNullException.ThrowIfNull(orders);
        return Construct(() => new OrderList(GenerateOrderListId(), orders));
    }

    private T Construct<T>(Func<T> build)
    {
        int orders = _orderIds.Count;
        int lists = _listIds.Count;
        Cache? cache = OwnershipCache as Cache;
        var before = cache?.OrderSequences(ModuleHostId.Tag, _tag) ?? default;
        try
        {
            return build();
        }
        catch
        {
            // No order was returned. Rewind only reservations still owned by this
            // construction; a later reservation by another factory must survive.
            cache?.ReleaseOrderSequence(ModuleHostId.Tag, _tag, false, before.Orders, _orderIds.Count);
            cache?.ReleaseOrderSequence(ModuleHostId.Tag, _tag, true, before.Lists, _listIds.Count);
            _orderIds.SetCount(orders);
            _listIds.SetCount(lists);
            throw;
        }
    }
}
