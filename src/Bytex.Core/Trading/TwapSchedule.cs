using System.Globalization;
using Bytex.Core.Model;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Microsoft.Extensions.Logging;

namespace Bytex.Core.Trading;

public sealed record TwapScheduleConfig : OrderScheduleConfig
{
    public TwapScheduleConfig() => OrderScheduleId = TwapSchedule.DefaultOrderScheduleId;

    /// <summary>How long an order is worked over, unless the order itself says otherwise.</summary>
    public TimeSpan Horizon { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>How often a slice goes out inside the horizon, unless the order itself says otherwise.</summary>
    public TimeSpan Interval { get; init; } = TimeSpan.FromMinutes(1);
}

/// <summary>
/// Works one order as many equal ones at an even pace: the time-weighted average price. A size that would move the
/// market if it went out at once goes out in slices instead, a slice every interval until the horizon is up, so what
/// it pays is the average of the prices over that stretch rather than whatever the book held at one moment.
/// <para>
/// The parent order is the instruction and never reaches a venue; the slices are the orders. Each carries the parent's
/// id as its <see cref="Order.ExecSpawnId"/>, so <c>cache.OrdersForExecSpawn(parent)</c> is the whole picture: what has
/// gone out, what filled, and at what average. A slice is a market order when the parent is a market order, and a
/// limit order at the parent's price when the parent is a limit order - the pace is this algorithm's business, and the
/// price it is willing to pay stays the order's own.
/// </para>
/// <para>
/// The horizon and the interval come from the configuration, and an order may carry its own in
/// <see cref="Order.OrderScheduleParams"/> under <c>horizon</c> and <c>interval</c>, written the way a time span is
/// written: <c>"00:05:00"</c>.
/// </para>
/// </summary>
public sealed class TwapSchedule : OrderSchedule
{
    /// <summary>
    /// The id this algorithm answers to unless a host names its own, and the id anything asking for a paced order
    /// names: a strategy document says <c>twap</c> and means this.
    /// </summary>
    public static readonly OrderScheduleId DefaultOrderScheduleId = new("TWAP");

    /// <summary>What an order writes in its own parameters to work at its own pace.</summary>
    public const string HorizonParam = "horizon";

    /// <inheritdoc cref="HorizonParam"/>
    public const string IntervalParam = "interval";

    private readonly Dictionary<ClientOrderId, Slicing> _working = new(EqualityComparer<ClientOrderId>.Default);

    public TwapSchedule(TwapScheduleConfig? config = null)
        : base(config ?? new TwapScheduleConfig())
    {
        Config = (TwapScheduleConfig)base.Config;
    }

    public new TwapScheduleConfig Config { get; }

    /// <summary>The orders being worked in slices at this moment.</summary>
    public IReadOnlyCollection<ClientOrderId> Working => _working.Keys;

    internal override void ResetOwnedState()
    {
        foreach (var id in _working.Keys)
        {
            CancelTimer(TimerFor(id));
        }

        _working.Clear();
        base.ResetOwnedState();
    }

    internal override void StopOwnedState()
    {
        foreach (ClientOrderId id in _working.Keys.ToArray())
        {
            if (Cache.Order(id) is { IsClosed: false } parent) { CancelOrder(parent); }
            Stop(id, "the schedule stopped");
        }
        base.StopOwnedState();
    }

