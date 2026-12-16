using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.Trading;

namespace Astrorehan.EthAsymmetry;

public sealed class Plugin : IPlugin
{
    public string Id => "astrorehan.eth-asymmetry";
    public string Version => typeof(Plugin).Assembly.GetName().Version!.ToString();

    public void Register(IPluginRegistry registry)
    {
        // The built-in bytex.importable provider resolves EthAsymmetry by name.
    }
}

public sealed record EthAsymmetryConfig : StrategyConfig
{
    public required CandleSeries CandleSeries { get; init; }
    public required UnixNanos FlattenAt { get; init; }
    public required decimal RiskFraction { get; init; }
}

public sealed class EthAsymmetry : Strategy<EthAsymmetryConfig>
{
    private const long Interval = 4 * UnixNanos.NanosPerHour;
    private AsymmetryWindow _window = new();
    private UnixNanos? _lastBar;
    private UnixNanos _deadline;
    private decimal _stop;
    private MarketKey Market => Config.CandleSeries.MarketKey;

    public EthAsymmetry(EthAsymmetryConfig config) : base(config)
    {
        if (config.CandleSeries.Spec.IntervalNanos != Interval)
        {
            throw new ArgumentException("Expected four-hour candles.", nameof(config));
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

        _window = new AsymmetryWindow();
        _lastBar = null;
        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        if (bar.IsRevision || bar.EventTime <= _lastBar)
        {
            return;
        }
        if (bar.EventTime >= Config.FlattenAt)
        {
            Flatten();
            return;
        }
        if (_lastBar is { } last && bar.EventTime != last.AddNanos(Interval))
        {
            Flatten();
            _window = new AsymmetryWindow();
        }
        _lastBar = bar.EventTime;

        decimal close = bar.Close.Value;
        var (side, range) = _window.Observe(bar.High.Value, bar.Low.Value, close, bar.Volume.Value);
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
    }
}
