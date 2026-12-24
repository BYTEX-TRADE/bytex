using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.Trading;

namespace Astrorehan.RecoveryRelay;

public sealed class Plugin : IPlugin
{
    public string Id => "astrorehan.recovery-relay";
    public string Version => typeof(Plugin).Assembly.GetName().Version!.ToString();
    public void Register(IPluginRegistry registry) { }
}

public sealed record RelayConfig : StrategyConfig
{
    public required CandleSeries[] Series { get; init; }
    public required UnixNanos End { get; init; }
    public int Window { get; init; } = 112;
    public decimal Budget { get; init; } = 1m;
    public decimal Fraction { get; init; } = 0.60m;
    public int LagHours { get; init; } = 1;
    public string Rule { get; init; } = "relay";
}

// Rank simultaneous breakouts by the cumulative shortfall each market just erased.
public sealed class Recovery(int window)
{
    private readonly Queue<decimal> _marks = new();
    private decimal _area;

    public decimal? Observe(decimal mark)
    {
        decimal high = _marks.Count == 0 ? mark : _marks.Max();
        decimal? score = _marks.Count == window && mark > high ? _area : null;
        _area = mark >= high ? 0m : _area + (high - mark) / high;
        _marks.Enqueue(mark);
        if (_marks.Count > window)
        {
            _marks.Dequeue();
        }
        return score;
    }
}

// One unit is ten observations 10% below the peak, or twenty at 5%.
public sealed class ExitClock(decimal peak)
{
    private decimal _peak = peak;
    public decimal Area { get; private set; }

    public bool Observe(decimal mark, decimal budget, bool depthOnly)
    {
        if (mark >= _peak)
        {
            _peak = mark;
            Area = 0m;
            return false;
        }
        decimal loss = (_peak - mark) / _peak;
        Area += loss;
        return loss >= 0.20m || (!depthOnly && Area >= budget);
    }
}

public sealed class Relay : Strategy<RelayConfig>
{
    private readonly Bar?[] _frame = new Bar?[2];
    private Recovery[] _race = [];
    private UnixNanos? _time;
    private (UnixNanos Due, int Asset, decimal Peak, bool Exit)? _plan;
    private ExitClock? _clock;

    public Relay(RelayConfig config) : base(config)
    {
        if (config.Series.Length != 2 || config.Series[0].MarketKey == config.Series[1].MarketKey
            || config.Series[0].MarketKey.Venue != config.Series[1].MarketKey.Venue
            || config.Series.Any(x => x.Spec.IntervalNanos != UnixNanos.NanosPerHour)
            || config.Window < 2 || config.Budget <= 0m || config.Fraction is <= 0m or > 0.95m
            || config.LagHours is < 1 or > 23
            || config.Rule is not ("relay" or "depth" or "first" or "second" or "reverseTie"))
        {
            throw new ArgumentException("Check the pair, hourly feeds, allocation and exit rule.", nameof(config));
        }
    }

    protected override void OnStart()
    {
        _time = null;
        _plan = null;
        _clock = null;
        Array.Clear(_frame);
        _race = [new(Config.Window), new(Config.Window)];
        foreach (var series in Config.Series)
        {
            if (Cache.Instrument(series.MarketKey) is not CurrencyPair { QuoteCurrency.Code: "USDT" })
            {
                throw new InvalidOperationException("Use spot markets quoted in USDT.");
            }
            SubscribeBars(series);
        }
    }

    protected override void OnBar(Bar bar)
    {
        int i = Array.IndexOf(Config.Series, bar.CandleSeries);
        if (i < 0 || bar.IsRevision || bar.EventTime < _time)
        {
            return;
        }
        if (bar.EventTime != _time)
        {
            _time = bar.EventTime;
            Array.Clear(_frame);
        }
        if (_frame[i] is not null)
        {
            return;
        }
        _frame[i] = bar;
        if (_frame[0] is not { } first || _frame[1] is not { } second)
        {
            return;
        }
        if (bar.EventTime >= Config.End)
        {
            Flatten();
            return;
        }
        if (first.Close.Value <= 0m || second.Close.Value <= 0m)
        {
            throw new InvalidOperationException("Invalid closing mark.");
        }
        if (Cache.OrdersOpen(strategyId: StrategyId).Count != 0 || Cache.OrdersInflight(strategyId: StrategyId).Count != 0)
        {
            return;
        }

        var held = Cache.PositionsOpen(strategyId: StrategyId).SingleOrDefault();
        if (_plan is { } order && bar.EventTime >= order.Due)
        {
            if (order.Exit && held is not null)
            {
                if (!(order.Asset == 0 ? first : second).Volume.IsZero)
                {
                    ClosePosition(held);
                }
                return;
            }
            _plan = null;
            if (!order.Exit && held is null && bar.EventTime == order.Due)
            {
                Enter(order.Asset == 0 ? first : second, order.Peak);
                return;
            }
        }
        if (bar.EventTime.Value % UnixNanos.NanosPerDay != 0)
        {
            return;
        }
        decimal? a = _race[0].Observe(first.Close.Value);
        decimal? b = _race[1].Observe(second.Close.Value);
        var due = bar.EventTime.AddNanos(Config.LagHours * UnixNanos.NanosPerHour);
        if (held is not null)
        {
            int asset = held.MarketKey == first.CandleSeries.MarketKey ? 0 : 1;
            if (_clock is null || _clock.Observe((asset == 0 ? first : second).Close.Value, Config.Budget, Config.Rule == "depth"))
            {
                _plan = (due, asset, 0m, true);
            }
            return;
        }

        if (Config.Rule == "first")
        {
            b = null;
        }
        if (Config.Rule == "second")
        {
            a = null;
        }
        if (a is not null || b is not null)
        {
            bool chooseFirst = b is null || (a is not null && (Config.Rule == "reverseTie" ? a < b : a >= b));
            _plan = (due, chooseFirst ? 0 : 1, chooseFirst ? first.Close.Value : second.Close.Value, false);
        }
    }

    private void Enter(Bar bar, decimal peak)
    {
        var key = bar.CandleSeries.MarketKey;
        if (Cache.AccountForVenue(key.Venue) is not CashAccount account)
        {
            throw new InvalidOperationException("A dedicated cash account is required.");
        }
        decimal cash = account.BalanceFree(Currencies.USDT)?.Amount ?? 0m;
        var instrument = Cache.Instrument(key)!;
        var size = instrument.MakeQuantity(cash * Config.Fraction / bar.Close.Value);
        if (bar.Volume.IsZero || size.IsZero || size < instrument.MinQuantity
            || instrument.NotionalValue(size, bar.Close) < instrument.MinNotional)
        {
            return;
        }
        _clock = new ExitClock(peak);
        SubmitOrder(OrderFactory.Market(key, OrderSide.Buy, size));
    }

    private void Flatten()
    {
        _plan = null;
        foreach (var series in Config.Series)
        {
            CancelAllOrders(series.MarketKey);
            CloseAllPositions(series.MarketKey);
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
