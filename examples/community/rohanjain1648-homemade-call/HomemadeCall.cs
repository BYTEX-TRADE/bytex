using System.Globalization;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.Trading;
using Bytex.Indicators;
using Microsoft.Extensions.Logging;

namespace HomemadeCalls;

public sealed record HomemadeCallConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    /// <summary>What one ticket may lose, fees included, in the quote currency.</summary>
    public decimal Budget { get; init; } = 250m;

    /// <summary>The most coins one ticket may hold, as their value at its strike.</summary>
    public decimal MostValue { get; init; } = 6_250m;

    /// <summary>How long a ticket lives, and how far back the moves that size it are counted.</summary>
    public int Days { get; init; } = 56;

    /// <summary>How far the price moves between two trades of one ticket, in typical days' moves.</summary>
    public decimal Step { get; init; } = 2m;

    /// <summary>How far beyond the close an order may fill, as a fraction of it.</summary>
    public decimal Collar { get; init; } = 0.001m;

    /// <summary>The smallest order worth sending, in the quote currency.</summary>
    public decimal SmallestOrder { get; init; } = 10m;
}

/// <summary>
/// Strikes one <see cref="Ticket"/> at the first close of every week, Monday 00:00 UTC, and looks after the ones still
/// alive at every close: it sells a ticket whose time or budget has run out and otherwise trades it back to the holding
/// its payoff calls for whenever the price has moved a step. It only ever holds coins it has paid for.
/// </summary>
public sealed class HomemadeCall : Strategy<HomemadeCallConfig>
{
    private static readonly UnixNanos FirstMonday = UnixNanos.FromDateTimeOffset(new DateTimeOffset(1970, 1, 5, 0, 0, 0, TimeSpan.Zero));

    private readonly RollingWindow _squaredMoves;
    private readonly List<OpenTicket> _open = [];
    private Instrument? _instrument;
    private decimal _close;
    private long? _week;

    public HomemadeCall(HomemadeCallConfig config)
        : base(config)
    {
        _squaredMoves = new RollingWindow(checked((int)(config.Days * UnixNanos.NanosPerDay / config.CandleSeries.Spec.IntervalNanos)));
    }

    protected override void OnStart()
    {
        _instrument = Cache.Instrument(Config.MarketKey);
        if (_instrument is null)
        {
            Log.LogError("Instrument {MarketKey} not found. No candles will be subscribed.", Config.MarketKey);
            return;
        }

        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        decimal close = bar.Close.Value;
        if (_close > 0m)
        {
            decimal move = (close / _close) - 1m;
            _squaredMoves.Add(move * move);
        }

        _close = close;
        foreach (OpenTicket open in _open.ToArray())
        {
            LookAfter(open, bar.EventTime);
        }

        long week = (bar.EventTime - FirstMonday).Days / 7;
        if (_week is not null && week != _week && _squaredMoves.IsFull && _squaredMoves.Sum > 0m)
        {
            _open.Add(new OpenTicket(Strike(bar.EventTime)));
        }

        _week = week;
    }

    /// <summary>
    /// A ticket whose expected cost is its budget. Holding slope x distance and trading each move of the price costs
    /// half the slope times the move squared, so if the days ahead bring the squared moves of the days behind, a slope
    /// of 2 x budget / (their sum) spends the budget exactly.
    /// </summary>
    private Ticket Strike(UnixNanos now)
    {
        decimal squaredMoves = _close * _close * _squaredMoves.Sum;
        string name = string.Create(CultureInfo.InvariantCulture, $"{Config.MarketKey.Symbol}-{now.ToDateTimeUtc():yyMMdd}");
        return new Ticket(name, now + TimeSpan.FromDays(Config.Days), _close, 2m * Config.Budget / squaredMoves,
            Config.MostValue / _close, Config.Step * Config.Step * squaredMoves / Config.Days);
    }

