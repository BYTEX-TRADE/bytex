using System.Globalization;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

namespace Bytex.Core.Model.Positions;

/// <summary>
/// A position in an instrument, built by applying fills. Tracks average prices, realized P&amp;L, and commissions.
/// </summary>
public sealed class Position
{
    private readonly List<OrderFilled> _events = new();
    private readonly List<TradeId> _tradeIds = new();
    private readonly HashSet<(ClientOrderId, TradeId)> _executions = new();
    private readonly List<ClientOrderId> _clientOrderIds = new();
    private readonly Dictionary<Currency, Money> _commissions = new();
    private decimal _signedQuantity;
    private decimal _closedQuantity;
    private decimal _realized;

    public Position(Instrument instrument, OrderFilled fill)
    {
        ArgumentNullException.ThrowIfNull(instrument);
        ArgumentNullException.ThrowIfNull(fill);
        if (fill.PositionId is null)
        {
            throw new ArgumentException("Fill must carry a position id.", nameof(fill));
        }

        if (instrument.Id != fill.MarketKey)
        {
            throw new ArgumentException("Opening fill does not belong to the supplied instrument.", nameof(fill));
        }

        Instrument = instrument;
        Id = fill.PositionId.Value;
        ModuleHostId = fill.ModuleHostId;
        StrategyId = fill.StrategyId;
        MarketKey = fill.MarketKey;
        AccountId = fill.AccountId ?? throw new ArgumentException("Fill must carry an account id.", nameof(fill));
        OpeningOrderId = fill.ClientOrderId;
        EntrySide = fill.OrderSide.ToPositionSide();
        SettlementCurrency = instrument.SettlementCurrency;
        RealizedPnl = Money.Zero(SettlementCurrency);
        Quantity = Quantity.Zero(instrument.SizePrecision);
        PeakQuantity = Quantity.Zero(instrument.SizePrecision);
        BuyQuantity = Quantity.Zero(instrument.SizePrecision);
        SellQuantity = Quantity.Zero(instrument.SizePrecision);
        CreatedTime = fill.CreatedTime;
        TsOpened = fill.EventTime;
        TsLast = fill.EventTime;
        Apply(fill);
    }

    public PositionId Id { get; }

    public ModuleHostId ModuleHostId { get; }

    public StrategyId StrategyId { get; }

    public MarketKey MarketKey { get; }

    public AccountId AccountId { get; }

    public Instrument Instrument { get; }

    public ClientOrderId OpeningOrderId { get; }

    public ClientOrderId? ClosingOrderId { get; private set; }

    public PositionSide EntrySide { get; }

    public PositionSide Side { get; private set; }

    public Quantity Quantity { get; private set; }

    public Quantity PeakQuantity { get; private set; }

    public Quantity BuyQuantity { get; private set; }

    public Quantity SellQuantity { get; private set; }

    public decimal SignedQuantity => _signedQuantity;

    public decimal AvgPxOpen { get; private set; }

    public decimal? AvgPxClose { get; private set; }

    public Currency SettlementCurrency { get; }

    public Money RealizedPnl { get; private set; }

    /// <summary>Realized return as a fraction of the entry notional.</summary>
    public decimal RealizedReturn { get; private set; }

    public UnixNanos CreatedTime { get; }

    public UnixNanos TsOpened { get; }

    public UnixNanos? TsClosed { get; private set; }

    public UnixNanos TsLast { get; private set; }

    public TimeSpan? Duration => TsClosed is { } closed ? closed - TsOpened : null;

    public IReadOnlyList<OrderFilled> Events => _events;

    public OrderFilled LastEvent => _events[^1];

    public IReadOnlyList<TradeId> TradeIds => _tradeIds;

    public IReadOnlyList<ClientOrderId> ClientOrderIds => _clientOrderIds;

    public IReadOnlyDictionary<Currency, Money> Commissions => _commissions;

    public int EventCount => _events.Count;

    public bool IsOpen => Side != PositionSide.Flat;

    public bool IsClosed => Side == PositionSide.Flat;

    public bool IsLong => Side == PositionSide.Long;

    public bool IsShort => Side == PositionSide.Short;

    public bool IsInverse => Instrument.IsInverse;

    public Quantity LastQty => LastEvent.LastQty;

    public Price LastPx => LastEvent.LastPx;

