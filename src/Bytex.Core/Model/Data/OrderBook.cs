using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;

namespace Bytex.Core.Model.Data;

/// <summary>
/// A mutable limit order book maintained by applying deltas or snapshots.
/// Supports L1 (top of book), L2 (price levels), and L3 (individual orders) representations.
/// </summary>
public sealed class OrderBook
{
    private readonly SortedDictionary<decimal, Level> _bids = new(Comparer<decimal>.Create((a, b) => b.CompareTo(a)));
    private readonly SortedDictionary<decimal, Level> _asks = new();
    private readonly Dictionary<ulong, (OrderSide Side, decimal Price)> _orderIndex = new();

    public OrderBook(MarketKey marketKey, BookType bookType)
    {
        MarketKey = marketKey;
        BookType = bookType;
    }

    public MarketKey MarketKey { get; }

    public BookType BookType { get; }

    public ulong Sequence { get; private set; }

    public UnixNanos TsLast { get; private set; }

    internal UnixNanos TsLastBid { get; private set; }

    internal UnixNanos TsLastAsk { get; private set; }

    public int UpdateCount { get; private set; }

    public Price? BestBidPrice => _bids.Count == 0 ? null : _bids.First().Value.Price;

    public Price? BestAskPrice => _asks.Count == 0 ? null : _asks.First().Value.Price;

    public Quantity? BestBidSize => _bids.Count == 0 ? null : _bids.First().Value.Size;

    public Quantity? BestAskSize => _asks.Count == 0 ? null : _asks.First().Value.Size;

    public decimal? Spread => BestBidPrice is { } bid && BestAskPrice is { } ask ? ask.Value - bid.Value : null;

    public decimal? MidPrice => BestBidPrice is { } bid && BestAskPrice is { } ask ? (ask.Value + bid.Value) / 2m : null;

    public int BidLevelCount => _bids.Count;

    public int AskLevelCount => _asks.Count;

    public IEnumerable<BookLevel> Bids(int depth = int.MaxValue) => _bids.Values.Take(depth).Select(l => new BookLevel(l.Price, l.Size, l.Count));

    public IEnumerable<BookLevel> Asks(int depth = int.MaxValue) => _asks.Values.Take(depth).Select(l => new BookLevel(l.Price, l.Size, l.Count));

    /// <summary>How much is resting at exactly that price on that side, or zero where nobody is quoting it.</summary>
    public decimal SizeAt(OrderSide side, decimal price) =>
        SideOf(side).TryGetValue(price, out Level? level) ? level.Size.Value : 0m;

    private void RequireMarket(MarketKey key)
    {
        if (key != MarketKey)
        {
            throw new ArgumentException($"Cannot apply {key} depth to the {MarketKey} book.", nameof(key));
        }
    }

    public void Apply(OrderBookDelta delta)
    {
        ValidateDelta(delta);
        OrderSide? touched = delta.Action == BookAction.Clear ? null : delta.Order.Side;
        if (delta.Action == BookAction.Delete && BookType == BookType.L3 && delta.Order.Side == default
            && _orderIndex.TryGetValue(delta.Order.OrderId, out var existing))
        {
            touched = existing.Side;
        }

        switch (delta.Action)
        {
            case BookAction.Clear:
                Clear();
                TsLastBid = delta.EventTime;
                TsLastAsk = delta.EventTime;
                break;
            case BookAction.Add:
            case BookAction.Update:
                Add(delta.Order);
                MarkSide(touched, delta.EventTime);
                break;
            case BookAction.Delete:
                Delete(delta.Order);
                MarkSide(touched, delta.EventTime);
                break;
        }

        Sequence = delta.Sequence;
        TsLast = delta.EventTime;
        UpdateCount++;
    }

    private void MarkSide(OrderSide? side, UnixNanos eventTime)
    {
        if (side == OrderSide.Buy)
        {
            TsLastBid = eventTime;
        }
        else if (side == OrderSide.Sell)
        {
            TsLastAsk = eventTime;
        }
    }

