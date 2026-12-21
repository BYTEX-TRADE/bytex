// SPDX-License-Identifier: Apache-2.0
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Bytex.Indicators;
using Microsoft.Extensions.Logging;

namespace Slx202.AdaptiveLiquidityTwap;

public sealed class AdaptiveLiquidityTwapStrategy : Strategy<TwapConfig>
{
    private const long Hour = UnixNanos.NanosPerHour;

    private sealed record Parent(long Start, OrderSide Side, decimal Quantity, decimal Arrival)
    {
        public decimal Filled { get; set; }
    }

    // A time slot has at most one working child. A cancel request is not a fill or an acknowledgment.
    private sealed record Slice(Parent Parent, long Start, decimal Release, Order Order)
    {
        public bool CancelRequested { get; set; }
    }

    private readonly CandleSeries _series;
    private readonly AverageTrueRange _fast;
    private readonly AverageTrueRange _slow;
    private readonly RollingWindow _volume;
    private CurrencyPair _pair = null!;
    private ExecutionCosts _costs = new();
    private Parent? _parent;
    private Slice? _working;
    private long _lastTime = -1;
    private decimal _close;
    private decimal _high;
    private bool _stopping;

    public AdaptiveLiquidityTwapStrategy(TwapConfig config) : base(config)
    {
        config.Validate();
        _series = new CandleSeries(config.Market, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));
        _fast = new AverageTrueRange(config.FastHours);
        _slow = new AverageTrueRange(config.SlowHours);
        _volume = new RollingWindow(config.VolumeHours);
    }

    protected override void OnStart()
    {
        _pair = Cache.Instrument(Config.Market) as CurrencyPair
            ?? throw new InvalidOperationException("Expected a spot currency pair.");
        if (_pair.QuoteCurrency != Currencies.USDT || _pair.Multiplier.Value != 1m || _pair.TakerFee < 0m ||
            Config.ParentQuantity % (_pair.SizeIncrement.Value * Config.Slices) != 0m)
        {
            throw new InvalidOperationException("Use a USDT pair and a whole number of lots per slice.");
        }

        _stopping = false;
        SubscribeBars(_series);
    }

    protected override void OnBar(Bar bar)
    {
        long time = bar.EventTime.Value;
        if (bar.CandleSeries != _series || bar.IsRevision || time <= _lastTime || time % Hour != 0 ||
            bar.Close.Value <= 0m || bar.High.Value < bar.Close.Value || bar.Low.Value > bar.Close.Value)
        {
            return;
        }

        if (_lastTime >= 0 && time - _lastTime != Hour)
        {
            _parent = null;
            ClearHistory();
        }

        _lastTime = time;
        _close = bar.Close.Value;
        _high = bar.High.Value;
        decimal previousMean = _volume.IsFull ? _volume.Average : 0m;
        _volume.Add(bar.Volume.Value);
        _fast.Update(bar);
        _slow.Update(bar);

        if (_working is { } active)
        {
            if (time > active.Start)
            {
                RequestCancel(active);
            }

            return;
        }

        if (Cache.OrdersInflight(strategyId: StrategyId).Count != 0 || Cache.OrdersOpenCount(strategyId: StrategyId) != 0)
        {
            return;
        }

        DateTimeOffset utc = bar.EventTime.ToDateTimeOffset();
        bool ready = _slow.IsInitialized && _slow.Value > 0m && previousMean > 0m;
        if (utc.Hour == Config.StartHourUtc)
        {
            // Demand is exogenous. Wednesday can unwind inventory even after a gap in the signal history.
            _parent = utc.DayOfWeek switch
            {
                DayOfWeek.Monday when ready && Held() == 0m => new Parent(time, OrderSide.Buy, Config.ParentQuantity, _close),
                DayOfWeek.Wednesday when Held() > 0m => new Parent(time, OrderSide.Sell, Held(), _close),
                _ => null,
            };
        }

        if (_parent is not { } parent)
        {
            return;
        }

        long elapsed = time - parent.Start;
        if (elapsed >= 2 * Hour * Config.Slices || parent.Filled >= parent.Quantity)
        {
            _parent = null;
            return;
        }

        if (elapsed % (2 * Hour) != 0)
        {
            return;
        }

        int slot = (int)(elapsed / (2 * Hour)) + 1;
        decimal due = _pair.MakeQuantity(parent.Quantity * slot / Config.Slices).Value - parent.Filled;
        decimal volumeRatio = previousMean > 0m ? bar.Volume.Value / previousMean : 0m;
        bool passive = Config.PassiveEnabled && ready && _fast.Value < Config.ShockRatio * _slow.Value &&
            volumeRatio >= Config.ThinVolumeRatio;
        Price? limit = null;
        if (passive)
        {
            decimal distance = Math.Max(_pair.PriceIncrement.Value,
                Config.PassiveAtr * _fast.Value * Math.Clamp(volumeRatio, 0.5m, 1.5m));
            decimal quote = _close + (parent.Side == OrderSide.Buy ? -distance : distance);
            if (quote >= _pair.PriceIncrement.Value)
            {
                limit = _pair.MakePrice(quote);
            }
        }

        SendChild(parent, time, _close, due, limit);
    }

    private decimal Held() => Cache.PositionsOpen(marketKey: Config.Market, strategyId: StrategyId)
        .Sum(p => p.SignedQuantity);

    private void SendChild(Parent parent, long start, decimal release, decimal due, Price? limit)
    {
        Account account = Cache.AccountForVenue(_pair.Venue)
            ?? throw new InvalidOperationException("A dedicated cash account is required.");
        if (account.Type != AccountType.Cash || _working is not null)
        {
            throw new InvalidOperationException("Expected a cash account and no live child.");
        }

        bool sell = parent.Side == OrderSide.Sell;
        decimal available = sell
            ? Math.Min(Held(), account.BalanceFree(_pair.BaseCurrency)?.Amount ?? 0m)
            : (account.BalanceFree(_pair.QuoteCurrency)?.Amount ?? 0m) / (_high * (1m + _pair.TakerFee));
        Quantity quantity = _pair.MakeQuantity(Math.Min(available, Math.Min(due, parent.Quantity - parent.Filled)));
        if (quantity.IsZero || quantity.Value < (_pair.MinQuantity?.Value ?? 0m) ||
            quantity.Value * (limit?.Value ?? _close) < (_pair.MinNotional?.Amount ?? 0m))
        {
            return;
        }

        Order order = limit is { } price
            ? OrderFactory.Limit(Config.Market, parent.Side, quantity, price, TimeInForce.Gtc, postOnly: true, reduceOnly: sell)
            : OrderFactory.Market(Config.Market, parent.Side, quantity, TimeInForce.Ioc, reduceOnly: sell);
        // Preserve the original slot benchmark on a replacement. The separate
        // FillReferencePrice will be the close at which the market child actually trades.
        order.SetSizingReferencePrice(release);
        _working = new Slice(parent, start, release, order);
        SubmitOrder(order);
    }

    private void RequestCancel(Slice child)
    {
        if (child.Order.Type == OrderType.Limit && child.Order.IsOpen && !child.Order.IsPending && !child.CancelRequested)
        {
            child.CancelRequested = true;
            CancelOrder(child.Order);
        }
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        if (_working is not { } child || e.ClientOrderId != child.Order.ClientOrderId ||
            e.Commission.Currency != Currencies.USDT)
        {
            throw new InvalidOperationException("Unexpected child fill or commission currency.");
        }

        child.Parent.Filled += e.LastQty.Value;
        if (child.Parent.Filled > child.Parent.Quantity)
        {
            throw new InvalidOperationException("Parent overfill.");
        }

        _costs.Add(e, child.Parent.Arrival, child.Release);
        if (child.Order.FilledQuantity == child.Order.Quantity)
        {
            _working = null;
        }
    }

    protected override void OnOrderCanceled(OrderCanceled e)
    {
        if (_working is not { } child || child.Order.ClientOrderId != e.ClientOrderId)
        {
            return;
        }

        _working = null;
        // The coordinator has applied all earlier fills to the order. Only the
        // unfilled amount may be crossed, and only within the original slot.
        if (!_stopping && child.CancelRequested && ReferenceEquals(child.Parent, _parent) &&
            _lastTime == child.Start + Hour && e.EventTime.Value < child.Start + 2 * Hour)
        {
            decimal remaining = child.Order.Quantity.Value - child.Order.FilledQuantity.Value;
            SendChild(child.Parent, child.Start, child.Release, remaining, null);
        }
    }

    protected override void OnOrderCancelRejected(OrderCancelRejected e)
    {
        if (_working is { } child && e.ClientOrderId == child.Order.ClientOrderId)
        {
            child.CancelRequested = false;
        }
    }

    protected override void OnOrderEvent(OrderEvent e)
    {
        if (e is OrderRejected or OrderDenied or OrderExpired &&
            _working is { } child && e.ClientOrderId == child.Order.ClientOrderId)
        {
            Log.LogWarning("Retiring {Child} on {Event}", e.ClientOrderId, e.GetType().Name);
            _working = null;
        }
    }

    protected override void OnStop()
    {
        _stopping = true;
        if (_working is { } child)
        {
            RequestCancel(child);
        }

        UnsubscribeBars(_series);
        _costs.Report(Log);
    }

    private void ClearHistory()
    {
        _fast.Reset();
        _slow.Reset();
        _volume.Clear();
    }

    protected override void OnReset()
    {
        base.OnReset();
        ClearHistory();
        _lastTime = -1;
        _close = _high = 0m;
        _parent = null;
        _working = null;
        _stopping = false;
        _costs = new ExecutionCosts();
    }
}
