using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;

namespace Bytex.Core.Model.Events;

/// <summary>
/// Base type for everything the engine publishes as an event.
/// </summary>
public abstract record Event(Guid EventId, UnixNanos EventTime, UnixNanos CreatedTime);

public sealed record ComponentStateChanged(
    ComponentId ComponentId,
    ComponentState PreviousState,
    ComponentState State,
    Guid EventId,
    UnixNanos EventTime,
    UnixNanos CreatedTime) : Event(EventId, EventTime, CreatedTime);

public sealed record TimeEvent(string Name, Guid EventId, UnixNanos EventTime, UnixNanos CreatedTime) : Event(EventId, EventTime, CreatedTime);

/// <summary>
/// Base type for all order lifecycle events.
/// </summary>
public abstract record OrderEvent(
    ModuleHostId ModuleHostId,
    StrategyId StrategyId,
    MarketKey MarketKey,
    ClientOrderId ClientOrderId,
    VenueOrderId? VenueOrderId,
    AccountId? AccountId,
    Guid EventId,
    UnixNanos EventTime,
    UnixNanos CreatedTime,
    bool Reconciliation = false) : Event(EventId, EventTime, CreatedTime);

public sealed record OrderInitialized(
    ModuleHostId ModuleHostId,
    StrategyId StrategyId,
    MarketKey MarketKey,
    ClientOrderId ClientOrderId,
    OrderSide OrderSide,
    OrderType OrderType,
    Quantity Quantity,
    TimeInForce TimeInForce,
    bool PostOnly,
    bool ReduceOnly,
    bool QuoteQuantity,
    IReadOnlyDictionary<string, string> Options,
    TriggerType EmulationTrigger,
    MarketKey? TriggerMarketKey,
    ContingencyType Contingency,
    OrderListId? OrderListId,
    IReadOnlyList<ClientOrderId> LinkedOrderIds,
    ClientOrderId? ParentOrderId,
    OrderScheduleId? OrderScheduleId,
    IReadOnlyDictionary<string, string>? OrderScheduleParams,
    ClientOrderId? ExecSpawnId,
    IReadOnlyList<string> Tags,
    Guid EventId,
    UnixNanos EventTime,
    UnixNanos CreatedTime,
    bool Reconciliation = false)
    : OrderEvent(ModuleHostId, StrategyId, MarketKey, ClientOrderId, null, null, EventId, EventTime, CreatedTime, Reconciliation)
{
    /// <summary>The price used to size this order, when supplied by its originator.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public decimal? SizingReferencePrice { get; init; }
}

public sealed record OrderDenied(
    ModuleHostId ModuleHostId, StrategyId StrategyId, MarketKey MarketKey, ClientOrderId ClientOrderId,
    string Reason, Guid EventId, UnixNanos EventTime, UnixNanos CreatedTime)
    : OrderEvent(ModuleHostId, StrategyId, MarketKey, ClientOrderId, null, null, EventId, EventTime, CreatedTime);

public sealed record OrderEmulated(
    ModuleHostId ModuleHostId, StrategyId StrategyId, MarketKey MarketKey, ClientOrderId ClientOrderId,
    Guid EventId, UnixNanos EventTime, UnixNanos CreatedTime)
    : OrderEvent(ModuleHostId, StrategyId, MarketKey, ClientOrderId, null, null, EventId, EventTime, CreatedTime)
{
    // Null on older events and orders originally routed by venue.
    [System.Text.Json.Serialization.JsonInclude]
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    internal ClientId? ExecutionClient { get; init; }
}

public sealed record OrderReleased(
    ModuleHostId ModuleHostId, StrategyId StrategyId, MarketKey MarketKey, ClientOrderId ClientOrderId,
    Price ReleasedPrice, Guid EventId, UnixNanos EventTime, UnixNanos CreatedTime)
    : OrderEvent(ModuleHostId, StrategyId, MarketKey, ClientOrderId, null, null, EventId, EventTime, CreatedTime)
{
    [System.Text.Json.Serialization.JsonInclude]
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    internal OrderType? OriginType { get; init; }
}

public sealed record OrderSubmitted(
    ModuleHostId ModuleHostId, StrategyId StrategyId, MarketKey MarketKey, ClientOrderId ClientOrderId,
    AccountId? AccountId, Guid EventId, UnixNanos EventTime, UnixNanos CreatedTime)
    : OrderEvent(ModuleHostId, StrategyId, MarketKey, ClientOrderId, null, AccountId, EventId, EventTime, CreatedTime);

