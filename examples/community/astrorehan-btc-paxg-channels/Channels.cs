using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.Trading;

namespace Astrorehan.GoldChannels;

public sealed class Plugin : IPlugin
{
    public string Id => "astrorehan.gold-channels";
    public string Version => typeof(Plugin).Assembly.GetName().Version!.ToString();
    public void Register(IPluginRegistry registry) { }
}

public sealed record ChannelsConfig : StrategyConfig
{
    public required CandleSeries Series { get; init; }
    public required UnixNanos FirstSignal { get; init; }
    public required UnixNanos LiquidateAt { get; init; }
    public required decimal Budget { get; init; }
}

// Each instance owns one spot market. Signals are observed at a daily close,
// then acted on at the next close, with no dependence on the other bar's order.
public sealed class Channels : Strategy<ChannelsConfig>
{
    private static readonly (int Entry, int Exit)[] Horizons = [(20, 10), (55, 20), (90, 30)];
    private readonly Queue<decimal> _history = new(90);
    private readonly bool[] _long = new bool[Horizons.Length];
    private UnixNanos? _last;
    private bool _target;
    private MarketKey Market => Config.Series.MarketKey;

    public Channels(ChannelsConfig config) : base(config)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(config.Budget);
        if (config.Series.Spec.IntervalNanos != UnixNanos.NanosPerDay || config.FirstSignal >= config.LiquidateAt)
        {
            throw new ArgumentException("Expected daily bars and an ordered trading interval.", nameof(config));
        }
    }

    protected override void OnStart()
    {
        if (Cache.Instrument(Market) is not CurrencyPair { QuoteCurrency.Code: "USDT" })
        {
            throw new InvalidOperationException("Expected USDT spot.");
        }
        ResetSignals();
        _last = null;
        SubscribeBars(Config.Series);
    }

    protected override void OnBar(Bar bar)
    {
        if (bar.CandleSeries != Config.Series || bar.IsRevision || bar.EventTime <= _last)
        {
            return;
        }
        if (bar.EventTime >= Config.LiquidateAt)
        {
            Flatten();
            return;
        }
        if (_last is { } last && bar.EventTime != last.AddNanos(UnixNanos.NanosPerDay))
        {
            Flatten();
            ResetSignals();
        }
        _last = bar.EventTime;
        decimal price = bar.Close.Value;
        if (_history.Count == 90)
        {
            if (bar.EventTime >= Config.FirstSignal)
            {
                ApplyTarget(bar.Close);
                for (int i = 0; i < Horizons.Length; i++)
                {
                    var (entry, exit) = Horizons[i];
                    if (price > _history.TakeLast(entry).Max())
                    {
                        _long[i] = true;
                    }
                    else if (price < _history.TakeLast(exit).Min())
                    {
                        _long[i] = false;
                    }
                }
                _target = _long.Count(v => v) >= 2;
            }
            _history.Dequeue();
        }
        _history.Enqueue(price);
    }

    private void ApplyTarget(Price close)
    {
        if (Cache.OrdersInflight(marketKey: Market, strategyId: StrategyId).Count > 0 ||
            Cache.OrdersOpen(marketKey: Market, strategyId: StrategyId).Count > 0)
        {
            return;
        }
        var position = Cache.PositionsOpen(marketKey: Market, strategyId: StrategyId).SingleOrDefault();
        if (position is not null)
        {
            if (!_target)
            {
                ClosePosition(position);
            }
            return;
        }
        if (!_target || close.Value <= 0m)
        {
            return;
        }

        var instrument = Cache.Instrument(Market)!;
        decimal step = instrument.SizeIncrement.Value;
        decimal units = decimal.Floor(Config.Budget / (close.Value + instrument.PriceIncrement.Value) / 1.0015m / step) * step;
        Quantity size = instrument.MakeQuantity(units);
        if (!size.IsZero && size >= instrument.MinQuantity && instrument.NotionalValue(size, close) >= instrument.MinNotional)
        {
            SubmitOrder(OrderFactory.Market(Market, OrderSide.Buy, size));
        }
    }

    private void ResetSignals()
    {
        _history.Clear();
        Array.Clear(_long);
        _target = false;
    }

    private void Flatten()
    {
        CancelAllOrders(Market);
        CloseAllPositions(Market);
    }

    protected override void OnStop()
    {
        Flatten();
        UnsubscribeBars(Config.Series);
    }
}
