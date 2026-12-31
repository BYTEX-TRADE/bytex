using Bytex.Core.Caching;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;

namespace DepthWedge;

public partial class DepthWedgeStrategy
{
    private void Decide(OrderBook book, int signal, long now)
    {
        // The book stamped 24:00:00 closes its day: it is not a fresh one.
        long timeOfDay = (now - 1) % Day + 1;
        if (timeOfDay >= FlattenFrom)
        {
            CancelEntry("clock");
            if (_state.Position != 0m && _state.ExitId is null)
            {
                Exit(now, _state.Exiting ? "retry" : "clock");
            }
        }
        else if (_state.Position != 0m)
        {
            CancelEntry("fill");
            if (_state.ExitId is null && ExitReason(book, signal, now) is { } reason)
            {
                Exit(now, reason);
            }
        }
        else if (_state.EntryId is not null)
        {
            CheckPending(book, signal, now);
        }
        else if (signal != 0 && timeOfDay >= FirstEntry && timeOfDay <= LastEntry
            && now >= _state.CooldownUntil && EntriesOn(now) < Config.MaxEntriesPerDay)
        {
            Enter(book, signal, now, now);
        }
    }

    private int EntriesOn(long now)
    {
        long day = (now - 1) / Day;
        if (day != _state.Day)
        {
            _state.Day = day;
            _state.EntriesToday = 0;
        }

        return _state.EntriesToday;
    }

    private string? ExitReason(OrderBook book, int signal, long now)
    {
        if (_state.Exiting)
        {
            return "retry";
        }

        int direction = Math.Sign(_state.Position);
        if (book.MidPrice is { } mid && _state.OpenedCost > 0m)
        {
            // Move from the average entry price, compared without dividing.
            decimal move = (mid * _state.OpenedQuantity - _state.OpenedCost) * direction * 10_000m;
            if (move <= -Config.StopBps * _state.OpenedCost)
            {
                return "stop";
            }

            if (Config.TakeBps > 0m && move >= Config.TakeBps * _state.OpenedCost)
            {
                return "take";
            }
        }

        // Fills are stamped on the grid (maker) or one second after it (taker): count from the grid.
        if (now - (_state.OpenedAt - _state.OpenedAt % Grid) >= Config.MaxHoldMinutes * Minute)
        {
            return "hold";
        }

        return Config.ExitOnOpposite && signal == -direction ? "opposite" : null;
    }

    private void CheckPending(OrderBook book, int signal, long now)
    {
        if (_state.CancelReason is not null || Pending() is not { } order || order.Price is not { } price)
        {
            return;
        }

        int direction = _state.EntryDirection;
        if (signal == -direction)
        {
            _state.Counters.ReversedCancels++;
            CancelEntry("reversed");
        }
        else if (now - _state.PendingStart >= Config.EntryTtlMinutes * Minute)
        {
            _state.Counters.TtlCancels++;
            CancelEntry("ttl");
        }
        else if (OffLadder(book, direction, price.Value))
        {
            // Outside the visible levels the queue reads zero falsely: unknown, so cancel and re-peg.
            _state.Counters.OffLadderCancels++;
            CancelEntry("offladder");
        }
        else if (Config.QueueShield && Toxic(book, direction, order.ClientOrderId))
        {
            _state.Counters.ToxicCancels++;
            _state.CooldownUntil = now + Config.CooldownMinutes * Minute;
            CancelEntry("toxic");
        }
    }

    private static bool OffLadder(OrderBook book, int direction, decimal price)
    {
        decimal? deepest = null;
        foreach (BookLevel level in direction > 0 ? book.Bids() : book.Asks())
        {
            deepest = level.Price.Value;
        }

        return deepest is not { } edge || (direction > 0 ? price < edge : price > edge);
    }

    private bool Toxic(OrderBook book, int direction, ClientOrderId id)
    {
        if (((Cache)Cache).OwnOrders.SizeAhead(id) is not { } ahead || _state.AheadAtJoin is not { } atJoin
            || ahead * 2m >= atJoin)
        {
            return false;
        }

        decimal buys = 0m;
        decimal sells = 0m;
        foreach (TradeTick trade in _trades)
        {
            if (trade.Aggressor == AggressorSide.Buyer)
            {
                buys += trade.Size.Value;
            }
            else if (trade.Aggressor == AggressorSide.Seller)
            {
                sells += trade.Size.Value;
            }
        }

        // Imbalance against us >= 0.2, without dividing.
        decimal against = direction > 0 ? sells - buys : buys - sells;
        return buys + sells > 0m && against * 5m >= buys + sells && TopDepth(book, direction) < _state.DepthAtJoin;
    }

    private static decimal TopDepth(OrderBook book, int direction)
    {
        decimal sum = 0m;
        foreach (BookLevel level in direction > 0 ? book.Bids(5) : book.Asks(5))
        {
            sum += level.Size.Value;
        }

        return sum;
    }
}