    public void Apply(OrderBookDeltas deltas)
    {
        ArgumentNullException.ThrowIfNull(deltas);
        RequireMarket(deltas.MarketKey);
        // Validate the entire batch before applying a leading clear.
        foreach (OrderBookDelta delta in deltas.Deltas)
        {
            ValidateDelta(delta);
        }

        if (BookType == BookType.L1 && (deltas.Flags & RecordFlags.Snapshot) != 0)
        {
            // Recover each complete side before selecting its touch. Level order is venue-specific.
            var snapshot = new OrderBook(MarketKey, BookType.L2);
            foreach (OrderBookDelta delta in deltas.Deltas) { snapshot.Apply(delta); }
            Clear();
            foreach (BookLevel bid in snapshot.Bids(1)) { SetSnapshotLevel(OrderSide.Buy, bid); }
            foreach (BookLevel ask in snapshot.Asks(1)) { SetSnapshotLevel(OrderSide.Sell, ask); }
            Sequence = deltas.Sequence;
            TsLast = deltas.EventTime;
            TsLastBid = deltas.EventTime;
            TsLastAsk = deltas.EventTime;
            UpdateCount += deltas.Deltas.Count;
            return;
        }

        foreach (OrderBookDelta delta in deltas.Deltas)
        {
            Apply(delta);
        }

        if ((deltas.Flags & RecordFlags.Snapshot) != 0)
        {
            TsLastBid = deltas.EventTime;
            TsLastAsk = deltas.EventTime;
        }
    }

    public void Apply(OrderBookDepth depth)
    {
        ArgumentNullException.ThrowIfNull(depth);
        RequireMarket(depth.MarketKey);
        Clear();

        // An L1 book holds one level a side, and that level is the best one. Adding every level of a multi-level depth
        // left whichever arrived last, because each add clears the side first: a book quoting the worst of each side.
        IEnumerable<BookLevel> bids = BookType == BookType.L1 ? Best(depth.Bids, best: true) : depth.Bids;
        IEnumerable<BookLevel> asks = BookType == BookType.L1 ? Best(depth.Asks, best: false) : depth.Asks;

        foreach (BookLevel level in bids)
        {
            SetSnapshotLevel(OrderSide.Buy, level);
        }

        foreach (BookLevel level in asks)
        {
            SetSnapshotLevel(OrderSide.Sell, level);
        }

        Sequence = depth.Sequence;
        TsLast = depth.EventTime;
        TsLastBid = depth.EventTime;
        TsLastAsk = depth.EventTime;
        UpdateCount++;
    }

    /// <summary>
    /// Updates an L1 book from a quote.
    /// </summary>
    public void Apply(QuoteTick quote)
    {
        RequireMarket(quote.MarketKey);
        // A top quote has no venue order IDs and cannot update an order-by-order book.
        if (BookType == BookType.L3) { return; }
        Clear();
        Add(new BookOrder(OrderSide.Buy, quote.Bid, quote.BidSize, 1));
        Add(new BookOrder(OrderSide.Sell, quote.Ask, quote.AskSize, 2));
        TsLast = quote.EventTime;
        TsLastBid = quote.EventTime;
        TsLastAsk = quote.EventTime;
        UpdateCount++;
    }

    public void Clear()
    {
        _bids.Clear();
        _asks.Clear();
        _orderIndex.Clear();
    }

    private void SetSnapshotLevel(OrderSide side, BookLevel aggregate)
    {
        if (!aggregate.Size.IsZero)
        {
            // Depth has no order identities. Synthetic IDs could collide with later L3 executions.
            Level level = new(aggregate.Price);
            level.Set(aggregate.Size, aggregate.Count);
            SideOf(side)[aggregate.Price.Value] = level;
        }
    }

    private void Add(BookOrder order)
    {
        if (order.Size.IsZero)
        {
            Delete(order);
            return;
        }

        if (BookType == BookType.L3 && _orderIndex.ContainsKey(order.OrderId))
        {
            Delete(order);
        }

        SortedDictionary<decimal, Level> side = SideOf(order.Side);
        if (BookType == BookType.L1)
        {
            side.Clear();
            _orderIndex.Clear();
        }

        if (!side.TryGetValue(order.Price.Value, out Level? level))
        {
            level = new Level(order.Price);
            side[order.Price.Value] = level;
        }

        if (BookType == BookType.L3)
        {
            level.Orders[order.OrderId] = order.Size;
            _orderIndex[order.OrderId] = (order.Side, order.Price.Value);
            level.Recompute();
        }
        else
        {
            level.Set(order.Size, 1);
        }
    }

    private void Delete(BookOrder order)
    {
        if (BookType == BookType.L3)
        {
            if (_orderIndex.Remove(order.OrderId, out var existing)
                && SideOf(existing.Side).TryGetValue(existing.Price, out Level? l3))
            {
                l3.Orders.Remove(order.OrderId);
                l3.Recompute();
                if (l3.Size.IsZero)
                {
                    SideOf(existing.Side).Remove(existing.Price);
                }
            }

            return;
        }

        SideOf(order.Side).Remove(order.Price.Value);
    }

