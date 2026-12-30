using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.Trading;

namespace Astrorehan.VolumeAcceptance;

public sealed class Plugin : IPlugin
{
    public string Id => "astrorehan.volume-acceptance";
    public string Version => typeof(Plugin).Assembly.GetName().Version!.ToString();

    // The CLI resolves the class using the built-in bytex.importable provider.
    public void Register(IPluginRegistry registry) { }
}

public sealed record VolumeAcceptanceConfig : StrategyConfig
{
    public required CandleSeries[] Series { get; init; }
    public required UnixNanos Start { get; init; }
    public required UnixNanos End { get; init; }
    public int Window { get; init; } = 42;
    public int LagHours { get; init; } = 1;
    public decimal Trail { get; init; } = .12m;
    public decimal Fraction { get; init; } = .5m;
    public Variant Variant { get; init; }
    public bool FixedSize { get; init; }
}

/// <summary>One decision per complete midnight, followed by a separate execution event.</summary>
public sealed class VolumeAcceptance : Strategy<VolumeAcceptanceConfig>
{
    private readonly record struct Intent(UnixNanos Due, int Asset, bool Sell, decimal Mark, decimal Allocation);

    private readonly CandleSeries[] _feeds;
    private readonly Bar?[] _frame;
    private readonly List<Observation[]> _days = [];
    private readonly decimal[] _turnover = new decimal[4];
    private UnixNanos? _time;
    private UnixNanos? _lastDay;
    private Intent? _pending;
    private int _previous;
    private decimal _peak;

    public VolumeAcceptance(VolumeAcceptanceConfig config) : base(config)
    {
        if (config.Series is not { Length: 4 } feeds
            || feeds.Select(s => s.MarketKey).Distinct().Count() != feeds.Length
            || feeds.Any(s => s.MarketKey.Venue != feeds[0].MarketKey.Venue || !s.IsProvider
                || s.Spec != new SamplingRule(1, SamplingMethod.Hour, PriceType.Last))
            || config.Start >= config.End || config.End.Value % UnixNanos.NanosPerHour != 0
            || config.Window is < 8 or > 365 || config.LagHours is < 1 or > 23
            || config.Fraction is <= 0m or > .5m || config.Trail is <= 0m or >= 1m
            || !Enum.IsDefined(config.Variant))
        {
            throw new ArgumentException("Check the distinct hourly feeds, schedule, experiment and sizing limits.", nameof(config));
        }
        _feeds = [.. feeds];
        _frame = new Bar?[feeds.Length];
    }

    protected override void OnStart()
    {
        if (RunningIn != TradingEnvironment.Backtest)
        {
            throw new InvalidOperationException("This example only supports historical replays.");
        }
        _time = _lastDay = null;
        _pending = null;
        _peak = 0m;
        Array.Clear(_turnover);
        _previous = -1;
        _days.Clear();
        Array.Clear(_frame);
        foreach (var feed in _feeds)
        {
            if (Cache.Instrument(feed.MarketKey) is not CurrencyPair { QuoteCurrency.Code: "USDT" })
            {
                throw new InvalidOperationException("Expected a spot market quoted in USDT.");
            }
            SubscribeBars(feed);
        }
    }

