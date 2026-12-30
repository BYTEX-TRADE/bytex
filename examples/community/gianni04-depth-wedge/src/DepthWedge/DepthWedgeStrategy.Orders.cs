using Bytex.Core.Caching;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;

namespace DepthWedge;

public partial class DepthWedgeStrategy
{
    private Order? Pending() => _state.EntryId is { } id ? Cache.Order(new ClientOrderId(id)) : null;

    private void Enter(OrderBook book, int direction, long now, long pendingStart)
    {
        bool market = Config.EntryMode == "market";

        // A maker joins its own best; a taker is sized at the price it expects to pay.
        Price? touch = (direction > 0) == market ? book.BestAskPrice : book.BestBidPrice;
        if (touch is not { } best || book.BestBidPrice is null || book.BestAskPrice is null
            || Cache.Instrument(Config.MarketKey) is not Instrument instrument
            || Cache.AccountForVenue(Config.MarketKey.Venue)?.BalanceTotal(instrument.QuoteCurrency) is not { } equity
            || equity.Amount <= 0m)
        {
            return;
        }

        Price price = instrument.MakePrice(best.Value);
        Quantity quantity = instrument.MakeQuantity(Config.NotionalFraction * equity.Amount / price.Value, roundDown: true);
        if (quantity.IsZero || (instrument.MinQuantity is { } minimum && quantity.Value < minimum.Value))
        {
            return;
        }

        OrderSide side = direction > 0 ? OrderSide.Buy : OrderSide.Sell;
        Order order = market
            ? OrderFactory.Market(Config.MarketKey, side, quantity)
            : OrderFactory.Limit(Config.MarketKey, side, quantity, price, TimeInForce.Gtc, postOnly: true);
        _state.EntryId = order.ClientOrderId.Value;
        _state.EntryDirection = direction;
        _state.CancelReason = null;
        _state.PendingStart = pendingStart;
        _state.AheadAtJoin = null;
        _state.DepthAtJoin = 0m;
        _state.Counters.EntriesSubmitted++;
        SubmitOrder(order);
    }

    private void CancelEntry(string reason)
    {
        // A market entry completes on arrival: there is nothing to cancel.
        if (_state.CancelReason is not null || Pending() is not { IsClosed: false } order || order.Type == OrderType.Market)
        {
            return;
        }

        _state.CancelReason = reason;
        CancelOrder(order);
    }

    private void Exit(long now, string reason)
    {
        if (Cache.Instrument(Config.MarketKey) is not Instrument instrument)
        {
            return;
        }

        Quantity quantity = instrument.MakeQuantity(Math.Abs(_state.Position), roundDown: true);
        if (quantity.IsZero)
        {
            return;
        }

        MarketOrder order = OrderFactory.Market(Config.MarketKey, _state.Position > 0m ? OrderSide.Sell : OrderSide.Buy,
            quantity, reduceOnly: true, tags: ["exit:" + reason]);
        DepthWedgeCounters counters = _state.Counters;
        switch (reason)
        {
            case "stop": counters.ExitStop++; break;
            case "take": counters.ExitTake++; break;
            case "hold": counters.ExitHold++; break;
            case "opposite": counters.ExitOpposite++; break;
            case "clock": counters.ExitClock++; break;
            case "gap": counters.ExitGap++; break;
            default: counters.ExitRetries++; break;
        }

        _state.ExitId = order.ClientOrderId.Value;
        _state.Exiting = true;
        _state.ExitDecision = now;
        SubmitOrder(order);
    }

    private void OnGap()
    {
        long now = Clock.Timestamp.Value;
        _watchdogFired = true;
        CancelEntry("gap");
        if (_state.Position != 0m && _state.ExitId is null)
        {
            Exit(now, "gap");
        }
    }

