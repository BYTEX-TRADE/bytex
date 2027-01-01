using System.Globalization;
using Bytex.Core.Model;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Microsoft.Extensions.Logging;

namespace Abstradeapi.AlgoGuard;

public sealed record PacedExecutionScheduleConfig : OrderScheduleConfig
{
    public PacedExecutionScheduleConfig() => OrderScheduleId = PacedExecutionSchedule.DefaultOrderScheduleId;

    /// <summary>How long an order is worked over, unless the order itself says otherwise.</summary>
    public TimeSpan Horizon { get; init; } = TimeSpan.FromMinutes(3);

    /// <summary>How often a slice goes out inside the horizon, unless the order itself says otherwise.</summary>
    public TimeSpan Interval { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Most adverse slippage, in basis points between the arrival price captured when the instruction arrived and the
    /// filled volume-weighted average, before the remaining slices are pulled. Zero disables the breaker.
    /// </summary>
    public decimal MaxSlippageBps { get; init; } = 20m;
}

/// <summary>
/// Works a parent order in equal slices at a steady pace, and stops working it the moment the price it is getting is
/// too far from the price it arrived at. The slices are the same idea as <see cref="TwapSchedule"/>; what is new is the
/// circuit breaker: every slice fill is measured against the arrival price and the rest of the order is cancelled when
/// the filled volume-weighted average has drifted more than the configured tolerance. A runaway price therefore costs
/// one slice, not the whole order.
/// </summary>
public sealed class PacedExecutionSchedule : OrderSchedule
{
    public static readonly OrderScheduleId DefaultOrderScheduleId = new("PACED");

    public const string HorizonParam = "horizon";
    public const string IntervalParam = "interval";
    public const string MaxSlippageParam = "max_slippage_bps";

    /// <summary>Published with the adverse slippage in basis points when the breaker halts an order.</summary>
    public const string HaltedSignal = "algo-guard.halted";

    private readonly Dictionary<ClientOrderId, Plan> _working = new(EqualityComparer<ClientOrderId>.Default);

    public PacedExecutionSchedule(PacedExecutionScheduleConfig? config = null)
        : base(config ?? new PacedExecutionScheduleConfig())
    {
        Config = (PacedExecutionScheduleConfig)base.Config;
    }

    public new PacedExecutionScheduleConfig Config { get; }

    /// <summary>The orders being worked in slices at this moment.</summary>
    public IReadOnlyCollection<ClientOrderId> Working => _working.Keys;

    /// <summary>How many times the breaker has pulled the rest of an order.</summary>
    public int Halts { get; private set; }

    protected override void OnStop()
    {
        foreach (ClientOrderId id in _working.Keys.ToList())
        {
            CancelTimer(TimerFor(id));
        }

        _working.Clear();
    }

