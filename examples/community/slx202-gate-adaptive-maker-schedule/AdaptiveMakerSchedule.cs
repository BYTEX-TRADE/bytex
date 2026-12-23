using System.Text.Json;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Serialization;
using Bytex.Core.Trading;
using Bytex.Indicators;

namespace Slx202.Gate;

/// <summary>One resting child per parent. A replacement waits for the previous child's terminal event.</summary>
public sealed class AdaptiveMakerSchedule : OrderSchedule
{
    private const int AtrPeriod = 14;
    private readonly AdaptiveMakerScheduleConfig _settings;
    private Snapshot _state = new();

    private sealed class Snapshot
    {
        public Queue<Bar> Recent { get; init; } = new();
        public Dictionary<ClientOrderId, Work> Working { get; init; } = new();
    }

    private sealed class Work
    {
        public required UnixNanos StartBar { get; init; }
        public ClientOrderId? Child { get; set; }
        public bool Repricing { get; set; }
    }

    public AdaptiveMakerSchedule(AdaptiveMakerScheduleConfig config) : base(config)
    {
        if (config.OrderScheduleId != AdaptiveMakerScheduleConfig.ScheduleId ||
            config.HorizonBars is < 1 or > 4 || config.AtrFraction is <= 0 or > 1)
        {
            throw new ArgumentException("ADAPTIVE-MAKER requires 1–4 hourly bars and a positive ATR fraction up to 1.");
        }

        _settings = config;
    }

    public int WorkingCount => _state.Working.Count;

    protected override void OnStart() => SubscribeBars(GateAdaptiveMakerConfig.Series);

    protected override void OnStop() => UnsubscribeBars(GateAdaptiveMakerConfig.Series);

    protected override void OnReset() => _state = new();

    protected override void OnOrder(Order order)
    {
        if (order.MarketKey != GateAdaptiveMakerConfig.Market || order.Type != OrderType.Market ||
            order.IsQuoteQuantity || _state.Recent.Count == 0 || Cache.Instrument(order.MarketKey) is null)
        {
            CancelOrder(order);
            return;
        }

        // On a trading node the parent may arrive a few milliseconds after the close.
        var work = new Work { StartBar = _state.Recent.Last().EventTime };
        if (_state.Working.TryAdd(order.ClientOrderId, work))
        {
            Place(order, work);
        }
    }

    protected override void OnBar(Bar bar)
    {
        if (bar.IsRevision || (_state.Recent.Count > 0 && bar.EventTime <= _state.Recent.Last().EventTime))
        {
            return;
        }

        _state.Recent.Enqueue(bar);
        if (_state.Recent.Count > AtrPeriod)
        {
            _state.Recent.Dequeue();
        }

        // Synchronous cancel/fill callbacks can remove work during this loop.
        foreach (var (id, work) in _state.Working.ToArray())
        {
            if (Cache.Order(id) is not { IsClosed: false } parent)
            {
                Withdraw(id);
                continue;
            }

            if (bar.EventTime <= work.StartBar)
            {
                continue;
            }

            if (work.Child is { } childId)
            {
                Order child = Cache.Order(childId) ?? throw new InvalidOperationException($"Missing child {childId}.");
                if (child.Type == OrderType.Limit && !work.Repricing && !child.IsPending)
                {
                    work.Repricing = true;
                    CancelOrder(child);
                }
            }
            else
            {
                Place(parent, work);
            }
        }
    }

    protected override void OnOrderEvent(OrderEvent e)
    {
        if (Cache.Order(e.ClientOrderId) is not { } order)
        {
            return;
        }

        if (order.ExecSpawnId is not { } id)
        {
            if (order.IsClosed)
            {
                Withdraw(order.ClientOrderId);
            }
            return;
        }

        if (!_state.Working.TryGetValue(id, out Work? work) || work.Child != order.ClientOrderId)
        {
            return;
        }

        if (e is OrderCancelRejected)
        {
            work.Repricing = false;
        }

        // A partial fill still reserves its leaves. Read cumulative fills only after the child is terminal.
        if (!order.IsClosed)
        {
            return;
        }

        work.Child = null;
        bool replace = work.Repricing;
        work.Repricing = false;
        if (Cache.Order(id) is not { IsClosed: false } parent || Filled(id) >= parent.Quantity.Value)
        {
            _state.Working.Remove(id);
        }
        else if (order.Type == OrderType.Market)
        {
            // A failed sweep must not leave a zombie instruction or trigger recursive market retries.
            CancelOrder(parent);
        }
        else if (replace)
        {
            Place(parent, work);
        }
        // An unsolicited cancellation, denial or post-only rejection rolls into the next bar's target.
    }

    private void Withdraw(ClientOrderId id)
    {
        if (_state.Working.Remove(id, out Work? work) && work.Child is { } childId &&
            Cache.Order(childId) is { IsClosed: false } child && child.Status != OrderStatus.PendingCancel)
        {
            CancelOrder(child);
        }
    }

    private decimal Filled(ClientOrderId id) => Cache.OrdersForExecSpawn(id).Sum(o => o.FilledQuantity.Value);

    private void Place(Order primary, Work work)
    {
        Instrument instrument = Cache.Instrument(primary.MarketKey)!;
        Bar bar = _state.Recent.Last();
        int horizon = _settings.HorizonBars;
        long age = (bar.EventTime.Value - work.StartBar.Value) / UnixNanos.NanosPerHour;
        bool sweep = age >= horizon;
        decimal target = sweep ? primary.Quantity.Value : primary.Quantity.Value * (age + 1) / horizon;
        Quantity qty = instrument.MakeQuantity(target - Filled(primary.ClientOrderId));
        if (qty.Value < (instrument.MinQuantity ?? instrument.SizeIncrement).Value)
        {
            if (sweep)
            {
                CancelOrder(primary);
            }
            return;
        }

        Price price = default;
        if (!sweep)
        {
            // Rebuild the finite ATR window so a restored quote uses exactly the same inputs.
            var atr = new AverageTrueRange(AtrPeriod);
            foreach (Bar recent in _state.Recent)
            {
                atr.Update(recent);
            }
            decimal distance = Math.Max(instrument.PriceIncrement.Value, atr.Value * _settings.AtrFraction * (horizon - age) / horizon);
            price = instrument.MakePrice(bar.Close.Value + (primary.IsBuy ? -distance : distance));
        }

        Order child;
        do
        {
            // A newly loaded OrderSchedule starts its private suffix counter at zero. Skip cached ids.
            child = sweep
                ? SpawnMarket(primary, qty, reduceOnly: primary.IsReduceOnly)
                : SpawnLimit(primary, qty, price, TimeInForce.Gtc, postOnly: true, reduceOnly: primary.IsReduceOnly);
        }
        while (Cache.OrderExists(child.ClientOrderId));

        work.Child = child.ClientOrderId;
        SubmitOrder(child, Cache.PositionIdFor(primary.ClientOrderId));
    }

    protected override IDictionary<string, byte[]> OnSave() => new Dictionary<string, byte[]>
    {
        ["maker.v1"] = JsonSerializer.SerializeToUtf8Bytes(_state, BytexJson.Options),
    };

    protected override void OnLoad(IDictionary<string, byte[]> state) =>
        _state = JsonSerializer.Deserialize<Snapshot>(state["maker.v1"], BytexJson.Strict) ?? throw new JsonException("Missing maker state.");
}