public sealed record OrderAccepted(
    ModuleHostId ModuleHostId, StrategyId StrategyId, MarketKey MarketKey, ClientOrderId ClientOrderId,
    VenueOrderId? VenueOrderId, AccountId? AccountId, Guid EventId, UnixNanos EventTime, UnixNanos CreatedTime, bool Reconciliation = false)
    : OrderEvent(ModuleHostId, StrategyId, MarketKey, ClientOrderId, VenueOrderId, AccountId, EventId, EventTime, CreatedTime, Reconciliation);

public sealed record OrderRejected(
    ModuleHostId ModuleHostId, StrategyId StrategyId, MarketKey MarketKey, ClientOrderId ClientOrderId,
    AccountId? AccountId, string Reason, Guid EventId, UnixNanos EventTime, UnixNanos CreatedTime, bool Reconciliation = false)
    : OrderEvent(ModuleHostId, StrategyId, MarketKey, ClientOrderId, null, AccountId, EventId, EventTime, CreatedTime, Reconciliation);

public sealed record OrderCanceled(
    ModuleHostId ModuleHostId, StrategyId StrategyId, MarketKey MarketKey, ClientOrderId ClientOrderId,
    VenueOrderId? VenueOrderId, AccountId? AccountId, Guid EventId, UnixNanos EventTime, UnixNanos CreatedTime, bool Reconciliation = false)
    : OrderEvent(ModuleHostId, StrategyId, MarketKey, ClientOrderId, VenueOrderId, AccountId, EventId, EventTime, CreatedTime, Reconciliation);

public sealed record OrderExpired(
    ModuleHostId ModuleHostId, StrategyId StrategyId, MarketKey MarketKey, ClientOrderId ClientOrderId,
    VenueOrderId? VenueOrderId, AccountId? AccountId, Guid EventId, UnixNanos EventTime, UnixNanos CreatedTime, bool Reconciliation = false)
    : OrderEvent(ModuleHostId, StrategyId, MarketKey, ClientOrderId, VenueOrderId, AccountId, EventId, EventTime, CreatedTime, Reconciliation);

public sealed record OrderTriggered(
    ModuleHostId ModuleHostId, StrategyId StrategyId, MarketKey MarketKey, ClientOrderId ClientOrderId,
    VenueOrderId? VenueOrderId, AccountId? AccountId, Guid EventId, UnixNanos EventTime, UnixNanos CreatedTime, bool Reconciliation = false)
    : OrderEvent(ModuleHostId, StrategyId, MarketKey, ClientOrderId, VenueOrderId, AccountId, EventId, EventTime, CreatedTime, Reconciliation);

public sealed record OrderPendingUpdate(
    ModuleHostId ModuleHostId, StrategyId StrategyId, MarketKey MarketKey, ClientOrderId ClientOrderId,
    VenueOrderId? VenueOrderId, AccountId? AccountId, Guid EventId, UnixNanos EventTime, UnixNanos CreatedTime, bool Reconciliation = false)
    : OrderEvent(ModuleHostId, StrategyId, MarketKey, ClientOrderId, VenueOrderId, AccountId, EventId, EventTime, CreatedTime, Reconciliation);

public sealed record OrderPendingCancel(
    ModuleHostId ModuleHostId, StrategyId StrategyId, MarketKey MarketKey, ClientOrderId ClientOrderId,
    VenueOrderId? VenueOrderId, AccountId? AccountId, Guid EventId, UnixNanos EventTime, UnixNanos CreatedTime, bool Reconciliation = false)
    : OrderEvent(ModuleHostId, StrategyId, MarketKey, ClientOrderId, VenueOrderId, AccountId, EventId, EventTime, CreatedTime, Reconciliation);

public sealed record OrderModifyRejected(
    ModuleHostId ModuleHostId, StrategyId StrategyId, MarketKey MarketKey, ClientOrderId ClientOrderId,
    VenueOrderId? VenueOrderId, AccountId? AccountId, string Reason, Guid EventId, UnixNanos EventTime, UnixNanos CreatedTime, bool Reconciliation = false)
    : OrderEvent(ModuleHostId, StrategyId, MarketKey, ClientOrderId, VenueOrderId, AccountId, EventId, EventTime, CreatedTime, Reconciliation);

