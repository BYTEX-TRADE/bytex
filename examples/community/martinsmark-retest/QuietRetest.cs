using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Plugins;
using Bytex.Core.Trading;

namespace Retest;

public sealed class Plugin : IPlugin
{
    public string Id => "martinsmark.retest";
    public string Version => "1.0.0";
    public void Register(IPluginRegistry registry) { }
}

public sealed record RetestConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }
    public required CandleSeries CandleSeries { get; init; }
}

public sealed class QuietRetest(RetestConfig config) : Strategy<RetestConfig>(config)
{
    private readonly Queue<Bar> _history = new();
    private Instrument? _instrument;
    private decimal _highWater, _level, _unit, _volume, _stop, _peak;
    private int _remaining, _age, _cooldown;

    protected override void OnStart()
    {
        _instrument = Cache.Instrument(Config.MarketKey) ?? throw new InvalidOperationException("Missing instrument");
        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        if (_history.Count == 25)
        {
            Decide(bar);
            _history.Dequeue();
        }

        _history.Enqueue(bar);
    }

    private void Decide(Bar bar)
    {
        decimal close = bar.Close.Value;
        if (Cache.OrdersOpenCount(marketKey: Config.MarketKey) > 0 ||
            Cache.OrdersInflight(marketKey: Config.MarketKey).Count > 0) { return; }
        if (Portfolio.IsNetLong(Config.MarketKey))
        {
            _peak = Math.Max(_peak, close);
            _stop = Math.Max(_stop, _peak - 3m * _unit);
            if (close <= _stop || ++_age >= 60)
            {
                _cooldown = 12;
                CloseAllPositions(Config.MarketKey);
            }

            return;
        }

        // Netting reuses position IDs. Track settled quote cash across all completed trades.
        if (Cache.AccountForVenue(Config.MarketKey.Venue)?.BalanceTotal(_instrument!.QuoteCurrency) is not { } balance) { return; }
        decimal settled = balance.Amount;
        _highWater = Math.Max(_highWater, settled);
        if (_highWater - settled >= 1000m) { return; }

        if (_cooldown > 0)
        {
            _cooldown--;
            return;
        }

        if (_remaining > 0)
        {
            _remaining--;
            if (close < _level - _unit / 2m)
            {
                _remaining = 0;
                return;
            }

            // The retest must touch the old ceiling on quieter volume and reclaim it.
            if (bar.Low.Value <= _level && close > _level && close > bar.Open.Value &&
                close <= _level + _unit && bar.Volume.Value < _volume)
            {
                _remaining = 0;
                _stop = _level - 2m * _unit;
                _peak = close;
                _age = 0;
                decimal size = Math.Min(20000m / close, 100m / (close - _stop + 0.002m * close));
                decimal units = decimal.Floor(size * 1000000m) / 1000000m;
                if (units >= 0.00001m)
                {
                    SubmitOrder(OrderFactory.Market(Config.MarketKey, OrderSide.Buy, _instrument!.MakeQuantity(units)));
                }
            }

            return;
        }

        Bar[] prior = _history.ToArray();
        decimal ceiling = prior.Skip(1).Max(b => b.High.Value);
        if (close <= ceiling) { return; }
        decimal volume = prior.Skip(1).Average(b => b.Volume.Value);
        if (bar.Volume.Value < 1.2m * volume) { return; }
        decimal[] ranges = prior.Skip(1).Select((b, i) =>
            Math.Max(b.High.Value, prior[i].Close.Value) - Math.Min(b.Low.Value, prior[i].Close.Value)).ToArray();
        decimal atr = ranges.Average();
        if (atr <= 0m || ranges.TakeLast(6).Average() > atr || close > ceiling + atr) { return; }
        _level = ceiling;
        _volume = volume;
        _unit = atr;
        _remaining = 6;
    }

    protected override void OnStop()
    {
        CancelAllOrders(Config.MarketKey);
        CloseAllPositions(Config.MarketKey);
    }
}
