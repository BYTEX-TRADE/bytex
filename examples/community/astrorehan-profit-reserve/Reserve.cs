using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.Trading;

namespace Astrorehan.ProfitReserve;

public sealed class Plugin : IPlugin
{
    public string Id => "astrorehan.profit-reserve";
    public string Version => typeof(Plugin).Assembly.GetName().Version!.ToString();
    public void Register(IPluginRegistry registry) { }
}

public sealed record ReserveConfig : StrategyConfig
{
    public required CandleSeries Series { get; init; }
    public required UnixNanos End { get; init; }
    public decimal Fraction { get; init; } = 0.4m;
    public int DelayHours { get; init; } = 1;
    public string Rule { get; init; } = "reserve";
}

// A channel is a two-state switch. The dead zone preserves the previous decision.
public sealed class Channel
{
    private readonly Queue<decimal> _history = new();
    private readonly int _days;
    public bool Active { get; private set; }

    public Channel(int days)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(days);
        _days = days;
    }

    public void Observe(decimal close)
    {
        if (_history.Count == _days)
        {
            decimal low = _history.Min();
            decimal width = _history.Max() - low;
            if (close <= low + 0.35m * width)
            {
                Active = false;
            }
            else if (close >= low + 0.80m * width)
            {
                Active = true;
            }
            _history.Dequeue();
        }
        _history.Enqueue(close);
    }
}

public sealed class Reserve : Strategy<ReserveConfig>
{
    private Channel[] _channels = [];
    private decimal _origin;
    private decimal _peak;
    private UnixNanos? _last;
    private (UnixNanos Due, decimal Target, decimal Reserve)? _next;
    private bool _bought;

    public Reserve(ReserveConfig config) : base(config)
    {
        if (config.Series.Spec.IntervalNanos != UnixNanos.NanosPerHour
            || config.Fraction is < 0m or > 1m || config.DelayHours is < 1 or > 23
            || config.Rule is not ("reserve" or "mix40" or "hold40" or "hold95"))
        {
            throw new ArgumentException("Check the hourly feed, reserve, rule and lag.", nameof(config));
        }
    }

    protected override void OnStart()
    {
        if (Cache.Instrument(Config.Series.MarketKey) is not CurrencyPair { QuoteCurrency.Code: "USDT" })
        {
            throw new InvalidOperationException("Expected a dedicated spot pair quoted in USDT.");
        }
        _channels = [new(28), new(63), new(112)];
        _origin = _peak = 0m;
        _next = null;
        _last = null;
        _bought = false;
        SubscribeBars(Config.Series);
    }

    protected override void OnBar(Bar bar)
    {
        if (bar.CandleSeries != Config.Series || bar.IsRevision || bar.EventTime <= _last)
        {
            return;
        }
        _last = bar.EventTime;
        var key = Config.Series.MarketKey;
        if (bar.EventTime >= Config.End)
        {
            _next = null;
            CancelAllOrders(key);
            CloseAllPositions(key);
            return;
        }
        if (bar.Close.Value <= 0m)
        {
            throw new InvalidOperationException("Invalid closing mark.");
        }
        if (Cache.AccountForVenue(key.Venue) is not CashAccount account)
        {
            throw new InvalidOperationException("Use one cash account per run.");
        }
        decimal cash = account.BalanceFree(Currencies.USDT)?.Amount ?? 0m;
        decimal owned = Cache.PositionsOpen(marketKey: key, strategyId: StrategyId).Sum(p => p.SignedQuantity);
        if (_origin == 0m)
        {
            if (cash <= 0m || owned != 0m)
            {
                throw new InvalidOperationException("Start flat with positive cash.");
            }
            _origin = _peak = cash;
        }

        // Targets are in quote units. Never deliver a stale target across a missing hour.
        if (_next is { } plan && bar.EventTime >= plan.Due)
        {
            _next = null;
            if (bar.EventTime == plan.Due && !bar.Volume.IsZero)
            {
                Trade(plan.Target, plan.Reserve, owned, cash, bar.Close);
            }
        }
        if (bar.EventTime.Value % UnixNanos.NanosPerDay != 0)
        {
            return;
        }

        decimal equity = cash + owned * bar.Close.Value;
        _peak = Math.Max(_peak, equity);
        foreach (Channel channel in _channels)
        {
            channel.Observe(bar.Close.Value);
        }

        decimal reserve = Config.Rule == "reserve" ? Config.Fraction * (_peak - _origin) : 0m;
        decimal target = Config.Rule switch
        {
            "mix40" or "hold40" => equity * 0.4m,
            "hold95" => equity * 0.95m,
            _ => Math.Max(0m, equity - reserve) * 0.3m * _channels.Count(c => c.Active),
        };
        bool hold = Config.Rule is "hold40" or "hold95";
        if (hold && _bought)
        {
            return;
        }
        // A complete exit or reserve shortfall takes priority over avoiding turnover.
        if ((target == 0m && owned > 0m) || cash < reserve
            || Math.Abs(target - owned * bar.Close.Value) >= 0.05m * equity)
        {
            _next = (bar.EventTime.AddNanos(Config.DelayHours * UnixNanos.NanosPerHour), target, reserve);
        }
    }

    private void Trade(decimal target, decimal reserve, decimal held, decimal cash, Price price)
    {
        var key = Config.Series.MarketKey;
        if (Cache.OrdersOpen(strategyId: StrategyId).Count != 0 || Cache.OrdersInflight(strategyId: StrategyId).Count != 0)
        {
            return;
        }
        var instrument = Cache.Instrument(key)!;
        decimal change = target / price.Value - held;
        bool buy = change > 0m;
        decimal units = buy
            ? Math.Min(change, Math.Max(0m, cash - reserve) / (1.03m * price.Value))
            : Math.Min(-change, held);
        Quantity size = instrument.MakeQuantity(units);
        if (size.IsZero || size < instrument.MinQuantity || (buy && instrument.NotionalValue(size, price) < instrument.MinNotional))
        {
            return;
        }
        SubmitOrder(OrderFactory.Market(key, buy ? OrderSide.Buy : OrderSide.Sell, size, reduceOnly: !buy));
        _bought |= buy;
    }

    protected override void OnStop()
    {
        CancelAllOrders(Config.Series.MarketKey);
        CloseAllPositions(Config.Series.MarketKey);
        UnsubscribeBars(Config.Series);
    }
}