public sealed record OrderCancelRejected(
    ModuleHostId ModuleHostId, StrategyId StrategyId, MarketKey MarketKey, ClientOrderId ClientOrderId,
    VenueOrderId? VenueOrderId, AccountId? AccountId, string Reason, Guid EventId, UnixNanos EventTime, UnixNanos CreatedTime, bool Reconciliation = false)
    : OrderEvent(ModuleHostId, StrategyId, MarketKey, ClientOrderId, VenueOrderId, AccountId, EventId, EventTime, CreatedTime, Reconciliation);

public sealed record OrderUpdated(
    ModuleHostId ModuleHostId, StrategyId StrategyId, MarketKey MarketKey, ClientOrderId ClientOrderId,
    VenueOrderId? VenueOrderId, AccountId? AccountId, Quantity Quantity, Price? Price, Price? TriggerPrice,
    Guid EventId, UnixNanos EventTime, UnixNanos CreatedTime, bool Reconciliation = false)
    : OrderEvent(ModuleHostId, StrategyId, MarketKey, ClientOrderId, VenueOrderId, AccountId, EventId, EventTime, CreatedTime, Reconciliation)
{
    /// <summary>The venue converted a quote budget into a total number of base units.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    [System.Text.Json.Serialization.JsonInclude]
    internal bool QuantityInBase { get; init; }
}

public sealed record OrderFilled(
    ModuleHostId ModuleHostId, StrategyId StrategyId, MarketKey MarketKey, ClientOrderId ClientOrderId,
    VenueOrderId? VenueOrderId, AccountId? AccountId, TradeId TradeId, PositionId? PositionId,
    OrderSide OrderSide, OrderType OrderType, Quantity LastQty, Price LastPx, Currency Currency,
    Money Commission, LiquiditySide LiquiditySide, Guid EventId, UnixNanos EventTime, UnixNanos CreatedTime,
    bool Reconciliation = false, string? Info = null)
    : OrderEvent(ModuleHostId, StrategyId, MarketKey, ClientOrderId, VenueOrderId, AccountId, EventId, EventTime, CreatedTime, Reconciliation)
{
    /// <summary>The candle close used to estimate this simulated market fill, when applicable.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public decimal? FillReferencePrice { get; init; }

    /// <summary>Quote value of a contract for a quote-budget fill, including its multiplier.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    [System.Text.Json.Serialization.JsonInclude]
    internal decimal? QuotePerUnit { get; init; }

    /// <summary>The fill is of an inverse contract, whose average price is weighted by what each execution cost in coin.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    [System.Text.Json.Serialization.JsonInclude]
    internal bool Inverse { get; init; }

    public bool IsBuy => OrderSide == OrderSide.Buy;

    public bool IsSell => OrderSide == OrderSide.Sell;
}

/// <summary>
/// Base type for position lifecycle events.
/// </summary>
public abstract record PositionEvent(
    ModuleHostId ModuleHostId,
    StrategyId StrategyId,
    MarketKey MarketKey,
    PositionId PositionId,
    AccountId? AccountId,
    ClientOrderId OpeningOrderId,
    ClientOrderId? ClosingOrderId,
    PositionSide EntrySide,
    PositionSide Side,
    Quantity SignedQuantity,
    Quantity Quantity,
    Quantity PeakQuantity,
    Quantity LastQty,
    Price LastPx,
    Currency Currency,
    decimal AvgPxOpen,
    decimal? AvgPxClose,
    Money RealizedPnl,
    Money UnrealizedPnl,
    UnixNanos TsOpened,
    UnixNanos? TsClosed,
    TimeSpan? Duration,
    Guid EventId,
    UnixNanos EventTime,
    UnixNanos CreatedTime) : Event(EventId, EventTime, CreatedTime);