    private void LookAfter(OpenTicket open, UnixNanos now)
    {
        if (open.Order is not null)
        {
            return;
        }

        Ticket ticket = open.Ticket;
        open.IsOver |= now >= ticket.Expires || ticket.Premium(_close) + ticket.CostOfLeaving(_close) >= Config.Budget;
        if (open.IsOver)
        {
            Trade(open, -ticket.Coins);
        }
        else if (ticket.IsDue(_close))
        {
            Hedge(open);
        }

        if (open.IsOver && _instrument!.MakeQuantity(ticket.Coins).Value == 0m)
        {
            _open.Remove(open);
        }
    }

    private void Hedge(OpenTicket open)
    {
        Ticket ticket = open.Ticket;
        decimal coins = _instrument!.MakeQuantity(ticket.CoinsAt(_close)).Value;
        if (coins == ticket.Coins)
        {
            ticket.Hedged(_close);
            return;
        }

        if (coins * _close < Config.SmallestOrder)
        {
            coins = 0m;
        }

        if (Math.Abs(coins - ticket.Coins) * _close >= Config.SmallestOrder)
        {
            Trade(open, coins - ticket.Coins);
        }
    }

    /// <summary>Buys or sells at once, no further than the collar from the close; what does not fill waits for the next one.</summary>
    private void Trade(OpenTicket open, decimal coins)
    {
        Quantity quantity = _instrument!.MakeQuantity(Math.Abs(coins));
        if (quantity.Value == 0m)
        {
            return;
        }

        OrderSide side = coins > 0m ? OrderSide.Buy : OrderSide.Sell;
        Price limit = _instrument.MakePrice(_close * (1m + (Math.Sign(coins) * Config.Collar)));
        open.HedgesAt = _close;
        open.Order = NextId(open);
        SubmitOrder(OrderFactory.Limit(Config.MarketKey, side, quantity, limit, TimeInForce.Ioc, clientOrderId: open.Order));
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        if (_open.Find(p => p.Order == e.ClientOrderId) is not { } open)
        {
            return;
        }

        decimal coins = e.LastQty.Value;
        decimal price = e.LastPx.Value;
        decimal fee = e.Commission.Amount;
        if (e.IsBuy)
        {
            if (e.Commission.Currency == _instrument!.BaseCurrency)
            {
                // Taken out of the coins that were bought.
                coins -= fee;
                fee *= price;
            }

            open.Ticket.Bought(coins, price, fee);
        }
        else
        {
            open.Ticket.Sold(coins, price, fee);
        }

        if (Cache.Order(e.ClientOrderId) is { Status: OrderStatus.Filled })
        {
            open.Ticket.Hedged(open.HedgesAt);
            open.Order = null;
        }
    }

    protected override void OnOrderEvent(OrderEvent e)
    {
        if (e is OrderCanceled or OrderExpired or OrderRejected or OrderDenied && _open.Find(p => p.Order == e.ClientOrderId) is { } open)
        {
            open.Order = null;
        }
    }

    protected override void OnStop()
    {
        foreach (OpenTicket open in _open)
        {
            Quantity left = _instrument!.MakeQuantity(open.Ticket.Coins);
            if (left.Value > 0m)
            {
                open.Order = NextId(open);
                SubmitOrder(OrderFactory.Market(Config.MarketKey, OrderSide.Sell, left, clientOrderId: open.Order));
            }
        }
    }

    private static ClientOrderId NextId(OpenTicket open) =>
        new(string.Create(CultureInfo.InvariantCulture, $"{open.Ticket.Name}-{++open.Orders}"));

    /// <summary>A live ticket and the order it is waiting for, if any.</summary>
    private sealed class OpenTicket(Ticket ticket)
    {
        public Ticket Ticket { get; } = ticket;

        public int Orders { get; set; }

        public ClientOrderId? Order { get; set; }

        public decimal HedgesAt { get; set; }

        public bool IsOver { get; set; }
    }
}

/// <summary>Lets <c>--plugins</c> find the strategy in this assembly.</summary>
public sealed class HomemadeCallPlugin : IPlugin
{
    public string Id => "rohanjain1648.homemade-call";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
