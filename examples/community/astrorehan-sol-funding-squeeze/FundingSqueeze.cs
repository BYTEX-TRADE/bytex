using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.Trading;

namespace Astrorehan.FundingSqueeze;

public sealed class Plugin : IPlugin
{
    public string Id => "astrorehan.sol-funding-squeeze";
    public string Version => typeof(Plugin).Assembly.GetName().Version!.ToString();

    public void Register(IPluginRegistry registry)
    {
        // bytex.importable loads the strategy by its configured type name.
    }
}

public sealed record FundingSqueezeConfig : StrategyConfig
{
    public required CandleSeries CandleSeries { get; init; }
    public required UnixNanos FlattenAt { get; init; }
    public required decimal RiskFraction { get; init; }
}

public sealed class FundingSqueeze : Strategy<FundingSqueezeConfig>
{
    private const long BarLength = 4 * UnixNanos.NanosPerHour;
    private readonly Queue<FundingRateUpdate> _rates = new();
    private Squeeze _signal = new();
    private UnixNanos? _lastBar;
    private UnixNanos _deadline;
    private decimal _stop;
    private decimal _target;
    private MarketKey Market => Config.CandleSeries.MarketKey;

    public FundingSqueeze(FundingSqueezeConfig config) : base(config)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(config.RiskFraction);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(config.RiskFraction, 1m);
        if (config.CandleSeries.Spec.IntervalNanos != BarLength)
        {
            throw new ArgumentException("Expected four-hour bars.", nameof(config));
        }
    }

    protected override void OnStart()
    {
        if (Cache.Instrument(Market) is not CryptoPerpetual { IsInverse: false })
        {
            throw new InvalidOperationException("Expected a linear perpetual.");
        }

        _rates.Clear();
        _lastBar = null;
        _signal = new Squeeze();
        SubscribeBars(Config.CandleSeries);
        SubscribeFundingRates(Market);
    }

    protected override void OnFundingRate(FundingRateUpdate update)
    {
        if (_rates.Count > 0 && update.EventTime <= _rates.Last().EventTime)
        {
            return;
        }

        _rates.Enqueue(update);
        if (_rates.Count > 2)
        {
            _rates.Dequeue();
        }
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

        if (_lastBar is { } last && bar.EventTime != last.AddNanos(BarLength))
        {
            _signal = new Squeeze();
            Flatten();
        }
        _lastBar = bar.EventTime;

        // Ignore a simultaneous settlement even if the funding feed arrives first.
        decimal funding = 0m;
        foreach (var rate in _rates)
        {
            if (rate.EventTime < bar.EventTime && bar.EventTime <= rate.EventTime.AddNanos(2 * BarLength))
            {
                funding = rate.Rate;
            }
        }

        var entry = _signal.Observe(bar.High.Value, bar.Low.Value, bar.Close.Value, funding);
        if (Cache.OrdersInflight(strategyId: StrategyId).Count > 0 || Cache.OrdersOpen(strategyId: StrategyId).Count > 0)
        {
            return;
        }

        var position = Cache.PositionsOpen(marketKey: Market, strategyId: StrategyId).SingleOrDefault();
        if (position is not null)
        {
            decimal price = bar.Close.Value;
            bool exit = position.IsLong ? price <= _stop || price >= _target : price >= _stop || price <= _target;
            if (exit || bar.EventTime >= _deadline)
            {
                ClosePosition(position);
            }
        }
        else if (entry is { } setup && setup.Distance > 0m && bar.Close.Value > 0m)
        {
            Enter(bar, setup.Side, setup.Distance);
        }
    }

    private void Enter(Bar bar, int side, decimal distance)
    {
        Instrument instrument = Cache.Instrument(Market)!;
        decimal balance = Portfolio.Account(Market.Venue)?.BalanceTotal(instrument.SettlementCurrency)?.Amount ?? 0m;
        if (balance <= 0m)
        {
            return;
        }

        decimal units = Math.Min(balance * Config.RiskFraction / distance, 0.5m * balance / bar.Close.Value);
        Quantity size = instrument.MakeQuantity(units / instrument.Multiplier.Value);
        if (size.IsZero || size < instrument.MinQuantity || size > instrument.MaxQuantity
            || instrument.NotionalValue(size, bar.Close) < instrument.MinNotional)
        {
            return;
        }

        _stop = bar.Close.Value - side * distance;
        _target = bar.Close.Value + side * 2m * distance;
        _deadline = bar.EventTime.AddNanos(12 * BarLength);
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
        UnsubscribeFundingRates(Market);
    }
}