    protected override void OnOrder(Order order)
    {
        if (order.Type is not (OrderType.Market or OrderType.Limit))
        {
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

        decimal arrival = ArrivalPrice(order.MarketKey);
        if (arrival <= 0m)
        {
            Log.LogError("{Algorithm} cannot work {ClientOrderId}: no arrival price for {MarketKey}; cancelling it", OrderScheduleId, order.ClientOrderId, order.MarketKey);
            CancelOrder(order);
            return;
        }

        TimeSpan horizon = Span(order, HorizonParam) ?? Config.Horizon;
        TimeSpan interval = Span(order, IntervalParam) ?? Config.Interval;
        decimal maxSlippageBps = Number(order, MaxSlippageParam) ?? Config.MaxSlippageBps;
        if (horizon <= TimeSpan.Zero || interval <= TimeSpan.Zero)
        {
            Log.LogError("{Algorithm} cannot work {ClientOrderId} over a horizon of {Horizon} every {Interval}; cancelling it", OrderScheduleId, order.ClientOrderId, horizon, interval);
            CancelOrder(order);
            return;
        }

        Plan working = Plan.Create(order, instrument, horizon, interval, arrival, maxSlippageBps);
        _working[order.ClientOrderId] = working;
        Log.LogInformation(
            "{Algorithm} working {ClientOrderId} from {Arrival}: {Quantity} in {Slices} of {Slice} every {Interval} over {Horizon}, breaker at {MaxSlippage} bps",
            OrderScheduleId, order.ClientOrderId, arrival, order.Quantity, working.Slices, working.Slice, interval, horizon, maxSlippageBps);

        Send(order, working);
        if (working.Left > 0 && _working.ContainsKey(order.ClientOrderId))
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
        Order? order = Cache.Order(e.ClientOrderId);
        if (order is null)
        {
            return;
        }

        ClientOrderId root = order.ExecSpawnId ?? order.ClientOrderId;
        if (!_working.TryGetValue(root, out Plan? working))
        {
            return;
        }

        // The instruction itself was taken back: nothing more is worked for it.
        if (order.ExecSpawnId is null && order.IsClosed)
        {
            Stop(root, "the order it was working is " + order.Status.ToString().ToLowerInvariant());
            return;
        }

        if (e is not OrderFilled fill || order.ExecSpawnId is null)
        {
            return;
        }

        working.FilledQuantity += fill.LastQty.Value;
        working.FilledNotional += fill.LastQty.Value * fill.LastPx.Value;
        if (working.FilledQuantity <= 0m)
        {
            return;
        }

        decimal average = working.FilledNotional / working.FilledQuantity;
        decimal adverse = order.Side == OrderSide.Buy ? average - working.Arrival : working.Arrival - average;
        working.SlippageBps = adverse / working.Arrival * 10_000m;
        if (working.MaxSlippageBps > 0m && working.SlippageBps > working.MaxSlippageBps)
        {
            Halt(root, working);
        }
    }

    private void Continue(ClientOrderId parentId)
    {
        if (!_working.TryGetValue(parentId, out Plan? working))
        {
            return;
        }

        if (Cache.Order(parentId) is not { } parent || parent.IsClosed)
        {
            Stop(parentId, "the order it was working is gone");
            return;
        }

        Send(parent, working);
        if (working.Left <= 0)
        {
            Stop(parentId, "every slice has gone out");
        }
    }

    private void Send(Order parent, Plan working)
    {
        Quantity quantity = working.Next();
        if (quantity.Value <= 0m)
        {
            return;
        }

        Order slice = parent.Type == OrderType.Market
            ? SpawnMarket(parent, quantity, parent.TimeInForce == TimeInForce.Day ? TimeInForce.Gtc : parent.TimeInForce, parent.IsReduceOnly, tags: ["PACED_SLICE"])
            : SpawnLimit(parent, quantity, parent.Price!.Value, parent.TimeInForce, parent.ExpireTime, parent.IsPostOnly, parent.IsReduceOnly, tags: ["PACED_SLICE"]);

        SubmitOrder(slice, Cache.PositionIdFor(parent.ClientOrderId));
    }

    private void Halt(ClientOrderId parentId, Plan working)
    {
        if (!_working.Remove(parentId))
        {
            return;
        }

        Halts++;
        CancelTimer(TimerFor(parentId));
        Log.LogWarning(
            "{Algorithm} breaker tripped on {ClientOrderId}: filled average is {Slippage} bps from arrival {Arrival} after {Filled} of {Total}; pulling the rest",
            OrderScheduleId, parentId, decimal.Round(working.SlippageBps, 2), working.Arrival, working.FilledQuantity, working.Total);
        PublishSignal(HaltedSignal, decimal.Round(working.SlippageBps, 4));
        if (Cache.Order(parentId) is { IsClosed: false } parent)
        {
            CancelOrder(parent);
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

    private decimal ArrivalPrice(MarketKey marketKey)
    {
        foreach (PriceType type in (PriceType[]) [PriceType.Mid, PriceType.Last, PriceType.Bid, PriceType.Ask])
        {
            if (Cache.Price(marketKey, type) is { Value: > 0m } price)
            {
                return price.Value;
            }
        }

        return 0m;
    }

    private static string TimerFor(ClientOrderId parentId) => "paced-" + parentId.Value;

    private static TimeSpan? Span(Order order, string key) =>
        order.OrderScheduleParams is { } p && p.TryGetValue(key, out string? text) &&
        TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out TimeSpan span)
            ? span
            : null;

    private static decimal? Number(Order order, string key) =>
        order.OrderScheduleParams is { } p && p.TryGetValue(key, out string? text) &&
        decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal value)
            ? value
            : null;

    /// <summary>The plan for one order: equal slices whose total is the order exactly, and what the breaker has seen.</summary>
    private sealed class Plan
    {
        private Plan(Order order, Instrument instrument, decimal arrival, decimal maxSlippageBps)
        {
            Side = order.Side;
            Arrival = arrival;
            MaxSlippageBps = maxSlippageBps;
            Total = order.Quantity.Value;
            Remaining = Total;
            Step = instrument.SizeIncrement.Value;
            Precision = order.IsQuoteQuantity ? order.Quantity.Precision : instrument.SizePrecision;
        }

        public OrderSide Side { get; }

        public decimal Arrival { get; }

        public decimal MaxSlippageBps { get; }

        public decimal Total { get; }

        public decimal Remaining { get; set; }

        public decimal Step { get; }

        public byte Precision { get; }

        public int Slices { get; private set; }

        public Quantity Slice { get; private set; }

        public int Left { get; private set; }

        public int Extras { get; private set; }

        public decimal FilledQuantity { get; set; }

        public decimal FilledNotional { get; set; }

        public decimal SlippageBps { get; set; }

        public static Plan Create(Order order, Instrument instrument, TimeSpan horizon, TimeSpan interval, decimal arrival, decimal maxSlippageBps)
        {
            Plan working = new(order, instrument, arrival, maxSlippageBps);
            decimal total = working.Total;
            decimal step = working.Step;
            decimal minimum = (order.IsQuoteQuantity ? instrument.MinNotional?.Amount : instrument.MinQuantity?.Value) ?? step;
            decimal minimumLots = Math.Max(1m, decimal.Ceiling(minimum / step));
            decimal lots = decimal.Floor(total / step);
            decimal intervals = decimal.Ceiling(horizon.Ticks / (decimal)interval.Ticks);
            int count = (int)Math.Clamp(Math.Min(intervals, decimal.Floor(lots / minimumLots)), 1m, int.MaxValue);
            if (count == 1 || total % step != 0m)
            {
                working.Slices = 1;
                working.Slice = order.Quantity;
                working.Left = 1;
                return working;
            }

            decimal even = decimal.Floor(lots / count);
            working.Slices = count;
            working.Slice = new Quantity(even * step, working.Precision);
            working.Left = count;
            working.Extras = (int)(lots % count);
            return working;
        }

        public Quantity Next()
        {
            if (Left == 0)
            {
                return new Quantity(0m, Precision);
            }

            decimal size = Slice.Value;
            if (Extras > 0)
            {
                size += Step;
                Extras--;
            }

            Left--;
            Remaining -= size;
            return new Quantity(size, Precision);
        }
    }
}
