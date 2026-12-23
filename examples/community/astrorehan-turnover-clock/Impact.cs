using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.Trading;

namespace Astrorehan.Turnover;

public sealed class Plugin : IPlugin
{
    public string Id => "astrorehan.turnover-clock";
    public string Version => typeof(Plugin).Assembly.GetName().Version!.ToString();
    public void Register(IPluginRegistry registry) { }
}

public sealed record ImpactConfig : StrategyConfig
{
    public required CandleSeries Series { get; init; }
    public required UnixNanos FirstSignal { get; init; }
    public required UnixNanos LiquidateAt { get; init; }
    public decimal Ticket { get; init; } = 2000m;
    public string Rule { get; init; } = "impact";
    public int Weekday { get; init; } = 1;
    public int Lag { get; init; } = 1;
}

public sealed class Impact : Strategy<ImpactConfig>
{
    private const int Days = 28;
    private readonly Queue<(decimal Close, decimal Turnover)> _bars = new(Days + 1);
    private UnixNanos? _last;
    private int _samples;
    private decimal _volume;
    private (UnixNanos Due, bool Long)? _plan;

    public Impact(ImpactConfig config) : base(config)
    {
        if (config.Series.Spec.IntervalNanos is not (UnixNanos.NanosPerDay or UnixNanos.NanosPerHour)
            || config.Weekday is < 0 or > 6 || config.Lag is < 1 or > 6
            || config.FirstSignal >= config.LiquidateAt || config.Ticket <= 0m
            || config.Rule is not ("impact" or "trend" or "opposite" or "shift" or "hold"))
        {
            throw new ArgumentException("Check the series, schedule, ticket and rule.", nameof(config));
        }
    }

    protected override void OnStart()
    {
        if (Cache.Instrument(Config.Series.MarketKey) is not CurrencyPair { QuoteCurrency.Code: "USDT" })
        {
            throw new InvalidOperationException("Use USDT spot data.");
        }
        _bars.Clear();
        _plan = null;
        _last = null;
        _samples = 0;
        _volume = 0m;
        SubscribeBars(Config.Series);
    }

    protected override void OnBar(Bar bar)
    {
        if (bar.IsRevision || bar.CandleSeries != Config.Series || bar.EventTime <= _last)
        {
            return;
        }
        if (bar.EventTime >= Config.LiquidateAt)
        {
            _plan = null;
            Flatten();
            return;
        }
        if (_last is { } previous && bar.EventTime != previous.AddNanos(Config.Series.Spec.IntervalNanos))
        {
            _plan = null;
            _bars.Clear();
            _samples = 0;
            _volume = 0m;
            Flatten();
        }
        _last = bar.EventTime;
        if (bar.Close.Value <= 0m || bar.Volume.IsZero)
        {
            _plan = null;
            _bars.Clear();
            _samples = 0;
            _volume = 0m;
            Flatten();
            return;
        }

        // Hourly replay changes the range used to fill market orders.
        // Decisions still use only complete UTC days.
        _samples++;
        _volume += bar.Volume.Value;
        if (bar.EventTime.Value % UnixNanos.NanosPerDay != 0)
        {
            return;
        }
        decimal volume = _volume;
        bool complete = _samples == UnixNanos.NanosPerDay / Config.Series.Spec.IntervalNanos;
        _samples = 0;
        _volume = 0m;
        if (!complete)
        {
            return;
        }

        if (_plan is { } plan && plan.Due == bar.EventTime)
        {
            _plan = null;
            Execute(plan.Long, bar.Close);
        }
        if (_bars.Count == Days + 1)
        {
            _bars.Dequeue();
        }
        _bars.Enqueue((bar.Close.Value, bar.Close.Value * volume));
        if (_bars.Count == Days + 1 && bar.EventTime >= Config.FirstSignal
            && (int)bar.EventTime.ToDateTimeUtc().DayOfWeek == Config.Weekday)
        {
            _plan = (bar.EventTime.AddNanos(Config.Lag * UnixNanos.NanosPerDay), WantsRisk());
        }
    }

    private bool WantsRisk()
    {
        var bars = _bars.ToArray();
        if (Config.Rule == "hold")
        {
            return true;
        }
        if (bars[^1].Close <= bars[0].Close)
        {
            return false;
        }
        if (Config.Rule == "trend")
        {
            return true;
        }

        decimal gain = 0m, loss = 0m, upVolume = 0m, downVolume = 0m;
        for (int i = 1; i <= Days; i++)
        {
            decimal change = (bars[i].Close - bars[i - 1].Close) / bars[i - 1].Close;
            // The control rotates the same turnover observations inside the known window.
            int index = Config.Rule == "shift" ? (i == 1 ? Days : i - 1) : i;
            if (change > 0m)
            {
                gain += change;
                upVolume += bars[index].Turnover;
            }
            else if (change < 0m)
            {
                loss -= change;
                downVolume += bars[index].Turnover;
            }
        }
        if (downVolume == 0m || upVolume == 0m)
        {
            return false;
        }
        bool easierUp = gain * downVolume > loss * upVolume;
        return Config.Rule == "opposite" ? !easierUp : easierUp;
    }

    private void Execute(bool enter, Price price)
    {
        if (!enter)
        {
            Flatten();
            return;
        }
        var market = Config.Series.MarketKey;
        if (Cache.PositionsOpen(marketKey: market, strategyId: StrategyId).Count != 0
            || Cache.OrdersOpen(strategyId: StrategyId).Count != 0
            || Cache.OrdersInflight(strategyId: StrategyId).Count != 0)
        {
            return;
        }
        var instrument = Cache.Instrument(market)!;
        Quantity quantity = instrument.MakeQuantity(Config.Ticket / price.Value);
        if (!quantity.IsZero && (instrument.MinQuantity is not { } min || quantity >= min)
            && (instrument.MinNotional is not { } floor || instrument.NotionalValue(quantity, price) >= floor))
        {
            SubmitOrder(OrderFactory.Market(market, OrderSide.Buy, quantity));
        }
    }

    private void Flatten()
    {
        CancelAllOrders(Config.Series.MarketKey);
        CloseAllPositions(Config.Series.MarketKey);
    }

    protected override void OnStop()
    {
        Flatten();
        UnsubscribeBars(Config.Series);
    }
}
