using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;

namespace Bytex.Core.Model.Reports;

/// <summary>
/// A venue's view of an order, used for reconciliation.
/// </summary>
public sealed record OrderStatusReport(
    AccountId AccountId,
    MarketKey MarketKey,
    ClientOrderId? ClientOrderId,
    VenueOrderId VenueOrderId,
    OrderSide OrderSide,
    OrderType OrderType,
    TimeInForce TimeInForce,
    OrderStatus OrderStatus,
    Quantity Quantity,
    Quantity FilledQuantity,
    UnixNanos TsAccepted,
    UnixNanos TsLast,
    UnixNanos CreatedTime,
    Guid ReportId,
    Price? Price = null,
    Price? TriggerPrice = null,
    TriggerType TriggerType = TriggerType.Default,
    decimal? TrailingOffset = null,
    TrailingOffsetType TrailingOffsetType = TrailingOffsetType.Price,
    Quantity? DisplayQuantity = null,
    decimal? AvgPx = null,
    bool PostOnly = false,
    bool ReduceOnly = false,
    UnixNanos? ExpireTime = null,
    OrderListId? OrderListId = null,
    ContingencyType Contingency = ContingencyType.None,
    string? CancelReason = null,
    UnixNanos? TsTriggered = null,
    IReadOnlyList<string>? Tags = null)
{
    public Quantity LeavesQuantity => new(Math.Max(0m, Quantity.Value - FilledQuantity.Value), Quantity.Precision);

    public bool IsOpen => OrderStatus is OrderStatus.Accepted or OrderStatus.Triggered or OrderStatus.PendingUpdate or OrderStatus.PendingCancel or OrderStatus.PartiallyFilled;
}

/// <summary>
/// A venue's record of a fill, used for reconciliation.
/// </summary>
public sealed record FillReport(
    AccountId AccountId,
    MarketKey MarketKey,
    VenueOrderId VenueOrderId,
    TradeId TradeId,
    OrderSide OrderSide,
    Quantity LastQty,
    Price LastPx,
    Money Commission,
    LiquiditySide LiquiditySide,
    UnixNanos EventTime,
    UnixNanos CreatedTime,
    Guid ReportId,
    ClientOrderId? ClientOrderId = null,
    PositionId? VenuePositionId = null);

/// <summary>
/// A venue's view of a position, used for reconciliation.
/// </summary>
public sealed record PositionStatusReport(
    AccountId AccountId,
    MarketKey MarketKey,
    PositionSide PositionSide,
    Quantity Quantity,
    UnixNanos TsLast,
    UnixNanos CreatedTime,
    Guid ReportId,
    PositionId? VenuePositionId = null,
    decimal? AvgPxOpen = null)
{
    public decimal SignedQuantity => PositionSide == PositionSide.Short ? -Quantity.Value : Quantity.Value;
}

/// <summary>
/// What a venue said when it was asked after one order: the order as the venue holds it, and that order's fills.
/// The fills are fetched with it so that a fill this node never saw is applied with the venue's own trade id,
/// quantity and commission rather than arithmetic - a reconciliation that invents a trade cannot be told apart
/// afterwards from one that happened.
/// </summary>
public sealed record QueryOrderAnswer(OrderStatusReport Report, IReadOnlyList<FillReport> Fills);

/// <summary>
/// Everything a venue reports for an account: open orders, fills, and positions.
/// </summary>
public sealed record ExecutionMassStatus(
    ClientId ClientId,
    AccountId AccountId,
    Venue Venue,
    IReadOnlyList<OrderStatusReport> OrderReports,
    IReadOnlyList<FillReport> FillReports,
    IReadOnlyList<PositionStatusReport> PositionReports,
    UnixNanos CreatedTime,
    Guid ReportId)
{
    /// <summary>
    /// The fills of one order. The market is part of the identity: a venue order id is only unique inside
    /// its symbol (Binance numbers orders per symbol), and a mass status carries every market at once, so
    /// matching on the id alone hands one market's fills to another market's order.
    /// </summary>
    public IReadOnlyList<FillReport> FillsForOrder(MarketKey marketKey, VenueOrderId venueOrderId) =>
        FillReports.Where(f => f.MarketKey == marketKey && f.VenueOrderId == venueOrderId).ToList();
}
