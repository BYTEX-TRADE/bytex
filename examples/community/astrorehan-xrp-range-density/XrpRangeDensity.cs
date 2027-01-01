using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.Trading;

namespace Astrorehan.XrpRangeDensity;

public sealed class Plugin : IPlugin
{
    public string Id => "astrorehan.xrp-range-density";
    public string Version => typeof(Plugin).Assembly.GetName().Version!.ToString();

    public void Register(IPluginRegistry registry)
    {
        // The built-in bytex.importable provider resolves XrpRangeDensity by name.
    }
}

public sealed record XrpRangeDensityConfig : StrategyConfig
{
    public required CandleSeries CandleSeries { get; init; }
    public required UnixNanos FlattenAt { get; init; }
    public required decimal RiskFraction { get; init; }
}

public sealed class XrpRangeDensity : Strategy<XrpRangeDensityConfig>
{
    private const long Interval = 4 * UnixNanos.NanosPerHour;
    private DensityWindow _window = new();
    private UnixNanos? _lastBar;
    private UnixNanos _deadline;
    private decimal _lower;
    private decimal _upper;
    private MarketKey Market => Config.CandleSeries.MarketKey;

    public XrpRangeDensity(XrpRangeDensityConfig config) : base(config)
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

        _window = new DensityWindow();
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
            _window = new DensityWindow();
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
            if (bar.EventTime >= _deadline || close <= _lower || close >= _upper)
            {
                ClosePosition(position);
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

        _lower = bar.Close.Value - distance;
        _upper = bar.Close.Value + distance;
        _deadline = bar.EventTime.AddNanos(6 * Interval);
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
