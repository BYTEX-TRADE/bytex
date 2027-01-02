using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.Trading;

namespace Community.SellPressureExhaustion;

public sealed class SellPressurePlugin : IPlugin
{
    public string Id => "community.sell-pressure-exhaustion";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
        // bytex.importable discovers the strategy by its full type name.
    }
}

public sealed record SellPressureConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    public decimal EntryBudget { get; init; } = 1_000m;

    public int TimeStopBars { get; init; } = 12;

    /// <summary>Research control only: omit the D/V test, not the red-volume or risk filters.</summary>
    public bool SkipAttenuation { get; init; }
}

/// <summary>Long-only reversal example for a bar-driven simulated cash venue.</summary>
public sealed class SellPressureStrategy : Strategy<SellPressureConfig>
{
    private const int Half = 6;
    private const long HourNanos = 3_600_000_000_000;
    private readonly List<Bar> _window = new(2 * Half);
    private Instrument _instrument = null!;
    private UnixNanos? _lastClose;
    private UnixNanos? _entryBarClose;
    private decimal _floor;
    private string? _exitReason;

    public SellPressureStrategy(SellPressureConfig config) : base(config)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(config.EntryBudget);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(config.TimeStopBars);
        if (config.CandleSeries.MarketKey != config.MarketKey || !config.CandleSeries.Spec.IsTimeAggregated
            || config.CandleSeries.Spec.IntervalNanos != HourNanos || config.CandleSeries.Spec.PriceType != PriceType.Last)
        {
            throw new ArgumentException("Use a matching one-hour last-price candle series.", nameof(config));
        }
    }

    protected override void OnStart()
    {
        if (RunningIn != TradingEnvironment.Backtest)
        {
            throw new InvalidOperationException("This example requires simulated bar-open matching in a backtest.");
        }

        _instrument = Cache.Instrument(Config.MarketKey)
            ?? throw new InvalidOperationException($"Missing instrument: {Config.MarketKey}");
        if (_instrument.InstrumentClass != InstrumentClass.Spot || _instrument.Multiplier.Value != 1m
            || !Portfolio.IsFlat(Config.MarketKey))
        {
            throw new InvalidOperationException("Use a dedicated, initially flat, unit-multiplier spot market.");
        }
        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        if (bar.IsRevision || bar.CandleSeries != Config.CandleSeries || _lastClose is { } last && bar.EventTime <= last)
        {
            return;
        }

        bool gap = _lastClose is { } prior && bar.EventTime.Value - prior.Value != HourNanos;
        _lastClose = bar.EventTime;
        if (gap)
        {
            _window.Clear();
        }
        if (_window.Count == 2 * Half)
        {
            _window.RemoveAt(0);
        }
        _window.Add(bar);

        if (Cache.OrdersOpen(marketKey: Config.MarketKey, strategyId: StrategyId).Count != 0 ||
            Cache.OrdersInflight(marketKey: Config.MarketKey, strategyId: StrategyId).Count != 0)
        {
            return;
        }

        // Portfolio.NetPosition aggregates all strategies. Never size an exit from someone else's BTC.
        decimal net = Cache.PositionsOpen(marketKey: Config.MarketKey, strategyId: StrategyId)
            .Sum(position => position.SignedQuantity);
        if (net > 0m)
        {
            if (gap)
            {
                _exitReason ??= "data-gap";
            }
            if (bar.Close.Value < _floor)
            {
                _exitReason ??= "floor-breach";
            }
            if (_entryBarClose is { } firstFill &&
                (bar.EventTime.Value - firstFill.Value) / HourNanos >= Config.TimeStopBars - 1L)
            {
                _exitReason ??= "time-stop";
            }
            if (_exitReason is { } reason)
            {
                // MarketToLimit is unpriced at the opening bell; MarketOrder does not support AtTheOpen.
                SubmitOrder(OrderFactory.MarketToLimit(Config.MarketKey, OrderSide.Sell,
                    _instrument.MakeQuantity(net), TimeInForce.AtTheOpen, reduceOnly: true, tags: [$"exit:{reason}"]));
            }
            return;
        }

        if (net != 0m || !Portfolio.IsFlat(Config.MarketKey))
        {
            return;
        }

        _entryBarClose = null;
        _exitReason = null;
        if (_window.Count != 2 * Half || EntryFloor() is not { } floor)
        {
            return;
        }

        // Round the limit down before sizing, so entry notional cannot exceed the configured quote budget.
        decimal cap = bar.Close.Value * 1.005m;
        decimal tick = _instrument.PriceIncrement.Value;
        Price limit = _instrument.MakePrice(cap - cap % tick);
        if (limit.Value <= 0m)
        {
            return;
        }
        Quantity size = _instrument.MakeQuantity(Config.EntryBudget / limit.Value);
        // Like OrderPolicy, check a limit order at its own price, not at the preceding close.
        if (size.IsZero || _instrument.MinQuantity is { } minimum && size.Value < minimum.Value
            || _instrument.MinNotional is { } minNotional && minNotional.Currency == _instrument.QuoteCurrency
                && _instrument.NotionalValue(size, limit).Amount < minNotional.Amount)
        {
            return;
        }

        _floor = floor;
        var entry = OrderFactory.Limit(Config.MarketKey, OrderSide.Buy, size, limit,
            TimeInForce.AtTheOpen, tags: ["pressure-exhaustion"]);
        SubmitOrder(entry);

        // AtTheOpen alone waits for the next *observed* bar. The exchange matches before OnBar,
        // so cancel on the simulation clock just after the expected bar timestamp if it never came.
        SetTimeAlert("entry-deadline", bar.EventTime.AddNanos(HourNanos + 1), _ =>
        {
            if (Cache.Order(entry.ClientOrderId) is { IsOpen: true } pending)
            {
                CancelOrder(pending);
            }
        });
    }

    protected override void OnOrderFilled(OrderFilled fill)
    {
        if (fill.IsBuy)
        {
            _entryBarClose ??= fill.EventTime;
        }
        else
        {
            // Do not form a new entry from the same candle as any exit fill.
            _window.Clear();
            if (Portfolio.IsFlat(Config.MarketKey))
            {
                _entryBarClose = null;
                _exitReason = null;
            }
        }
    }

    protected override void OnReset()
    {
        base.OnReset();
        _window.Clear();
        _lastClose = null;
        _entryBarClose = null;
        _exitReason = null;
        _floor = 0m;
    }

    private decimal? EntryFloor()
    {
        decimal firstOpen = _window[0].Open.Value;
        decimal splitClose = _window[Half - 1].Close.Value;
        decimal close = _window[^1].Close.Value;
        if (firstOpen <= 0m || splitClose > firstOpen * 0.99m || close <= splitClose)
        {
            return null;
        }

        var before = Pressure(0);
        var after = Pressure(Half);
        // Compare crosswise without dividing by red-candle base volume or rounding the ratio.
        if (before.Count < 2 || after.Count < 2 || after.Volume < before.Volume
            || (!Config.SkipAttenuation
                && after.BodySum * before.Volume > 0.5m * before.BodySum * after.Volume))
        {
            return null;
        }

        decimal floor = after.Low;
        return floor >= close * 0.96m ? floor : null;
    }

    private (int Count, decimal Volume, decimal BodySum, decimal Low) Pressure(int start)
    {
        int count = 0;
        decimal volume = 0m;
        decimal bodySum = 0m;
        decimal low = decimal.MaxValue;
        for (int i = start; i < start + Half; i++)
        {
            Bar bar = _window[i];
            low = Math.Min(low, bar.Low.Value);
            if (bar.Open.Value > bar.Close.Value && bar.Open.Value > 0m && bar.Volume.Value > 0m)
            {
                count++;
                volume += bar.Volume.Value;
                bodySum += (bar.Open.Value - bar.Close.Value) / bar.Open.Value;
            }
        }
        return (count, volume, bodySum, low);
    }
}
