using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.Trading;

namespace Astrorehan.BtcImpulse;

public sealed class Plugin : IPlugin
{
    public string Id => "astrorehan.btc-impulse";
    public string Version => typeof(Plugin).Assembly.GetName().Version!.ToString();

    public void Register(IPluginRegistry registry)
    {
        // The built-in bytex.importable provider resolves BtcImpulse by name.
    }
}

public sealed record BtcImpulseConfig : StrategyConfig
{
    public required CandleSeries CandleSeries { get; init; }
    public required CandleSeries ConfirmationSeries { get; init; }
    public required UnixNanos FlattenAt { get; init; }
    public required decimal RiskFraction { get; init; }
}

public sealed class BtcImpulse : Strategy<BtcImpulseConfig>
{
    private const long Interval = 4 * UnixNanos.NanosPerHour;
    private ImpulseWindow _window = new();
    private Bar? _pending;
    private UnixNanos? _lastBar;
    private UnixNanos _deadline;
    private decimal _stop;
    private MarketKey Market => Config.CandleSeries.MarketKey;

    public BtcImpulse(BtcImpulseConfig config) : base(config)
    {
        if (config.CandleSeries.Spec.IntervalNanos != Interval || config.ConfirmationSeries.Spec.IntervalNanos != Interval
            || config.CandleSeries.MarketKey == config.ConfirmationSeries.MarketKey)
        {
            throw new ArgumentException("Expected four-hour candles for two distinct markets.", nameof(config));
        }
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(config.RiskFraction);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(config.RiskFraction, 1m);
    }

    protected override void OnStart()
    {
        if (Cache.Instrument(Market) is not CryptoPerpetual { IsInverse: false })
        {
            throw new InvalidOperationException("Expected a linear perpetual.");
        }

        _window = new ImpulseWindow();
        _lastBar = null;
        _pending = null;
        SubscribeBars(Config.ConfirmationSeries);
        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        if (bar.IsRevision || bar.EventTime <= _lastBar
            || (bar.CandleSeries != Config.CandleSeries && bar.CandleSeries != Config.ConfirmationSeries))
        {
            return;
        }
        if (bar.EventTime >= Config.FlattenAt)
        {
            _lastBar = bar.EventTime;
            _pending = null;
            Flatten();
            return;
        }

        // At most one unmatched bar in a time-ordered replay. Never carry a
        // confirmation close across timestamps, even if a feed goes silent.
        if (_pending is not { } other || bar.EventTime > other.EventTime)
        {
            if (_pending is not null || (_lastBar is { } last && bar.EventTime != last.AddNanos(Interval)))
            {
                Flatten();
                _window = new ImpulseWindow();
            }

            _pending = bar;
            return;
        }
        if (bar.EventTime != other.EventTime || bar.CandleSeries == other.CandleSeries)
        {
            return;
        }

        _lastBar = bar.EventTime;
        _pending = null;
        if (bar.CandleSeries == Config.CandleSeries)
        {
            Evaluate(bar, other.Close.Value);
        }
        else
        {
            Evaluate(other, bar.Close.Value);
        }
    }

    private void Evaluate(Bar bar, decimal confirmation)
    {
        decimal close = bar.Close.Value;
        var (side, range) = _window.Update(new Snapshot(bar.High.Value, bar.Low.Value, close, confirmation));
        if (Cache.OrdersInflight(strategyId: StrategyId).Count > 0 || Cache.OrdersOpen(strategyId: StrategyId).Count > 0)
        {
            return;
        }

        var position = Cache.PositionsOpen(marketKey: Market, strategyId: StrategyId).SingleOrDefault();
        if (position is not null)
        {
            // Test the previous stop before tightening it for the next close.
            if (bar.EventTime >= _deadline || (position.IsLong ? close <= _stop : close >= _stop))
            {
                ClosePosition(position);
            }
            else
            {
                _stop = position.IsLong ? Math.Max(_stop, close - 2m * range) : Math.Min(_stop, close + 2m * range);
            }
        }
        else if (side != 0 && close > 0m && range > 0m)
        {
            Enter(bar, side, 1.5m * range);
        }
    }

    private void Enter(Bar bar, int side, decimal distance)
    {
        Instrument contract = Cache.Instrument(Market)!;
        decimal balance = Portfolio.Account(Market.Venue)?.BalanceTotal(contract.SettlementCurrency)?.Amount ?? 0m;
        if (balance <= 0m)
        {
            return;
        }

        decimal units = Math.Min(balance * Config.RiskFraction / distance, balance * 0.5m / bar.Close.Value);
        Quantity size = contract.MakeQuantity(units / contract.Multiplier.Value);
        if (size.IsZero || size < contract.MinQuantity || size > contract.MaxQuantity
            || contract.NotionalValue(size, bar.Close) < contract.MinNotional)
        {
            return;
        }

        _stop = bar.Close.Value - side * distance;
        _deadline = bar.EventTime.AddNanos(30 * Interval);
        SubmitOrder(OrderFactory.Market(Market, side > 0 ? OrderSide.Buy : OrderSide.Sell, size));
    }

    private void Flatten()
    {
        CancelAllOrders(Market);
        CloseAllPositions(Market);
    }

    protected override void OnStop()
    {
        Flatten();
        UnsubscribeBars(Config.CandleSeries);
        UnsubscribeBars(Config.ConfirmationSeries);
    }
}
