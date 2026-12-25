using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.Trading;

namespace Astrorehan.WeeklyStress;

public sealed class Plugin : IPlugin
{
    public string Id => "astrorehan.weekly-stress";
    public string Version => typeof(Plugin).Assembly.GetName().Version!.ToString();
    public void Register(IPluginRegistry registry) { }
}

public sealed record WeeklyStressConfig : StrategyConfig
{
    public required CandleSeries[] Series { get; init; }
    public required UnixNanos Start { get; init; }
    public required UnixNanos End { get; init; }
    public decimal Trail { get; init; } = 0.15m;
    public bool Control { get; init; }
    public int Window { get; init; } = 56;
    public decimal Fraction { get; init; } = 0.5m;
    public int LagHours { get; init; } = 1;
}

/// <summary>Join two completed hourly feeds. Size a cash position only when a delayed entry is due.</summary>
public sealed class WeeklyStress : Strategy<WeeklyStressConfig>
{
    private readonly record struct Plan(UnixNanos Due, int Index, bool Sell, decimal Reference);
    private readonly Bar?[] _frame = new Bar?[2];
    private readonly decimal[] _current = new decimal[2];
    private readonly List<Pair> _history = [];
    private UnixNanos? _time;
    private Plan? _plan;
    private int? _previous;
    private decimal _peak;
    private bool _closing;

    public WeeklyStress(WeeklyStressConfig config) : base(config)
    {
        if (config.Series is not { Length: 2 } feeds || feeds[0].MarketKey == feeds[1].MarketKey
            || feeds[0].MarketKey.Venue != feeds[1].MarketKey.Venue
            || feeds.Any(x => !x.IsProvider || x.Spec.PriceType != PriceType.Last
                || x.Spec.IntervalNanos != UnixNanos.NanosPerHour)
            || config.Start >= config.End || config.Window is < 10 or > 365 || config.LagHours is < 1 or > 23
            || config.Fraction is <= 0m or > 0.95m || config.Trail is <= 0m or >= 1m)
        {
            throw new ArgumentException("Check the two hourly feeds, dates, limits and lag.", nameof(config));
        }
    }

    protected override void OnStart()
    {
        _history.Clear();
        _time = null;
        _plan = null;
        _previous = null;
        _peak = 0m;
        _closing = false;
        Array.Clear(_frame);
        foreach (var series in Config.Series)
        {
            if (Cache.Instrument(series.MarketKey) is not CurrencyPair { QuoteCurrency.Code: "USDT" })
            {
                throw new InvalidOperationException("Use two spot markets quoted in USDT.");
            }
            SubscribeBars(series);
        }
    }

    protected override void OnBar(Bar bar)
    {
        int i = Array.IndexOf(Config.Series, bar.CandleSeries);
        var now = bar.EventTime;
        if (i < 0 || bar.IsRevision || now < _time)
        {
            return;
        }
        if (now != _time)
        {
            _time = now;
            Array.Clear(_frame);
        }
        if (_frame[i] is not null)
        {
            return;
        }
        if (bar.Close.Value <= 0m)
        {
            throw new InvalidOperationException("Nonpositive spot close.");
        }
        _frame[i] = bar;
        _current[i] = bar.Close.Value;
        if (_frame[0] is null || _frame[1] is null)
        {
            return;
        }
        if (now >= Config.End)
        {
            Flatten();
            return;
        }

        if (_plan is { } order && now >= order.Due)
        {
            Execute(order, now);
        }
        if (now.Value % UnixNanos.NanosPerDay == 0)
        {
            Decide(now);
        }
    }

    private bool Busy() => Cache.OrdersOpen(strategyId: StrategyId).Count != 0
        || Cache.OrdersInflight(strategyId: StrategyId).Count != 0;

    private void Decide(UnixNanos now)
    {
        var due = now.AddNanos(Config.LagHours * UnixNanos.NanosPerHour);
        _history.Add(new(_current[0], _current[1]));
        if (_history.Count > Config.Window + 1)
        {
            _history.RemoveAt(0);
        }
        if (_history.Count <= Config.Window)
        {
            return;
        }
        var vote = Signal.Evaluate(_history, Config.Control);
        int? winner = vote.Winner;
        bool eligible = winner != _previous;
        _previous = winner;
        if (now < Config.Start || due >= Config.End || _plan is not null)
        {
            return;
        }

        var held = Cache.PositionsOpen(strategyId: StrategyId).SingleOrDefault();
        if (held is not null)
        {
            int i = held.MarketKey == Config.Series[0].MarketKey ? 0 : 1;
            decimal mark = _current[i];
            _peak = Math.Max(_peak, mark);
            if (vote.Sell(i) || mark <= _peak * (1m - Config.Trail))
            {
                // Let an existing sale finish. Stop adding an unfilled entry on a new exit signal.
                if (Cache.OrdersOpen(strategyId: StrategyId, side: OrderSide.Sell).Count == 0)
                {
                    CancelAllOrders(held.MarketKey, OrderSide.Buy);
                    _plan = new(due, i, true, mark);
                }
            }
        }
        else if (winner is { } pick && eligible && !Busy())
        {
            _plan = new(due, pick, false, _current[pick]);
        }
    }

    private void Execute(Plan order, UnixNanos now)
    {
        var bar = _frame[order.Index] ?? throw new InvalidOperationException("Incomplete execution frame.");
        if (order.Sell && (bar.Volume.IsZero || Busy()))
        {
            return;
        }
        _plan = null;
        var held = Cache.PositionsOpen(strategyId: StrategyId).SingleOrDefault();
        if (order.Sell)
        {
            if (held is not null)
            {
                ClosePosition(held);
            }
            return;
        }

        // Missed entries expire. Never fill them using a stale peer.
        if (now != order.Due || held is not null || bar.Volume.IsZero || Busy())
        {
            return;
        }
        var key = bar.CandleSeries.MarketKey;
        if (Cache.AccountForVenue(key.Venue) is not CashAccount account)
        {
            throw new InvalidOperationException("A dedicated cash account is required.");
        }
        var spot = Cache.Instrument(key)!;
        decimal available = account.BalanceFree(Currencies.USDT)?.Amount ?? 0m;
        var quantity = spot.MakeQuantity(available * Config.Fraction / bar.Close.Value);
        if (quantity.IsZero || quantity < spot.MinQuantity || spot.NotionalValue(quantity, bar.Close) < spot.MinNotional)
        {
            return;
        }
        _peak = order.Reference;
        SubmitOrder(OrderFactory.Market(key, OrderSide.Buy, quantity));
    }

    private void Flatten()
    {
        if (_closing)
        {
            return;
        }
        _closing = true;
        _plan = null;
        // A capped closing sale can need more hourly bars. Never replace its remaining quantity.
        foreach (var feed in Config.Series)
        {
            CancelAllOrders(feed.MarketKey, OrderSide.Buy);
            if (Cache.OrdersOpen(marketKey: feed.MarketKey, strategyId: StrategyId, side: OrderSide.Sell).Count == 0)
            {
                CloseAllPositions(feed.MarketKey);
            }
        }
    }

    protected override void OnStop()
    {
        Flatten();
        foreach (var series in Config.Series)
        {
            UnsubscribeBars(series);
        }
    }
}
