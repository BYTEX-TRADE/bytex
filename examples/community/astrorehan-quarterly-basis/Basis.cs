using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.Trading;

namespace Astrorehan.Quarterly;

public sealed class Plugin : IPlugin
{
    public string Id => "astrorehan.quarterly";
    public string Version => typeof(Plugin).Assembly.GetName().Version!.ToString();
    public void Register(IPluginRegistry registry) { }
}

public sealed record BasisConfig : StrategyConfig
{
    public required CandleSeries Spot { get; init; }
    public required CandleSeries[] Futures { get; init; }
    public decimal Premium { get; init; } = 0.015m;
    public decimal Budget { get; init; } = 2000m;
}

// For historical replay only. The two market orders are not atomic.
public sealed class Basis : Strategy<BasisConfig>
{
    private readonly Dictionary<CandleSeries, UnixNanos> _expiry = [];
    private readonly HashSet<MarketKey> _used = [];
    private UnixNanos? _time;
    private Bar? _spot;
    private Bar? _future;
    private MarketKey? _contract;
    private bool _scheduled;
    private decimal _size;
    private decimal _entrySpot;
    private decimal _entryRatio;
    private bool _exit;
    private MarketKey Cash => Config.Spot.MarketKey;

    public Basis(BasisConfig config) : base(config)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(config.Budget);
    }

    protected override void OnStart()
    {
        _time = null;
        _contract = null;
        _expiry.Clear();
        _used.Clear();
        if (Cache.Instrument(Cash) is not CurrencyPair spot || Config.Spot.Spec.IntervalNanos != UnixNanos.NanosPerDay)
        {
            throw new InvalidOperationException("Expected daily spot bars.");
        }
        SubscribeBars(Config.Spot);
        foreach (var series in Config.Futures)
        {
            if (Cache.Instrument(series.MarketKey) is not CryptoFuture { IsInverse: false } future
                || future.Underlying != spot.BaseCurrency || future.QuoteCurrency != spot.QuoteCurrency
                || future.Multiplier.Value != 1m || series.Spec.IntervalNanos != UnixNanos.NanosPerDay)
            {
                throw new InvalidOperationException("Expected a linear future on the spot asset.");
            }
            _expiry.Add(series, future.Expiration.FloorTo(UnixNanos.NanosPerDay));
            SubscribeBars(series);
        }
    }

    protected override void OnBar(Bar bar)
    {
        if (bar.IsRevision || bar.EventTime < _time)
        {
            return;
        }
        if (bar.EventTime != _time)
        {
            if (_contract.HasValue && _time is { } prev &&
                (bar.EventTime != prev.AddNanos(UnixNanos.NanosPerDay) || _spot is null || _future is null))
            {
                Flatten();
            }
            _spot = null;
            _future = null;
            _time = bar.EventTime;
        }
        if (bar.CandleSeries == Config.Spot && _spot is null)
        {
            _spot = bar;
        }
        else if (_expiry.ContainsKey(bar.CandleSeries) && _future is null)
        {
            _future = bar;
        }
        else
        {
            return;
        }
        if (_spot is { } s && _future is { } f)
        {
            Evaluate(s, f);
        }
    }

    private void Evaluate(Bar spot, Bar future)
    {
        MarketKey market = future.CandleSeries.MarketKey;
        long days = (_expiry[future.CandleSeries].Value - future.EventTime.Value) / UnixNanos.NanosPerDay;
        decimal price = spot.Close.Value;
        if (price <= 0m || future.Close.Value <= 0m || days <= 3 || _exit)
        {
            Flatten();
            return;
        }
        decimal ratio = future.Close.Value / price;
        if (_contract is null)
        {
            if (days is >= 28 and <= 84 && future.Volume.Value >= 100m &&
                ratio >= 1m + Config.Premium && _used.Add(market))
            {
                _size = decimal.Floor(Config.Budget * 1000m / price) / 1000m;
                _contract = market;
                _scheduled = true;
                _exit = false;
            }
            return;
        }
        if (_contract != market)
        {
            Flatten();
            return;
        }
        if (_scheduled)
        {
            // The two accounts cannot spend each other's gains. Trim both legs
            // to the same quantity before either order can reach the simulator.
            decimal cash = Portfolio.Account(Cash.Venue)?.BalanceFree(Currencies.USDT)?.Amount ?? 0m;
            decimal margin = Portfolio.Account(market.Venue)?.BalanceFree(Currencies.USDT)?.Amount ?? 0m;
            decimal capacity = 0.95m * Math.Min(cash / price, margin / future.Close.Value);
            _size = Math.Min(_size, decimal.Floor(capacity * 1000m) / 1000m);
            if (_size * Math.Min(price, future.Close.Value) < 5m)
            {
                _contract = null;
                return;
            }
            _scheduled = false;
            _entrySpot = price;
            _entryRatio = ratio;
            var size = new Quantity(_size, 3);
            SubmitOrder(OrderFactory.Market(Cash, OrderSide.Buy, size));
            SubmitOrder(OrderFactory.Market(market, OrderSide.Sell, size));
            return;
        }
        var held = Cache.PositionsOpen(marketKey: Cash, strategyId: StrategyId).SingleOrDefault();
        var hedge = Cache.PositionsOpen(marketKey: market, strategyId: StrategyId).SingleOrDefault();
        if (held is not { IsLong: true } || hedge is not { IsShort: true }
            || held.Quantity.Value != _size || hedge.Quantity.Value != _size)
        {
            Flatten();
            return;
        }
        _exit = price >= 1.5m * _entrySpot || ratio >= _entryRatio + 0.05m;
    }

    private void Flatten()
    {
        if (_contract is { } market)
        {
            CancelAllOrders(Cash);
            CancelAllOrders(market);
            CloseAllPositions(market);
            CloseAllPositions(Cash);
            _contract = null;
            _exit = false;
        }
    }

    protected override void OnStop()
    {
        Flatten();
        UnsubscribeBars(Config.Spot);
        foreach (var series in Config.Futures)
        {
            UnsubscribeBars(series);
        }
    }
}