public sealed record PositionOpened(
    ModuleHostId ModuleHostId, StrategyId StrategyId, MarketKey MarketKey, PositionId PositionId, AccountId? AccountId,
    ClientOrderId OpeningOrderId, PositionSide EntrySide, PositionSide Side, Quantity SignedQuantity, Quantity Quantity,
    Quantity PeakQuantity, Quantity LastQty, Price LastPx, Currency Currency, decimal AvgPxOpen, Money RealizedPnl,
    Money UnrealizedPnl, UnixNanos TsOpened, Guid EventId, UnixNanos EventTime, UnixNanos CreatedTime)
    : PositionEvent(ModuleHostId, StrategyId, MarketKey, PositionId, AccountId, OpeningOrderId, null, EntrySide, Side,
        SignedQuantity, Quantity, PeakQuantity, LastQty, LastPx, Currency, AvgPxOpen, null, RealizedPnl, UnrealizedPnl,
        TsOpened, null, null, EventId, EventTime, CreatedTime);

public sealed record PositionChanged(
    ModuleHostId ModuleHostId, StrategyId StrategyId, MarketKey MarketKey, PositionId PositionId, AccountId? AccountId,
    ClientOrderId OpeningOrderId, PositionSide EntrySide, PositionSide Side, Quantity SignedQuantity, Quantity Quantity,
    Quantity PeakQuantity, Quantity LastQty, Price LastPx, Currency Currency, decimal AvgPxOpen, decimal? AvgPxClose,
    Money RealizedPnl, Money UnrealizedPnl, UnixNanos TsOpened, Guid EventId, UnixNanos EventTime, UnixNanos CreatedTime)
    : PositionEvent(ModuleHostId, StrategyId, MarketKey, PositionId, AccountId, OpeningOrderId, null, EntrySide, Side,
        SignedQuantity, Quantity, PeakQuantity, LastQty, LastPx, Currency, AvgPxOpen, AvgPxClose, RealizedPnl, UnrealizedPnl,
        TsOpened, null, null, EventId, EventTime, CreatedTime);

public sealed record PositionClosed(
    ModuleHostId ModuleHostId, StrategyId StrategyId, MarketKey MarketKey, PositionId PositionId, AccountId? AccountId,
    ClientOrderId OpeningOrderId, ClientOrderId? ClosingOrderId, PositionSide EntrySide, Quantity PeakQuantity,
    Quantity LastQty, Price LastPx, Currency Currency, decimal AvgPxOpen, decimal? AvgPxClose, Money RealizedPnl,
    UnixNanos TsOpened, UnixNanos? TsClosed, TimeSpan? Duration, Guid EventId, UnixNanos EventTime, UnixNanos CreatedTime)
    : PositionEvent(ModuleHostId, StrategyId, MarketKey, PositionId, AccountId, OpeningOrderId, ClosingOrderId, EntrySide,
        PositionSide.Flat, Quantity.Zero(0), Quantity.Zero(0), PeakQuantity, LastQty, LastPx, Currency, AvgPxOpen, AvgPxClose,
        RealizedPnl, Money.Zero(Currency), TsOpened, TsClosed, Duration, EventId, EventTime, CreatedTime);

public sealed record AccountBalance(Money Total, Money Locked, Money Free)
{
    public Currency Currency => Total.Currency;

    public static AccountBalance Of(Money total, Money locked) => new(total, locked, total - locked);

    public static AccountBalance Unlocked(Money total) => new(total, Money.Zero(total.Currency), total);
}

public sealed record MarginBalance(Money Initial, Money Maintenance, MarketKey MarketKey)
{
    public Currency Currency => Initial.Currency;
}

public sealed record AccountState(
    AccountId AccountId,
    AccountType AccountType,
    Currency? BaseCurrency,
    bool Reported,
    IReadOnlyList<AccountBalance> Balances,
    IReadOnlyList<MarginBalance> Margins,
    IReadOnlyDictionary<string, string> Info,
    Guid EventId,
    UnixNanos EventTime,
    UnixNanos CreatedTime,
    IReadOnlyDictionary<MarketKey, decimal>? Leverages = null,
    decimal? DefaultLeverage = null) : Event(EventId, EventTime, CreatedTime)
{
    /// <summary>A complete holdings snapshot in instrument units. Null means the sender did not report holdings.</summary>
    public IReadOnlyList<SecurityBalance>? Securities { get; init; }
}

/// <summary>Shares held and reserved for one market. An unknown reservation leaves free shares unknown.</summary>
public sealed record SecurityBalance(MarketKey MarketKey, decimal Total, decimal? Locked)
{
    public decimal? Free => Locked is { } reserved ? Total - reserved : null;
}