    /// <summary>
    /// Applies a fill to the position.
    /// </summary>
    public void Apply(OrderFilled fill)
    {
        ArgumentNullException.ThrowIfNull(fill);
        if (fill.OrderSide is not (OrderSide.Buy or OrderSide.Sell) ||
            fill.MarketKey != MarketKey || fill.PositionId != Id || fill.StrategyId != StrategyId ||
            fill.AccountId != AccountId || fill.LastQty.Value <= 0m)
        {
            throw new ArgumentException("Fill must have positive size and match the position, market, strategy and account.", nameof(fill));
        }

        // A self-match has one venue trade id and a fill on each of our two orders.
        if (!_executions.Add((fill.ClientOrderId, fill.TradeId)))
        {
            return;
        }

        _events.Add(fill);
        _tradeIds.Add(fill.TradeId);
        if (!_clientOrderIds.Contains(fill.ClientOrderId))
        {
            _clientOrderIds.Add(fill.ClientOrderId);
        }

        if (_commissions.TryGetValue(fill.Commission.Currency, out Money existing))
        {
            _commissions[fill.Commission.Currency] = existing + fill.Commission;
        }
        else
        {
            _commissions[fill.Commission.Currency] = fill.Commission;
        }

        decimal lastQty = fill.LastQty.Value;
        decimal lastPx = fill.LastPx.Value;

        byte precision = Math.Max(Quantity.Precision, fill.LastQty.Precision);
        decimal previous = _signedQuantity;
        decimal change = fill.IsBuy ? lastQty : -lastQty;
        if (Instrument is CurrencyPair && Instrument.BaseCurrency == fill.Commission.Currency && !Instrument.Multiplier.IsZero)
        {
            change -= fill.Commission.Amount / Instrument.Multiplier.Value;
            precision = Math.Max(precision, Quantity.FromDecimal(Math.Abs(change)).Precision);
        }
        decimal positionQty = Math.Abs(change);
        if (previous == 0m || Math.Sign(previous) == Math.Sign(change))
        {
            AvgPxOpen = WeightedAverage(AvgPxOpen, Math.Abs(previous), lastPx, positionQty);
        }
        else
        {
            decimal closing = Math.Min(Math.Abs(previous), positionQty);
            AvgPxClose = WeightedAverage(AvgPxClose ?? 0m, _closedQuantity, lastPx, closing);
            _closedQuantity += closing;
            _realized += CalculatePnl(AvgPxOpen, lastPx, closing, previous > 0m);
            if (positionQty > closing)
            {
                AvgPxOpen = lastPx;
            }
        }

        if (fill.Commission.Currency.Equals(SettlementCurrency))
        {
            _realized -= fill.Commission.Amount;
        }

        // Retain sub-unit amounts between partial closes. Only the reported balance rounds to currency scale.
        RealizedPnl = new Money(_realized, SettlementCurrency);
        _signedQuantity += change;
        if (_signedQuantity != 0m && Math.Sign(previous) != Math.Sign(_signedQuantity))
        {
            AvgPxClose = null;
            _closedQuantity = 0m;
        }

        if (fill.IsBuy)
        {
            BuyQuantity = new Quantity(BuyQuantity.Value + lastQty, precision);
        }
        else
        {
            SellQuantity = new Quantity(SellQuantity.Value + lastQty, precision);
        }

        // A base fee may require extra digits on one fill but leave an exactly tradable total later.
        if (precision > Instrument.SizePrecision && Instrument is CurrencyPair &&
            Instrument.BaseCurrency is { } asset && _commissions.ContainsKey(asset) &&
            decimal.Round(_signedQuantity, Instrument.SizePrecision) == _signedQuantity)
        {
            precision = Instrument.SizePrecision;
        }
        Quantity = new Quantity(Math.Abs(_signedQuantity), precision);
        if (Quantity > PeakQuantity)
        {
            PeakQuantity = Quantity;
        }

        RealizedReturn = CalculateReturn();
        Side = _signedQuantity > 0m ? PositionSide.Long : _signedQuantity < 0m ? PositionSide.Short : PositionSide.Flat;
        TsLast = fill.EventTime;

        if (Side == PositionSide.Flat)
        {
            TsClosed = fill.EventTime;
            ClosingOrderId = fill.ClientOrderId;
        }
        else
        {
            TsClosed = null;
            ClosingOrderId = null;
        }
    }

    private decimal CalculatePnl(decimal openPx, decimal closePx, decimal quantity, bool isLong)
    {
        decimal multiplier = Instrument.Multiplier.Value;
        decimal raw;
        if (Instrument.IsInverse)
        {
            decimal face = quantity * multiplier;
            raw = (face / openPx) - (face / closePx);
        }
        else
        {
            raw = (closePx - openPx) * quantity * multiplier;
        }

        return isLong ? raw : -raw;
    }

    private decimal CalculateReturn()
    {
        if (AvgPxOpen == 0m || PeakQuantity.IsZero)
        {
            return 0m;
        }

        decimal face = PeakQuantity.Value * Instrument.Multiplier.Value;
        decimal notional = IsInverse ? face / Math.Abs(AvgPxOpen) : face * Math.Abs(AvgPxOpen);
        return notional == 0m ? 0m : RealizedPnl.Amount / notional;
    }

    private decimal WeightedAverage(decimal currentAvg, decimal currentQty, decimal newPx, decimal newQty)
    {
        if (currentQty == 0m || currentAvg == newPx)
        {
            return newPx;
        }

        decimal total = currentQty + newQty;
        // For inverse contracts, each execution contributes its face value divided by its price.
        return IsInverse
            ? total / ((currentQty / currentAvg) + (newQty / newPx))
            : ((currentAvg * currentQty) + (newPx * newQty)) / total;
    }

    /// <summary>
    /// Unrealized P&amp;L at the given price, in the settlement currency.
    /// </summary>
    internal Money UnrealizedAt(decimal entry, decimal signed, Price lastPrice) =>
        new(CalculatePnl(entry, lastPrice.Value, Math.Abs(signed), signed > 0m), SettlementCurrency);

    public Money UnrealizedPnl(Price lastPrice)
    {
        if (Side == PositionSide.Flat)
        {
            return Money.Zero(SettlementCurrency);
        }

        return new Money(CalculatePnl(AvgPxOpen, lastPrice.Value, Quantity.Value, IsLong), SettlementCurrency);
    }

    public Money TotalPnl(Price lastPrice) => RealizedPnl + UnrealizedPnl(lastPrice);

    public Money NotionalValue(Price lastPrice) => Instrument.NotionalValue(Quantity, lastPrice);

    public bool IsOppositeSide(OrderSide side) => (Side == PositionSide.Long && side == OrderSide.Sell) || (Side == PositionSide.Short && side == OrderSide.Buy);

    public override string ToString() => string.Create(
        CultureInfo.InvariantCulture,
        $"Position({Side.ToString().ToUpperInvariant()} {Quantity} {MarketKey}, id={Id}, avg_px_open={AvgPxOpen}, realized_pnl={RealizedPnl})");
}
