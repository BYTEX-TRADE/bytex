using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;

namespace Slx202.TwapParity;

public sealed record RiskParityConfig : StrategyConfig
{
    public required decimal RiskTarget { get; init; }

    public required decimal GrossCap { get; init; }

    public required decimal Band { get; init; }

    public required int Slices { get; init; }

    public required UnixNanos WindDown { get; init; }
}

public sealed class RiskParityStrategy : Strategy<RiskParityConfig>, INeedsOrderSchedules
{
    private const int Lookback = 180;
    private const long Step = 4 * UnixNanos.NanosPerHour;
    private static readonly MarketKey[] Markets = new[] { "BTC", "ETH", "SOL", "LINK" }
        .Select(asset => MarketKey.Parse($"bx-market:v2/BINANCE/{asset}USDT")).ToArray();

    private readonly Queue<double[]> _returns = new();
    private readonly decimal[] _prices = new decimal[Markets.Length];
    private readonly long[] _timestamps = new long[Markets.Length];
    private readonly Dictionary<string, string> _pace;
    private Instrument[] _assets = [];
    private decimal[]? _previous;
    private long _lastFrame;
    private long _busyUntil;

    public RiskParityStrategy(RiskParityConfig config) : base(config)
    {
        if (config.RiskTarget is <= 0 or > 1 || config.GrossCap is <= 0 or > 0.8m ||
            config.Band is < 0 or > 0.1m || config.Slices is < 1 or > 4 || config.WindDown.Value <= 0)
        {
            throw new ArgumentException("Invalid portfolio envelope or schedule.", nameof(config));
        }

        // Timers run BEFORE a bar with the same timestamp. Pace just past four hours
        // so each deferred child is priced on a different, already published close.
        TimeSpan interval = TimeSpan.FromSeconds(4 * 3600 + 1);
        _pace = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [TwapSchedule.IntervalParam] = interval.ToString("c", System.Globalization.CultureInfo.InvariantCulture),
            [TwapSchedule.HorizonParam] = (interval * config.Slices).ToString("c", System.Globalization.CultureInfo.InvariantCulture),
        };
    }

    public IEnumerable<OrderSchedule> RequiredOrderSchedules() => [new TwapSchedule()];

    protected override void OnStart()
    {
        if (RunningIn != TradingEnvironment.Backtest)
        {
            throw new InvalidOperationException("Requires a dedicated cash backtest and pinned trading calendar.");
        }
        _assets = Markets.Select(m => Cache.Instrument(m) ?? throw new InvalidOperationException($"Missing {m}")).ToArray();
        foreach (MarketKey market in Markets)
        {
            SubscribeBars(new CandleSeries(market, new SamplingRule(4, SamplingMethod.Hour, PriceType.Last)));
        }
    }

    protected override void OnBar(Bar bar)
    {
        int index = Array.IndexOf(Markets, bar.CandleSeries.MarketKey);
        long now = bar.EventTime.Value;
        if (index < 0 || now <= _timestamps[index])
        {
            return;
        }

        _timestamps[index] = now;
        _prices[index] = bar.Close.Value;
        if (_timestamps.Any(t => t != now))
        {
            return;
        }

        bool gap = _previous is not null && now - _lastFrame != Step;
        if (gap)
        {
            _returns.Clear();
        }
        else if (_previous is { } prior)
        {
            _returns.Enqueue(_prices.Select((p, i) => (double)(p / prior[i] - 1m)).ToArray());
            if (_returns.Count > Lookback)
            {
                _returns.Dequeue();
            }
        }
        _previous = (decimal[])_prices.Clone();
        _lastFrame = now;

        if (now < _busyUntil)
        {
            return;
        }

        // A gap can arrive mid-TWAP. Stay flat through warm-up and retry any
        // remaining inventory once each active schedule has finished.
        if (_returns.Count < Lookback || now >= Config.WindDown.Value)
        {
            Work(new decimal[Markets.Length], liquidate: true);
            return;
        }

        DateTime close = bar.EventTime.ToDateTimeUtc();
        if (close.DayOfWeek == DayOfWeek.Monday && close.Hour == 0 &&
            Config.WindDown.Value - now >= UnixNanos.NanosPerDay)
        {
            Work(RiskBudget.Allocate(_returns, Config.RiskTarget, Config.GrossCap), liquidate: false);
        }
    }

    private void Work(decimal[] weights, bool liquidate)
    {
        decimal cash = Cache.AccountForVenue(Markets[0].Venue)?.BalanceFree(Currencies.USDT)?.Amount ?? 0m;
        decimal[] units = Markets.Select(m => Cache.PositionsOpen(marketKey: m, strategyId: StrategyId)
            .Sum(p => p.SignedQuantity)).ToArray();
        decimal nav = cash + units.Select((q, i) => q * _prices[i]).Sum();
        decimal threshold = Math.Max(80m, nav * Config.Band);
        decimal[] deltas = new decimal[Markets.Length];
        for (int i = 0; i < Markets.Length; i++)
        {
            decimal gap = weights[i] * nav - units[i] * _prices[i];
            if (liquidate || Math.Abs(gap) >= threshold)
            {
                deltas[i] = liquidate ? -units[i] : gap / _prices[i];
            }
        }

        decimal demand = deltas.Select((d, i) => Math.Max(0m, d) * _prices[i]).Sum();
        decimal funding = demand == 0m ? 1m : Math.Min(1m, cash * 0.95m / demand);
        foreach (int i in Enumerable.Range(0, Markets.Length).OrderBy(i => deltas[i] > 0m))
        {
            bool buy = deltas[i] > 0m;
            decimal step = _assets[i].SizeIncrement.Value;
            decimal q = decimal.Floor(Math.Abs(deltas[i]) * (buy ? funding : 1m) / step) * step;
            if (q == 0m || (!liquidate && q * _prices[i] < 40m))
            {
                continue;
            }

            SubmitOrder(OrderFactory.Market(Markets[i], buy ? OrderSide.Buy : OrderSide.Sell,
                _assets[i].MakeQuantity(q), TimeInForce.Fok, reduceOnly: !buy,
                orderScheduleId: TwapSchedule.DefaultOrderScheduleId, orderScheduleParams: _pace));
            _busyUntil = _lastFrame + Config.Slices * (Step + UnixNanos.NanosPerSecond);
        }
    }
}