    private void ValidateDelta(OrderBookDelta delta)
    {
        RequireMarket(delta.MarketKey);
        // An L3 removal can identify the resting order by ID alone, without routing by side.
        if (BookType == BookType.L3 && delta.Action == BookAction.Delete && delta.Order.Side == default) { return; }
        if (delta.Action != BookAction.Clear) { _ = SideOf(delta.Order.Side); }
    }

    private SortedDictionary<decimal, Level> SideOf(OrderSide side, bool opposite = false) => side switch
    {
        OrderSide.Buy => opposite ? _asks : _bids,
        OrderSide.Sell => opposite ? _bids : _asks,
        _ => throw new ArgumentOutOfRangeException(nameof(side)),
    };

    /// <summary>
    /// Simulates walking the book for a given quantity and returns the average fill price, or null if liquidity is insufficient.
    /// </summary>
    public Price? SimulateAveragePrice(OrderSide side, Quantity quantity)
    {
        SortedDictionary<decimal, Level> levels = SideOf(side, opposite: true);
        decimal remaining = quantity.Value;
        decimal cost = 0m;
        byte precision = 0;
        foreach (Level level in levels.Values)
        {
            precision = Math.Max(precision, level.Price.Precision);
            decimal take = Math.Min(remaining, level.Size.Value);
            cost += take * level.Price.Value;
            remaining -= take;
            if (remaining <= 0m)
            {
                break;
            }
        }

        if (remaining > 0m || quantity.IsZero)
        {
            return null;
        }

        return new Price(cost / quantity.Value, precision);
    }

    /// <summary>
    /// Returns the fills obtained by walking the book for a quantity, best price first.
    /// </summary>
    public IReadOnlyList<(Price Price, Quantity Size)> SimulateFills(OrderSide side, Quantity quantity, Price? limitPrice = null)
    {
        SortedDictionary<decimal, Level> levels = SideOf(side, opposite: true);
        if (quantity.Value <= 0m)
        {
            // An order for nothing fills nothing, rather than filling nothing at the best price.
            return [];
        }

        byte precision = quantity.Precision;
        List<(Price, Quantity)> fills = new();
        decimal remaining = quantity.Value;
        foreach (Level level in levels.Values)
        {
            if (limitPrice is { } limit)
            {
                bool crosses = side == OrderSide.Buy ? level.Price.Value <= limit.Value : level.Price.Value >= limit.Value;
                if (!crosses)
                {
                    break;
                }
            }

            decimal take = Math.Min(remaining, level.Size.Value);
            precision = Math.Max(precision, level.Size.Precision);
            fills.Add((level.Price, new Quantity(take, precision)));
            remaining -= take;
            if (remaining <= 0m)
            {
                break;
            }
        }

        return fills;
    }

    /// <summary>The one level an L1 book keeps: the highest bid or the lowest ask that carries any size.</summary>
    private static IEnumerable<BookLevel> Best(IReadOnlyList<BookLevel> levels, bool best)
    {
        BookLevel? pick = best
            ? levels.Where(l => !l.Size.IsZero).OrderByDescending(l => l.Price.Value).FirstOrDefault()
            : levels.Where(l => !l.Size.IsZero).OrderBy(l => l.Price.Value).FirstOrDefault();
        return pick is { } level ? [level] : [];
    }

    public override string ToString() => $"OrderBook({MarketKey}, {BookType}, bid={BestBidPrice}, ask={BestAskPrice})";

    private sealed class Level
    {
        public Level(Price price)
        {
            Price = price;
            Size = Quantity.Zero(0);
        }

        public Price Price { get; }

        public Quantity Size { get; private set; }

        public int Count { get; private set; }

        private Quantity _snapshotSize;
        private int _snapshotCount;

        public Dictionary<ulong, Quantity> Orders { get; } = new();

        public void Set(Quantity size, int count)
        {
            Size = _snapshotSize = size;
            Count = _snapshotCount = count;
        }

        public void Recompute()
        {
            decimal total = _snapshotSize.Value;
            byte precision = _snapshotSize.Precision;
            Count = _snapshotCount + Orders.Count;
            foreach (Quantity q in Orders.Values)
            {
                total += q.Value;
                precision = Math.Max(precision, q.Precision);
            }

            Size = new Quantity(total, precision);
        }
    }
}