    protected override void OnBar(Bar bar)
    {
        int i = Array.IndexOf(_feeds, bar.CandleSeries);
        var now = bar.EventTime;
        if (i < 0 || bar.IsRevision || now < _time || now.Value % UnixNanos.NanosPerHour != 0)
        {
            return;
        }
        if (now != _time)
        {
            Array.Clear(_frame);
            // 00:00 closes the previous UTC day. A peer gap does not erase other observed volume.
            if (_time is { } prev && (prev.Value - 1) / UnixNanos.NanosPerDay != (now.Value - 1) / UnixNanos.NanosPerDay)
            {
                Array.Clear(_turnover);
            }
            _time = now;
        }
        if (_frame[i] is not null)
        {
            return;
        }
        if (bar.Close.Value <= 0m)
        {
            throw new InvalidDataException("A spot close must be positive.");
        }
        _frame[i] = bar;
        _turnover[i] += bar.Close.Value * bar.Volume.Value;
        if (now >= Config.End)
        {
            // The closing auction needs only the updated market of the actual holding.
            _pending = null;
            var key = bar.CandleSeries.MarketKey;
            CancelAllOrders(key, OrderSide.Buy);
            if (!bar.Volume.IsZero && !Busy())
            {
                CloseAllPositions(key);
            }
            return;
        }
        if (Array.IndexOf(_frame, null) >= 0)
        {
            return;
        }

        if (_pending is { } intent && now >= intent.Due)
        {
            Execute(intent, now);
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
        if (_lastDay is { } last && now.Value - last.Value != UnixNanos.NanosPerDay)
        {
            // Require contiguous observations. The trailing exit remains active during warmup.
            _days.Clear();
            _previous = -1;
        }
        _lastDay = now;
        var today = new Observation[_feeds.Length];
        for (int i = 0; i < today.Length; i++)
        {
            today[i] = new Observation(_frame[i]!.Value.Close.Value, _turnover[i]);
        }
        _days.Add(today);
        int needed = Config.Window + 1;
        if (_days.Count > needed)
        {
            _days.RemoveAt(0);
        }
        Vote[]? votes = _days.Count == needed ? Signal.Evaluate(_days, Config.Variant) : null;
        int winner = votes is null ? -1 : Signal.Winner(votes);
        bool fresh = winner != _previous;
        _previous = winner;
        var due = now.AddNanos(Config.LagHours * UnixNanos.NanosPerHour);
        if (now < Config.Start || due >= Config.End || _pending is not null)
        {
            return;
        }

        var holding = Cache.PositionsOpen(strategyId: StrategyId).SingleOrDefault();
        if (holding is not null)
        {
            int i = Array.FindIndex(_feeds, s => s.MarketKey == holding.MarketKey);
            decimal close = today[i].Close;
            _peak = Math.Max(close, _peak);
            if ((votes?[i].Exit == true || close <= _peak * (1m - Config.Trail))
                && Cache.OrdersOpen(strategyId: StrategyId, side: OrderSide.Sell).Count == 0)
            {
                // A participation cap may leave a live buy. Stop increasing the position before closing it.
                CancelAllOrders(holding.MarketKey, OrderSide.Buy);
                _pending = new Intent(due, i, true, close, 0m);
            }
        }
        else if (winner >= 0 && fresh && !Busy())
        {
            decimal fraction = Config.FixedSize ? Config.Fraction : Math.Min(Config.Fraction, votes![winner].Limit);
            _pending = new Intent(due, winner, false, today[winner].Close, fraction);
        }
    }

    private void Execute(Intent intent, UnixNanos now)
    {
        var bar = _frame[intent.Asset]!.Value;
        // Sales wait for liquidity. A buy expires if its exact execution hour is missed.
        if (intent.Sell && (bar.Volume.IsZero || Busy()))
        {
            return;
        }
        _pending = null;
        var key = bar.CandleSeries.MarketKey;
        if (intent.Sell)
        {
            CloseAllPositions(key);
            return;
        }
        if (now != intent.Due || bar.Volume.IsZero || Busy() || Cache.PositionsOpen(strategyId: StrategyId).Count > 0)
        {
            return;
        }
        if (Cache.AccountForVenue(key.Venue) is not CashAccount account)
        {
            throw new InvalidOperationException("Use a dedicated cash account.");
        }
        decimal cash = account.BalanceFree(Currencies.USDT)?.Amount ?? 0m;
        var instrument = Cache.Instrument(key)!;
        var size = instrument.MakeQuantity(cash * intent.Allocation / bar.Close.Value);
        if (size.IsZero || size < instrument.MinQuantity || instrument.NotionalValue(size, bar.Close) < instrument.MinNotional)
        {
            return;
        }
        _peak = intent.Mark;
        SubmitOrder(OrderFactory.Market(key, OrderSide.Buy, size));
    }

    protected override void OnStop()
    {
        // Never synthesize a sale at a stale quote if coverage ended early.
        foreach (var feed in _feeds)
        {
            UnsubscribeBars(feed);
        }
    }
}
