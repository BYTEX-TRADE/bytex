using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Indicators;

namespace Bytex.Documents.Runtime;

/// <summary>Common plumbing for built-in evaluators.</summary>
internal abstract class NodeBase : INodeEvaluator
{
    protected NodeBase(NodeBuildContext ctx)
    {
        Ctx = ctx;
    }

    protected NodeBuildContext Ctx { get; }

    protected NodeParams P => Ctx.Params;

    protected IStrategyServices Services => Ctx.Services;

    protected string NodeId => Ctx.Node.Id;

    protected Instrument? Instrument => Services.Cache.Instrument(Ctx.MarketKey) ?? Ctx.Instrument;

    protected Instrument RequireInstrument() => Instrument ?? throw new InvalidOperationException($"Node {NodeId}: instrument {Ctx.MarketKey} is not in the cache.");

    // A partially filled opening order can still increase the position while it is being closed.
    protected bool OpeningOrderStillWorking(Position position)
    {
        if (Services.Cache.Order(position.OpeningOrderId) is not { IsClosed: false } entry || entry.IsReduceOnly)
        {
            return false;
        }

        if (entry.Status != OrderStatus.PendingCancel)
        {
            Services.CancelOrder(entry);
        }
        return !entry.IsClosed;
    }

    // A secondary market never borrows the primary frame's price. Ignore future and forming bars.
    protected decimal? MarketPrice(EvalContext ctx)
    {
        var key = Ctx.MarketKey;
        if ((ctx.Trade?.MarketKey ?? ctx.Quote?.MarketKey ?? ctx.Bar.CandleSeries.MarketKey) == key)
        {
            return ctx.Last;
        }

        decimal? price = null;
        UnixNanos time = default;
        // A forming or future observation at the head must not mask a prior close.
        // Use indexed reads so an ordinary current head needs no history allocation.
        for (int i = 0; Services.Cache.TradeTick(key, i) is { } trade; i++)
        {
            if (trade.EventTime > ctx.EventTime) { continue; }
            price = trade.Price.Value;
            time = trade.EventTime;
            break;
        }

        for (int i = 0; Services.Cache.QuoteTick(key, i) is { } quote; i++)
        {
            if (quote.EventTime > ctx.EventTime) { continue; }
            if (price is null || quote.EventTime > time)
            {
                price = BarMath.Midpoint(quote.Bid.Value, quote.Ask.Value);
                time = quote.EventTime;
            }

            break;
        }

        foreach (var series in Services.Cache.CandleSeriesDefinitions(key))
        {
            for (int i = 0; Services.Cache.Bar(series, i) is { } bar; i++)
            {
                if (bar.IsRevision || bar.EventTime > ctx.EventTime) { continue; }
                if (price is null || bar.EventTime > time)
                {
                    price = bar.Close.Value;
                    time = bar.EventTime;
                }

                break;
            }
        }

        return price;
    }

    public abstract void Evaluate(EvalContext ctx);

    /// <summary>Called instead of <see cref="Evaluate"/> for an action node on a warm-up bar: remember the trigger, do nothing.</summary>
    public virtual void Prime(EvalContext ctx)
    {
    }