    protected override void OnOrder(Order order)
    {
        if (order.Type is not (OrderType.Market or OrderType.Limit))
        {
            // Nothing is sent and the instruction does not sit there looking alive: a strategy that asked for a paced
            // order and got nothing would find out at the wrong time, and a size worked as something else is not what
            // it asked for either.
            Log.LogError("{Algorithm} cannot work a {Type} order in slices; cancelling {ClientOrderId}", OrderScheduleId, order.Type, order.ClientOrderId);
            CancelOrder(order);
            return;
        }

        if (Cache.Instrument(order.MarketKey) is not { } instrument)
        {
            Log.LogError("{Algorithm} cannot work {ClientOrderId}: {MarketKey} is not in the cache; cancelling it", OrderScheduleId, order.ClientOrderId, order.MarketKey);
            CancelOrder(order);
            return;
        }

        TimeSpan horizon = Span(order, HorizonParam) ?? Config.Horizon;
        TimeSpan interval = Span(order, IntervalParam) ?? Config.Interval;
        if (horizon <= TimeSpan.Zero || interval <= TimeSpan.Zero)
        {
            Log.LogError("{Algorithm} cannot work {ClientOrderId} over a horizon of {Horizon} every {Interval}; cancelling it", OrderScheduleId, order.ClientOrderId, horizon, interval);
            CancelOrder(order);
            return;
        }

        Slicing slicing = Slicing.For(order, instrument, horizon, interval);
        _working[order.ClientOrderId] = slicing;
        Log.LogInformation(
            "{Algorithm} working {ClientOrderId}: {Quantity} in {Slices} of {Slice} every {Interval} over {Horizon}",
            OrderScheduleId, order.ClientOrderId, order.Quantity, slicing.Slices, slicing.Slice, interval, horizon);

        // The first slice goes now: a horizon that began with a wait would end one interval late, and the pace is what
        // the instruction was about.
        Send(order, slicing);
        if (slicing.Remaining > 0 && _working.ContainsKey(order.ClientOrderId))
        {
            SetTimer(TimerFor(order.ClientOrderId), interval, callback: _ => Continue(order.ClientOrderId));
        }
        else
        {
            _working.Remove(order.ClientOrderId);
        }
    }

    protected override void OnOrderEvent(OrderEvent e)
    {
        // The instruction was taken back, or it could not be taken at all: nothing more is worked for it.
        if (Cache.Order(e.ClientOrderId) is { IsClosed: true, ExecSpawnId: null } parent)
        {
            Stop(parent.ClientOrderId, "the parent is " + parent.Status.ToString().ToLowerInvariant());
            if (e is OrderCanceled or OrderExpired)
            {
                foreach (Order child in Cache.OrdersForExecSpawn(parent.ClientOrderId).Where(child => !child.IsClosed && child.Status != OrderStatus.PendingCancel).ToArray())
                {
                    CancelOrder(child);
                }
            }
        }
    }

    private void Continue(ClientOrderId parentId)
    {
        if (!_working.TryGetValue(parentId, out Slicing? slicing))
        {
            return;
        }

        if (Cache.Order(parentId) is not { } parent || parent.IsClosed)
        {
            Stop(parentId, "the order it was working is gone");
            return;
        }

        Send(parent, slicing);
        if (slicing.Remaining <= 0)
        {
            Stop(parentId, "every slice has gone out");
        }
    }

    private void Send(Order parent, Slicing slicing)
    {
        if (parent.TimeInForce == TimeInForce.Gtd && parent.ExpireTime is { } deadline && Clock.Timestamp >= deadline)
        {
            Stop(parent.ClientOrderId, "the parent reached its deadline");
            CancelOrder(parent);
            return;
        }

        Quantity quantity = slicing.Next();
        if (quantity.Value <= 0m)
        {
            return;
        }

        Order slice = parent.Type == OrderType.Market
            ? SpawnMarket(parent, quantity, parent.TimeInForce, parent.IsReduceOnly)
            : SpawnLimit(parent, quantity, parent.Price!.Value, parent.TimeInForce, parent.ExpireTime, parent.IsPostOnly, parent.IsReduceOnly);

        SubmitOrder(slice, Cache.PositionIdFor(parent.ClientOrderId));
        if (slice.Status == OrderStatus.Denied && slicing.Remaining > 0)
        {
            // The first slices can be larger by one lot. Do not silently trade
            // the tail of a plan after local risk checks denied a larger slice.
            Stop(parent.ClientOrderId, "a slice was denied by order policy");
            // Once any slice went out, the worked-order tracker must still collect
            // its fills through the normal deadline, including late arrivals.
            if (!parent.IsClosed && slicing.Remaining + quantity.Value == parent.Quantity.Value)
            {
                CancelOrder(parent);
            }
        }
    }