    protected override void OnOrderAccepted(OrderAccepted e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (e.ClientOrderId.Value != _state.EntryId || Cache.OrderBook(Config.MarketKey) is not { } book)
        {
            return;
        }

        // Copied now: the book instance is updated in place.
        _state.AheadAtJoin = ((Cache)Cache).OwnOrders.SizeAheadAtJoin(e.ClientOrderId);
        _state.DepthAtJoin = TopDepth(book, _state.EntryDirection);
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (Cache.Order(e.ClientOrderId) is not { } order)
        {
            return;
        }

        decimal quantity = e.LastQty.Value;
        _state.Counters.Fills++;
        if (!order.IsReduceOnly)
        {
            if (_state.Position == 0m)
            {
                long time = e.EventTime.Value;
                EntriesOn(time);
                _state.EntriesToday++;
                _state.Counters.EntriesFilled++;
                _state.OpenedAt = time;
                _state.OpenedQuantity = 0m;
                _state.OpenedCost = 0m;
                _state.Exiting = false;
            }

            _state.OpenedQuantity += quantity;
            _state.OpenedCost += quantity * e.LastPx.Value;
            _state.Position += e.IsBuy ? quantity : -quantity;
            if (order.IsClosed && e.ClientOrderId.Value == _state.EntryId)
            {
                ClearEntry();
            }

            return;
        }

        _state.Position += e.IsBuy ? quantity : -quantity;
        if (_state.Position == 0m)
        {
            _state.Exiting = false;
            _state.CooldownUntil = _state.ExitDecision + Config.CooldownMinutes * Minute;
        }

        if (order.IsClosed && e.ClientOrderId.Value == _state.ExitId)
        {
            _state.ExitId = null;
        }
    }

    protected override void OnOrderCanceled(OrderCanceled e)
    {
        ArgumentNullException.ThrowIfNull(e);
        Closed(e.ClientOrderId);
    }

    protected override void OnOrderExpired(OrderExpired e)
    {
        ArgumentNullException.ThrowIfNull(e);
        Closed(e.ClientOrderId);
    }

    protected override void OnOrderRejected(OrderRejected e)
    {
        ArgumentNullException.ThrowIfNull(e);
        _state.Counters.Rejected++;
        _state.CancelReason = null;
        Closed(e.ClientOrderId);
    }

    protected override void OnOrderDenied(OrderDenied e)
    {
        ArgumentNullException.ThrowIfNull(e);
        _state.Counters.Rejected++;
        _state.CancelReason = null;
        Closed(e.ClientOrderId);
    }

    protected override void OnOrderCancelRejected(OrderCancelRejected e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (e.ClientOrderId.Value != _state.EntryId)
        {
            return;
        }

        // Filled before the cancel arrived: the position is already tracked from the fill.
        _state.CancelReason = null;
        if (Pending() is not { IsClosed: false })
        {
            ClearEntry();
        }
    }

    /// <summary>State restored without its order record would otherwise wait for an event that never comes.</summary>
    private void ForgetLostOrders()
    {
        if (_state.EntryId is not null && Pending() is null)
        {
            ClearEntry();
        }

        if (_state.ExitId is { } exit && Cache.Order(new ClientOrderId(exit)) is null)
        {
            _state.ExitId = null;
        }
    }

    private void ClearEntry()
    {
        _state.EntryId = null;
        _state.CancelReason = null;
    }

    private void Closed(ClientOrderId id)
    {
        if (id.Value == _state.ExitId)
        {
            // Partly filled or refused: the next book sends the rest.
            _state.ExitId = null;
            return;
        }

        if (id.Value != _state.EntryId)
        {
            return;
        }

        bool repeg = _state.CancelReason == "offladder" && _state.Position == 0m && Pending() is { FilledQuantity.IsZero: true };
        ClearEntry();
        if (repeg)
        {
            // Not from inside this callback: the margin held for the cancelled order is released only after it
            // returns, and a replacement sent now is denied for insufficient margin.
            _state.RepegDue = Clock.Timestamp.Value + 1;
            ArmRepeg();
        }
    }

    private void ArmRepeg() => SetTimeAlert(RepegTimer, new UnixNanos(_state.RepegDue), _ => Repeg());

    private void Repeg()
    {
        _state.RepegDue = 0;
        long decided = _state.PrevBook;
        if (_state.EntryId is null && _state.Position == 0m
            && decided - _state.PendingStart < Config.EntryTtlMinutes * Minute
            && (decided - 1) % Day + 1 <= LastEntry
            && Cache.OrderBook(Config.MarketKey) is { BestBidPrice: not null, BestAskPrice: not null } book)
        {
            _state.Counters.Repegs++;
            Enter(book, _state.EntryDirection, decided, _state.PendingStart);
        }
    }
}
