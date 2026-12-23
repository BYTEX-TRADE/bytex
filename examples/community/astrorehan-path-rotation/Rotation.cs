using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.Trading;

namespace Astrorehan.PathRotation;

public sealed class Plugin : IPlugin
{
    public string Id => "astrorehan.path-rotation";
    public string Version => typeof(Plugin).Assembly.GetName().Version!.ToString();
    public void Register(IPluginRegistry registry) { }
}

public sealed record RotationConfig : StrategyConfig
{
    public required CandleSeries[] Series { get; init; }
    public required UnixNanos FirstSignal { get; init; }
    public required UnixNanos LiquidateAt { get; init; }
    public decimal Ticket { get; init; } = 1500m;
    public int RequiredPositive { get; init; } = 3;
}

// Rank only once a complete set of daily closes is available. Array order
// provides the tie-break and is independent of the order of data delivery.
public sealed class Rotation : Strategy<RotationConfig>
{
    private const int Lookback = 60;
    private readonly Dictionary<CandleSeries, int> _index;
    private readonly Queue<decimal>[] _windows;
    private readonly Price?[] _closes;
    private UnixNanos? _frame;
    private int _received;
    private int[]? _due;

    public Rotation(RotationConfig config) : base(config)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(config.Ticket);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.RequiredPositive, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(config.RequiredPositive, config.Series.Length);
        if (config.Series.Length < 2 || config.Series.Any(s => s.Spec.IntervalNanos != UnixNanos.NanosPerDay)
            || config.Series.Select(s => s.MarketKey).Distinct().Count() != config.Series.Length
            || config.LiquidateAt <= config.FirstSignal)
        {
            throw new ArgumentException("Expected distinct daily markets and an ordered interval.", nameof(config));
        }
        _index = config.Series.Select((s, i) => (s, i)).ToDictionary(x => x.s, x => x.i);
        _windows = config.Series.Select(_ => new Queue<decimal>(Lookback + 1)).ToArray();
        _closes = new Price?[config.Series.Length];
    }

    protected override void OnStart()
    {
        ResetHistory();
        _frame = null;
        foreach (var s in Config.Series)
        {
            if (Cache.Instrument(s.MarketKey) is not CurrencyPair { QuoteCurrency.Code: "USDT" })
            {
                throw new InvalidOperationException("Expected a USDT spot market.");
            }
            SubscribeBars(s);
        }
    }

    protected override void OnBar(Bar bar)
    {
        if (bar.IsRevision || !_index.TryGetValue(bar.CandleSeries, out int i) || bar.EventTime < _frame)
        {
            return;
        }
        if (bar.EventTime != _frame)
        {
            if (_frame is { } last && (_received != _closes.Length || bar.EventTime != last.AddNanos(UnixNanos.NanosPerDay)))
            {
                Flatten();
                ResetHistory();
            }
            Array.Clear(_closes);
            _frame = bar.EventTime;
            _received = 0;
        }
        if (_closes[i].HasValue)
        {
            return;
        }
        _closes[i] = bar.Close;
        if (++_received != _closes.Length)
        {
            return;
        }
        if (bar.EventTime >= Config.LiquidateAt)
        {
            Flatten();
            return;
        }

        // Today's close can size yesterday's target but cannot select it.
        if (_due is not null)
        {
            Rebalance(_due);
            _due = null;
        }
        for (int j = 0; j < _windows.Length; j++)
        {
            var window = _windows[j];
            if (window.Count > Lookback)
            {
                window.Dequeue();
            }
            window.Enqueue(_closes[j]!.Value.Value);
        }
        if (bar.EventTime >= Config.FirstSignal && bar.EventTime.ToDateTimeUtc().DayOfWeek == DayOfWeek.Monday
            && _windows[0].Count == Lookback + 1)
        {
            var leaders = _windows.Select((window, rank) => (rank, score: Efficiency(window)))
                .Where(x => x.score > 0m).OrderByDescending(x => x.score).ThenBy(x => x.rank).ToArray();
            _due = leaders.Length < Config.RequiredPositive ? [] : leaders.Take(2).Select(x => x.rank).ToArray();
        }
    }

    private static decimal Efficiency(Queue<decimal> window)
    {
        decimal first = window.Peek();
        decimal previous = first;
        decimal distance = 0m;
        foreach (decimal close in window)
        {
            distance += Math.Abs(close - previous);
            previous = close;
        }
        return distance == 0m ? 0m : (previous - first) / distance;
    }

    private void Rebalance(int[] target)
    {
        if (Cache.OrdersOpen(strategyId: StrategyId).Count != 0 || Cache.OrdersInflight(strategyId: StrategyId).Count != 0)
        {
            return;
        }
        for (int j = 0; j < Config.Series.Length; j++)
        {
            if (!target.Contains(j))
            {
                CloseAllPositions(Config.Series[j].MarketKey);
            }
        }
        foreach (int j in target)
        {
            MarketKey market = Config.Series[j].MarketKey;
            if (Cache.PositionsOpen(marketKey: market, strategyId: StrategyId).Count != 0)
            {
                continue;
            }
            var instrument = Cache.Instrument(market)!;
            Price close = _closes[j]!.Value;
            decimal step = instrument.SizeIncrement.Value;
            decimal units = decimal.Floor(Config.Ticket / (close.Value + instrument.PriceIncrement.Value) / 1.0015m / step) * step;
            Quantity size = instrument.MakeQuantity(units);
            if (!size.IsZero && size >= instrument.MinQuantity && instrument.NotionalValue(size, close) >= instrument.MinNotional)
            {
                SubmitOrder(OrderFactory.Market(market, OrderSide.Buy, size));
            }
        }
    }

    private void ResetHistory()
    {
        _due = null;
        foreach (var window in _windows)
        {
            window.Clear();
        }
    }

    private void Flatten()
    {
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