    private void Stop(ClientOrderId parentId, string why)
    {
        if (_working.Remove(parentId))
        {
            CancelTimer(TimerFor(parentId));
            Log.LogInformation("{Algorithm} stopped working {ClientOrderId}: {Why}", OrderScheduleId, parentId, why);
        }
    }

    private static string TimerFor(ClientOrderId parentId) => "twap-" + parentId.Value;

    /// <summary>A time span the order carries for itself, or null when it leaves the pace to the configuration.</summary>
    private static TimeSpan? Span(Order order, string key) =>
        order.OrderScheduleParams is { } p && p.TryGetValue(key, out string? text)
            ? TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out TimeSpan span) ? span : TimeSpan.Zero
            : null;

    /// <summary>
    /// Divide the full size into tradable lots and distribute the remainder over distinct slices.
    /// </summary>
    private sealed class Slicing
    {
        private readonly decimal _increment;
        private int _left;
        private int _extras;

        private Slicing(int slices, Quantity slice, decimal total, decimal increment, int extras)
        {
            Slices = _left = slices;
            Slice = slice;
            Remaining = total;
            _increment = increment;
            _extras = extras;
        }

        public int Slices { get; }

        public Quantity Slice { get; }

        public decimal Remaining { get; private set; }

        public static Slicing For(Order order, Instrument instrument, TimeSpan horizon, TimeSpan interval)
        {
            decimal total = order.Quantity.Value;
            byte precision = order.IsQuoteQuantity ? order.Quantity.Precision : instrument.SizePrecision;
            decimal step = instrument.SizeIncrement.Value;
            if (order.IsQuoteQuantity)
            {
                step = instrument.IsInverse ? instrument.SizeIncrement.Value * instrument.Multiplier.Value :
                    new decimal(1, 0, 0, false, precision);
                precision = Math.Max(precision, Price.InferPrecision(step));
            }

            decimal minimum = (order.IsQuoteQuantity ? instrument.MinNotional?.Amount : instrument.MinQuantity?.Value) ?? step;
            decimal minimumLots = Math.Max(1m, decimal.Ceiling(minimum / step));
            if (!order.IsQuoteQuantity && order.Price is { Value: > 0m } limit &&
                instrument.MinNotional is { } notional && notional.Currency == instrument.QuoteCurrency)
            {
                decimal perLot = step * instrument.Multiplier.Value * (instrument.IsInverse ? 1m : limit.Value);
                if (perLot > 0m) { minimumLots = Math.Max(minimumLots, decimal.Ceiling(notional.Amount / perLot)); }
            }
            decimal lots = decimal.Floor(total / step);
            decimal intervals = decimal.Ceiling(horizon.Ticks / (decimal)interval.Ticks);
            int count = (int)Math.Clamp(Math.Min(intervals, decimal.Floor(lots / minimumLots)), 1m, int.MaxValue);
            if (count == 1 || (total % step != 0m && !(order.IsQuoteQuantity && instrument.IsInverse)))
            {
                return new Slicing(1, order.Quantity, total, step, 0);
            }

            decimal even = decimal.Floor(lots / count);
            return new Slicing(count, new Quantity(even * step, precision), total, step, (int)(lots % count));
        }

        public Quantity Next()
        {
            if (_left == 0)
            {
                return new Quantity(0m, Slice.Precision);
            }

            decimal size = Slice.Value;
            if (_extras > 0)
            {
                size += _increment;
                _extras--;
            }

            if (_left == 1) { size = Remaining; }
            _left--;
            Remaining -= size;
            return new Quantity(size, Slice.Precision);
        }
    }
}
