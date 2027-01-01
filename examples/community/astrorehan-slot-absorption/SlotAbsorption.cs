using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.Trading;

namespace Astrorehan.SlotAbsorption;

public sealed class Plugin : IPlugin
{
    public string Id => "astrorehan.slot-absorption";
    public string Version => typeof(Plugin).Assembly.GetName().Version!.ToString();

    public void Register(IPluginRegistry registry)
    {
        // bytex.importable loads the strategy by its qualified type name.
    }
}

public sealed record SlotAbsorptionConfig : StrategyConfig
{
    public required CandleSeries CandleSeries { get; init; }
    public required UnixNanos FlattenAt { get; init; }
    public required decimal RiskFraction { get; init; }
}

public sealed class SlotAbsorption : Strategy<SlotAbsorptionConfig>
{
    private Signal _signal = new();
    private decimal _stop;
    private decimal _target;
    private UnixNanos _expires;
    private UnixNanos _previous;
    private MarketKey Market => Config.CandleSeries.MarketKey;

    public SlotAbsorption(SlotAbsorptionConfig config) : base(config)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(config.RiskFraction);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(config.RiskFraction, 1m);
    }

    protected override void OnStart()
    {
        if (Cache.Instrument(Market) is not CryptoPerpetual { IsInverse: false }
            || Config.CandleSeries.Spec.IntervalNanos != 4 * UnixNanos.NanosPerHour)
        {
            throw new InvalidOperationException("Expected four-hour bars for a linear perpetual.");
        }

        _previous = UnixNanos.Zero;
        _signal = new Signal();
        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        if (bar.EventTime >= Config.FlattenAt)
        {
            Flatten();
            return;
        }

        if (bar.IsRevision || bar.EventTime <= _previous)
        {
            return;
        }

        if (_previous != UnixNanos.Zero && bar.EventTime != _previous.AddNanos(Config.CandleSeries.Spec.IntervalNanos))
        {
            _signal = new Signal();
            Flatten();
        }

        _previous = bar.EventTime;
        decimal close = bar.Close.Value;
        var entry = _signal.Update(bar.EventTime.ToDateTimeOffset(), bar.High.Value, bar.Low.Value, close, bar.Volume.Value);
        if (Cache.OrdersInflight(marketKey: Market, strategyId: StrategyId).Count > 0
            || Cache.OrdersOpen(marketKey: Market, strategyId: StrategyId).Count > 0)
        {
            return;
        }

        Position? position = Cache.PositionsOpen(marketKey: Market, strategyId: StrategyId).SingleOrDefault();
        if (position is not null)
        {
            bool outside = position.IsLong ? close <= _stop || close >= _target : close >= _stop || close <= _target;
            if (outside || bar.EventTime >= _expires)
            {
                ClosePosition(position);
            }
            return;
        }

        if (entry is not { } setup || close <= 0m)
        {
            return;
        }

        Instrument instrument = Cache.Instrument(Market)!;
        decimal balance = Portfolio.Account(Market.Venue)?.BalanceTotal(instrument.SettlementCurrency)?.Amount ?? 0m;
        decimal distance = setup.Direction * (close - setup.Stop);
        if (balance <= 0m || distance <= 0m)
        {
            return;
        }

        decimal units = Math.Min(balance * Config.RiskFraction / distance, 0.5m * balance / close);
        Quantity size = instrument.MakeQuantity(units / instrument.Multiplier.Value);
        if (size.IsZero || size < instrument.MinQuantity || size > instrument.MaxQuantity
            || instrument.NotionalValue(size, bar.Close) < instrument.MinNotional)
        {
            return;
        }

        _stop = setup.Stop;
        _target = close + setup.Direction * 2m * distance;
        _expires = UnixNanos.FromDateTimeOffset(setup.Expiry);
        SubmitOrder(OrderFactory.Market(Market, setup.Direction > 0 ? OrderSide.Buy : OrderSide.Sell, size));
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