    protected static string F(decimal value) => value.ToString("0.########", System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>Detects a rising edge on a boolean input, the standard trigger for actions and transitions.</summary>
internal sealed class Edge
{
    private bool _previous;

    public bool Rising(EvalContext ctx, string input)
    {
        bool level = ctx.Bool(input);
        return ctx.IsPulse(input) ? level : Rising(level);
    }

    public bool Rising(bool current)
    {
        bool rising = current && !_previous;
        _previous = current;
        return rising;
    }

    public bool Previous => _previous;

    public void Reset(bool previous = false) => _previous = previous;
}

/// <summary>An action's boolean edge is local to the time it is active. Each pulse is already an event.</summary>
internal abstract class TriggeredNode(NodeBuildContext ctx) : NodeBase(ctx), IPhaseAware
{
    private readonly Edge _edge = new();

    protected bool TriggerHigh
    {
        get => _edge.Previous;
        set => _edge.Reset(value);
    }

    protected bool Triggered(EvalContext frame) => _edge.Rising(frame, "trigger");

    public override void Prime(EvalContext frame) => Triggered(frame);

    public void OnPhaseEntered() => _edge.Reset();

    public void OnPhaseExited() => _edge.Reset();
}

/// <summary>Bounded history of decimals with the newest last; a thin wrapper over the engine's rolling window.</summary>
internal sealed class History
{
    private readonly RollingWindow _window;

    public History(int capacity)
    {
        _window = new RollingWindow(Math.Max(1, capacity));
    }

    public int Count => _window.Count;

    public bool IsFull => _window.IsFull;

    public decimal Latest => _window.Latest;

    public decimal Oldest => _window.Oldest;

    public void Add(decimal value) => _window.Add(value);

    /// <summary>Value <paramref name="back"/> bars ago (0 = latest).</summary>
    public decimal Back(int back) => _window[Math.Max(0, _window.Count - 1 - back)];

    public decimal Max() => _window.Max();

    public decimal Min() => _window.Min();

    public decimal Average => _window.Average;

    public decimal StandardDeviation() => _window.StandardDeviation();

    public decimal this[int index] => _window[index];

    public void Clear() => _window.Clear();
}

internal static class BarMath
{
    public static decimal Midpoint(decimal bid, decimal ask)
    {
        try { return (bid + ask) / 2m; }
        catch (OverflowException) { return bid + (ask - bid) / 2m; }
    }

    public static decimal Typical(Bar bar)
    {
        decimal high = bar.High.Value, low = bar.Low.Value, close = bar.Close.Value;
        try { return (high + low + close) / 3m; }
        catch (OverflowException)
        {
            if (high == low && low == close) { return high; }
            return high / 3m + low / 3m + close / 3m;
        }
    }

    public static decimal Range(Bar bar) => bar.High.Value - bar.Low.Value;

    public static decimal Body(Bar bar) => Math.Abs(bar.Close.Value - bar.Open.Value);

    public static bool IsUp(Bar bar) => bar.Close.Value >= bar.Open.Value;

    public static DateTimeOffset Time(Bar bar) => bar.EventTime.ToDateTimeOffset();

    // A close-stamped candle ends immediately before its timestamp for session membership.
    public static DateTimeOffset SessionTime(Bar bar) =>
        (bar.CandleSeries.Spec.IsTimeAggregated ? bar.EventTime.AddNanos(-1) : bar.EventTime).ToDateTimeOffset();
}

internal static class Sizing
{
    /// <summary>
    /// Computes an order quantity from the whole sizing parameter: the mode and its number, and the ceiling that no
    /// mode may take an order past. Notional limits are in quote currency. Risk budgets pay for the loss at the
    /// stop in settlement currency. Returns null when the inputs cannot produce a positive
    /// quantity, which includes a ceiling that leaves less than the instrument's minimum.
    /// <para>
    /// The ceiling exists because a mode says how to size and cannot say how much of the account may be in one order.
    /// riskPercent is the case that needs it: the nearer the stop, the larger the position it buys, so "risk one
    /// percent" with a stop a tenth of a percent away is the whole account. maxNotional and maxPercentOfBalance are
    /// read after the mode has worked its number out, and the smaller of them wins. Both are zero by default, which
    /// is no ceiling at all - a document written before they existed sizes exactly as it did.
    /// </para>
    /// </summary>
    public static Quantity? Compute(IStrategyServices services, Instrument instrument, NodeParams sizing, decimal entryPrice, decimal? stopPrice, Action<string>? onCapped = null,
        OrderSide? side = null, bool reduceOnly = false)
    {
        ArgumentNullException.ThrowIfNull(sizing);
        string mode = sizing.Str("mode", "fixed");
        decimal value = sizing.Dec("value", 1m);
        decimal multiplier = instrument.Multiplier.Value;
        if (entryPrice <= 0m || multiplier <= 0m)
        {
            return null;
        }

        decimal unitCost = instrument.IsInverse ? multiplier : entryPrice * multiplier;
        decimal settlementCost = instrument.IsInverse ? multiplier / entryPrice : unitCost;
        if (settlementCost == 0m)
        {
            return null;
        }

        decimal raw;
        switch (mode)
        {
            case "fixed":
                raw = value;
                break;
            case "notional":
                raw = value / unitCost;
                break;
            case "percentOfBalance":
                {
                    decimal? balance = FreeBalance(services, instrument);
                    raw = balance is null ? 0m : Percentage(balance.Value, value) / settlementCost;
                    break;
                }

            case "riskPercent":
                {
                    decimal? balance = FreeBalance(services, instrument);
                    if (balance is null || stopPrice is null or <= 0m)
                    {
                        return null;
                    }

                    decimal distance = Math.Abs(entryPrice - stopPrice.Value) * multiplier;
                    if (instrument.IsInverse)
                    {
                        distance = distance / entryPrice / stopPrice.Value;
                    }

                    raw = distance <= 0m ? 0m : Percentage(balance.Value, value) / distance;
                    break;
                }

            default:
                raw = value;
                break;
        }

        if (raw <= 0m)
        {
            return null;
        }

        if (Ceiling(services, instrument, sizing, unitCost, settlementCost) is { } ceiling && raw > ceiling)
        {
            onCapped?.Invoke($"sizing capped: {mode} asked for {instrument.MakeQuantity(raw)}, the ceiling allows {instrument.MakeQuantity(ceiling)}");
            raw = ceiling;
        }

        if (instrument.MaxQuantity is { } max && raw > max.Value)
        {
            raw = max.Value;
        }
        if (instrument.MaxNotional is { } cap)
        {
            if (cap.Currency.Equals(instrument.QuoteCurrency)) { raw = Math.Min(raw, cap.Amount / unitCost); }
            else if (cap.Currency.Equals(instrument.SettlementCurrency)) { raw = Math.Min(raw, cap.Amount / settlementCost); }
            else { return null; }

            // Venue rounding may round up to the nearest lot. Never round past a hard ceiling.
            decimal step = instrument.SizeIncrement.Value;
            raw = decimal.Floor(raw / step) * step;
        }

        raw = Affordable(services, instrument, entryPrice, settlementCost, raw, side, reduceOnly);
        Quantity quantity = instrument.MakeQuantity(raw);
        if (quantity.Value <= 0m || (instrument.MinQuantity is { } min && quantity.Value < min.Value))
        {
            return null;
        }

        return quantity;
    }

    /// <summary>
    /// The most this order may be, in base units, or null when nothing was asked for. Two ceilings may be set and the
    /// smaller one holds: an amount in the quote currency, and a share of the free quote balance.
    /// </summary>
    private static decimal? Ceiling(IStrategyServices services, Instrument instrument, NodeParams sizing, decimal unitCost, decimal settlementCost)
    {
        if (unitCost <= 0m)
        {
            return null;
        }

        decimal? ceiling = null;
        if (sizing.DecOrNull("maxNotional") is { } notional && notional > 0m)
        {
            ceiling = notional / unitCost;
        }

        if (sizing.DecOrNull("maxPercentOfBalance") is { } percent && percent > 0m)
        {
            if (FreeBalance(services, instrument) is not { } balance)
            {
                return 0m;
            }

            decimal byBalance = Percentage(Math.Max(0m, balance), percent) / settlementCost;
            ceiling = ceiling is { } already ? Math.Min(already, byBalance) : byBalance;
        }

        return ceiling;
    }

    /// <summary>
    /// A little of the free balance left unspent, so that a fill's commission does not take the account past what it
    /// has. A size computed to the last unit of the balance is a size the venue rejects.
    /// </summary>
    private const decimal FeeHeadroom = 0.995m;

    private static decimal Affordable(IStrategyServices services, Instrument instrument, decimal price,
        decimal settlementCost, decimal requested, OrderSide? side, bool reduceOnly)
    {
        Account? account = services.Cache.AccountForVenue(instrument.Venue);
        if (account is null)
        {
            return requested;
        }

        if (account is CashAccount && side == OrderSide.Sell && instrument.BaseCurrency is { } asset)
        {
            return Math.Min(requested, (account.BalanceFree(asset)?.Amount ?? 0m) / instrument.Multiplier.Value);
        }

        decimal budget = Math.Max(0m, FreeBalance(services, instrument) ?? 0m) * FeeHeadroom;
        if (account is not MarginAccount margin)
        {
            return Math.Min(requested, budget / settlementCost);
        }

        decimal closing = 0m;
        if (side.HasValue)
        {
            decimal net = services.Cache.PositionsOpen(marketKey: instrument.Id, strategyId: services.StrategyId)
                .Sum(position => position.SignedQuantity);
            closing = Math.Max(0m, side == OrderSide.Sell ? net : -net);
            if (reduceOnly || requested <= closing || budget <= 0m)
            {
                return Math.Min(closing, requested);
            }
        }

        if (margin.MarginModel is RateMarginModel)
        {
            decimal rate = instrument.InitialMarginRate(margin.Leverage(instrument.Id));
            return Math.Min(requested, closing + (budget / rate / settlementCost));
        }

        // Tier thresholds can change the charge on the entire opening quantity. Test whole lots
        // against the account's own model, keeping the closing portion out of the charge.
        decimal step = instrument.SizeIncrement.Value;
        Price entry = instrument.MakePrice(price);
        // The policy reprices the whole same-side book at the tier reached by
        // this order. Existing margin is already locked, so charge only the delta.
        decimal held = 0m, basis = 0m;
        if (margin.MarginModel is TieredMarginModel && side is { } direction)
        {
            foreach (Position position in services.Cache.PositionsOpen(marketKey: instrument.Id))
            {
                if (position.AccountId != margin.Id || position.IsOppositeSide(direction)) { continue; }
                held += position.Quantity.Value;
                basis += position.Quantity.Value * (instrument.IsInverse ? 1m / position.AvgPxOpen : position.AvgPxOpen);
            }
        }

        decimal Requirement(decimal quantity, decimal value) => margin.CalculateInitialMargin(instrument,
            new Quantity(quantity, instrument.SizePrecision), Price.FromDecimal(instrument.IsInverse ? quantity / value : value / quantity)).Amount;
        decimal locked = held > 0m ? Requirement(held, basis) : 0m;
        decimal low = 0m;
        decimal high = decimal.Floor((requested - closing) / step);
        while (low < high)
        {
            decimal lots = low + decimal.Ceiling((high - low) / 2m);
            decimal quantity = lots * step;
            decimal cost = held == 0m
                ? margin.CalculateInitialMargin(instrument, instrument.MakeQuantity(quantity), entry).Amount
                : Requirement(held + quantity, basis + quantity * (instrument.IsInverse ? 1m / entry.Value : entry.Value)) - locked;
            if (cost <= budget)
            {
                low = lots;
            }
            else
            {
                high = lots - 1m;
            }
        }

        return closing + (low * step);
    }

    internal static decimal Percentage(decimal balance, decimal percent)
    {
        // Preserve the usual rounding order, scaling first only if the product is too large.
        try { return balance * percent / 100m; }
        catch (OverflowException) { return balance / 100m * percent; }
    }

    public static decimal? FreeBalance(IStrategyServices services, Instrument instrument)
    {
        Core.Model.Accounts.Account? account = services.Cache.AccountForVenue(instrument.Venue);
        if (account is null)
        {
            return null;
        }

        Money? free = account.BalanceFree(account is MarginAccount ? instrument.SettlementCurrency : instrument.QuoteCurrency);
        return free?.Amount;
    }
}
