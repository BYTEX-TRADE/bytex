using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;

namespace Slx202.SessionVol;

internal sealed class SessionVolStrategy(Settings settings) : Strategy<Settings>(settings)
{
    private sealed class Book(CurrencyPair pair)
    {
        public CurrencyPair Pair { get; } = pair;
        public SessionHistory History { get; } = new();
        public OrderList? Bracket { get; set; }
        public decimal Reference { get; set; }
        public decimal Risk { get; set; }
        public bool Draining { get; set; }
    }

    private readonly Dictionary<CandleSeries, Book> _books = [];

    protected override void OnStart()
    {
        foreach (CandleSeries series in Config.Series)
        {
            CurrencyPair pair = Cache.Instrument(series.MarketKey) as CurrencyPair
                ?? throw new InvalidOperationException($"Missing spot pair for {series}.");
            _books[series] = new Book(pair);
            SubscribeBars(series);
        }
    }

    private bool Flat(CurrencyPair pair) => Cache.PositionsOpen(marketKey: pair.Id, strategyId: StrategyId).Count == 0;

    private bool Clear(CurrencyPair pair) => Cache.OrdersOpenCount(marketKey: pair.Id, strategyId: StrategyId) == 0 &&
        Cache.OrdersInflight(marketKey: pair.Id, strategyId: StrategyId).Count == 0;

    protected override void OnBar(Bar bar)
    {
        if (!_books.TryGetValue(bar.CandleSeries, out Book? book) || !book.History.Advance(bar, Config.Compression))
        {
            return;
        }

        int slot = SessionHistory.Slot(bar.EventTime.Value);
        if (book.History.Gap || book.Draining || slot == 8)
        {
            Unwind(book);
            return;
        }

        if (book.Bracket is { } bracket)
        {
            // Leave the last hour for existing positions. Cancel a partial parent so the venue
            // releases the children against the actual filled quantity.
            if (bracket.First.IsOpen && !bracket.First.IsPending &&
                (slot == 7 || !bracket.First.FilledQuantity.IsZero))
            {
                CancelOrder(bracket.First);
            }

            if (!Flat(book.Pair))
            {
                Protect(book, bracket, bar.Close.Value);
            }

            return;
        }

        if (slot == 2 && book.History.Setup is { } opening && Flat(book.Pair) && Clear(book.Pair))
        {
            Place(book, opening, bar);
        }
    }

    private void Place(Book book, Opening opening, Bar second)
    {
        CurrencyPair pair = book.Pair;
        decimal tick = pair.PriceIncrement.Value;
        decimal close = second.Close.Value;
        decimal trigger = opening.High + tick * decimal.Ceiling(0.05m * opening.RangeUnit / tick);
        bool retest = close >= trigger;
        if (!retest && (second.High.Value >= trigger || close < (opening.High + opening.Low) / 2m))
        {
            return;
        }

        // A confirmed break bids the original high. An intact range needs a stop with a bounded limit.
        decimal pivot = retest ? opening.High : trigger;
        decimal width = Math.Max(opening.High - opening.Low, opening.RangeUnit / 2m);
        decimal risk = tick * decimal.Ceiling(width / tick);
        decimal collar = retest ? 0m : tick * decimal.Ceiling(0.1m * risk / tick);
        decimal worst = pivot + collar;
        decimal target = pivot + tick * decimal.Ceiling(Config.Reward * risk / tick);
        decimal cost = worst * (1m + pair.TakerFee);
        decimal loss = risk + collar + tick + 2m * worst * pair.TakerFee;
        decimal free = Portfolio.Account(pair.Id.Venue)?.BalanceFree(pair.QuoteCurrency)?.Amount ?? 0m;
        decimal budget = Math.Min(Config.CapUsdt, 0.98m * free);
        Quantity size = pair.MakeQuantity(Math.Min(Config.RiskUsdt / loss, budget / cost));
        if (pivot <= risk || size.Value * (pivot - risk) < 10m)
        {
            return;
        }

        // Keep both markets protected through their last bar, regardless of feed order.
        // Unwind cancels at the close. GTD is an exclusive fallback one nanosecond later.
        UnixNanos expiry = new(second.EventTime.Value + 6 * SessionHistory.Hour + 1);
        OrderList bracket = OrderFactory.BracketOrder(pair.Id, OrderSide.Buy, size,
            stopLossTrigger: pair.MakePrice(pivot - risk), takeProfitPrice: pair.MakePrice(target),
            entryPrice: pair.MakePrice(worst), entryTriggerPrice: retest ? null : pair.MakePrice(trigger),
            entryType: retest ? OrderType.Limit : OrderType.StopLimit, timeInForce: TimeInForce.Gtd,
            expireTime: expiry, takeProfitPostOnly: false);
        book.Reference = pivot;
        book.Risk = risk;
        book.Bracket = bracket;
        SubmitOrderList(bracket);
    }

    private void Protect(Book book, OrderList bracket, decimal close)
    {
        Order stop = bracket.Orders[1];
        if (stop.IsClosed || bracket.Orders[2].IsClosed)
        {
            Unwind(book);
            return;
        }

        if (!Config.Trail || !bracket.First.IsClosed || !stop.IsOpen || stop.IsPending ||
            close < book.Reference + book.Risk / 2m)
        {
            return;
        }

        // The completed close can tighten the next hour's protection. Never re-use the bar's high.
        Price candidate = book.Pair.MakePrice(close - book.Risk);
        if (stop.TriggerPrice is { } current && candidate.Value > current.Value)
        {
            ModifyOrder(stop, triggerPrice: candidate);
        }
    }

    private void Unwind(Book book)
    {
        book.Draining = true;
        if (book.Bracket is { } bracket)
        {
            foreach (Order order in bracket.Orders)
            {
                if (order.IsOpen && !order.IsPending)
                {
                    CancelOrder(order);
                }
            }
        }

        if (Clear(book.Pair))
        {
            CloseAllPositions(book.Pair.Id);
        }

        if (Clear(book.Pair) && Flat(book.Pair))
        {
            book.Bracket = null;
            book.Draining = false;
        }
    }
}
