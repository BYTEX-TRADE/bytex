using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Microsoft.Extensions.Logging;

namespace Bytex.Community.KamaVolatilityRegime;

public sealed record KamaVolatilityRegimeConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    /// <summary>KAMA period of the signal average.</summary>
    public int KamaPeriod { get; init; } = 10;

    /// <summary>KAMA period of the slow regime average.</summary>
    public int RegimePeriod { get; init; } = 200;

    public int FastPeriod { get; init; } = 2;

    public int SlowPeriod { get; init; } = 30;

    /// <summary>Bars over which the signal KAMA must be rising.</summary>
    public int SlopeLookback { get; init; } = 6;

    /// <summary>Bars over which the regime KAMA must be rising.</summary>
    public int RegimeSlopeLookback { get; init; } = 12;

    public int AtrPeriod { get; init; } = 14;

    /// <summary>Initial stop distance in ATRs below the signal close.</summary>
    public decimal StopAtr { get; init; } = 2.0m;

    /// <summary>Fraction of free quote balance lost if the initial stop is hit.</summary>
    public decimal RiskFraction { get; init; } = 0.01m;

    /// <summary>Maximum position notional as a fraction of free quote balance.</summary>
    public decimal MaxNotionalFraction { get; init; } = 0.95m;

    /// <summary>Bars to wait after a losing position closes before entering again.</summary>
    public int CooldownBars { get; init; } = 3;

    /// <summary>Minimum efficiency ratio of the signal KAMA to enter. 0 disables the gate.</summary>
    public decimal MinEfficiency { get; init; } = 0m;

    /// <summary>Control switch: when false the slow regime filter is ignored.</summary>
    public bool UseRegimeFilter { get; init; } = true;

    /// <summary>
    /// When true (default) entries and signal exits rest a limit order at the signal close for
    /// <see cref="LimitWaitBars"/> bars, and fall back to a market order if it has not filled.
    /// When false every entry and signal exit is a market order.
    /// </summary>
    public bool UseLimitOrders { get; init; } = true;

    /// <summary>Bars a resting limit order may wait before it is cancelled (entry) or replaced by a market order (exit).</summary>
    public int LimitWaitBars { get; init; } = 2;
}

/// <summary>
/// Long-only spot strategy. Enters when the close is above a rising Kaufman adaptive moving
/// average while a slow KAMA (the regime) is itself rising, sizes the position so that the
/// initial ATR stop costs a fixed fraction of the balance, rests that stop at the venue, and
/// exits when a bar closes back below the signal KAMA.
/// </summary>
public sealed class KamaVolatilityRegime : Strategy<KamaVolatilityRegimeConfig>
{
    private readonly KaufmanAverage _signal;
    private readonly KaufmanAverage _regime;
    private readonly WilderAtr _atr;
    private readonly Queue<decimal> _signalHistory = new();
    private readonly Queue<decimal> _regimeHistory = new();

    private Instrument? _instrument;
    private StopMarketOrder? _stopOrder;
    private decimal _pendingStopDistance;
    private int _cooldownLeft;
    private bool _exitPending;
    private LimitOrder? _entryLimit;
    private LimitOrder? _exitLimit;
    private int _entryWaitLeft;
    private int _exitWaitLeft;
    private decimal _signalClose;

    public KamaVolatilityRegime(KamaVolatilityRegimeConfig config)
        : base(config)
    {
        _signal = new KaufmanAverage(config.KamaPeriod, config.FastPeriod, config.SlowPeriod);
        _regime = new KaufmanAverage(config.RegimePeriod, config.FastPeriod, config.SlowPeriod);
        _atr = new WilderAtr(config.AtrPeriod);
    }

    protected override void OnStart()
    {
        _instrument = Cache.Instrument(Config.MarketKey);
        if (_instrument is null)
        {
            Log.LogError("Instrument {MarketKey} not found. No bars will be subscribed.", Config.MarketKey);
            return;
        }

        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        if (_instrument is null || bar.CandleSeries != Config.CandleSeries)
        {
            return;
        }

        decimal close = bar.Close.Value;
        _signal.Update(close);
        _regime.Update(close);
        _atr.Update(bar.High.Value, bar.Low.Value, close);

        if (_cooldownLeft > 0)
        {
            _cooldownLeft--;
        }

        ManageRestingLimits();

        if (!_signal.IsInitialized || !_regime.IsInitialized || !_atr.IsInitialized)
        {
            return;
        }

        _signalHistory.Enqueue(_signal.Value);
        _regimeHistory.Enqueue(_regime.Value);
        while (_signalHistory.Count > Config.SlopeLookback + 1)
        {
            _signalHistory.Dequeue();
        }

        while (_regimeHistory.Count > Config.RegimeSlopeLookback + 1)
        {
            _regimeHistory.Dequeue();
        }

        bool long_ = Portfolio.IsNetLong(Config.MarketKey);
        if (long_)
        {
            if (!_exitPending && _exitLimit is null && close < _signal.Value)
            {
                _exitPending = true;
                CancelStop();
                if (Config.UseLimitOrders)
                {
                    decimal held = Portfolio.NetPosition(Config.MarketKey);
                    _exitLimit = OrderFactory.Limit(Config.MarketKey, OrderSide.Sell, _instrument.MakeQuantity(held), _instrument.MakePrice(close), reduceOnly: true);
                    _exitWaitLeft = Config.LimitWaitBars;
                    SubmitOrder(_exitLimit);
                }
                else
                {
                    CloseAllPositions(Config.MarketKey);
                }
            }

            return;
        }

        if (_signalHistory.Count < Config.SlopeLookback + 1 || _regimeHistory.Count < Config.RegimeSlopeLookback + 1)
        {
            return;
        }

        if (_cooldownLeft > 0 || _exitPending || _entryLimit is not null || HasOpenOrders())
        {
            return;
        }

        decimal signalSlope = _signal.Value - _signalHistory.Peek();
        decimal regimeSlope = _regime.Value - _regimeHistory.Peek();
        bool regimeOk = !Config.UseRegimeFilter || regimeSlope > 0m;
        if (!(close > _signal.Value && signalSlope > 0m && regimeOk && _signal.EfficiencyRatio >= Config.MinEfficiency))
        {
            return;
        }

        decimal distance = Config.StopAtr * _atr.Value;
        if (distance <= 0m)
        {
            return;
        }

        decimal? free = Portfolio.Account(_instrument.Id.Venue)?.BalanceFree(_instrument.QuoteCurrency)?.Amount;
        if (free is not decimal balance || balance <= 0m)
        {
            return;
        }

        decimal byRisk = balance * Config.RiskFraction / distance;
        decimal byNotional = balance * Config.MaxNotionalFraction / close;
        decimal quantity = Math.Min(byRisk, byNotional);
        Quantity size = _instrument.MakeQuantity(quantity);
        if (size.Value <= 0m || (_instrument.MinQuantity is { } min && size.Value < min.Value))
        {
            return;
        }

        _pendingStopDistance = distance;
        _signalClose = close;
        if (Config.UseLimitOrders)
        {
            _entryLimit = OrderFactory.Limit(Config.MarketKey, OrderSide.Buy, size, _instrument.MakePrice(close));
            _entryWaitLeft = Config.LimitWaitBars;
            SubmitOrder(_entryLimit);
        }
        else
        {
            SubmitOrder(OrderFactory.Market(Config.MarketKey, OrderSide.Buy, size));
        }
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        if (_instrument is null || e.MarketKey != Config.MarketKey)
        {
            return;
        }

        if (e.OrderSide == OrderSide.Buy)
        {
            if (_entryLimit is not null && _entryLimit.IsClosed)
            {
                _entryLimit = null;
            }
        }

        if (e.OrderSide == OrderSide.Buy && Portfolio.IsNetLong(Config.MarketKey) && _stopOrder is null)
        {
            decimal stopPrice = e.LastPx.Value - _pendingStopDistance;
            if (stopPrice <= 0m)
            {
                return;
            }

            decimal held = Portfolio.NetPosition(Config.MarketKey);
            if (held <= 0m)
            {
                return;
            }

            _stopOrder = OrderFactory.StopMarket(Config.MarketKey, OrderSide.Sell, _instrument.MakeQuantity(held), _instrument.MakePrice(stopPrice), reduceOnly: true);
            SubmitOrder(_stopOrder);
        }
    }

    protected override void OnPositionClosed(PositionClosed e)
    {
        if (e.MarketKey != Config.MarketKey)
        {
            return;
        }

        _exitPending = false;
        _exitLimit = null;
        CancelStop();
        _stopOrder = null;
        if (e.RealizedPnl.Amount < 0m)
        {
            _cooldownLeft = Config.CooldownBars;
        }
    }

    protected override void OnStop()
    {
        if (_instrument is null)
        {
            return;
        }

        CancelAllOrders(Config.MarketKey);
        CloseAllPositions(Config.MarketKey);
    }

    /// <summary>
    /// Ages resting limit orders once per bar. An unfilled entry is withdrawn; an unfilled exit is
    /// replaced by a market order so a position is never left waiting on a price that did not trade.
    /// A partially filled entry keeps what filled and withdraws the rest, and the protective stop
    /// covers the filled quantity.
    /// </summary>
    private void ManageRestingLimits()
    {
        if (_instrument is null)
        {
            return;
        }

        if (_entryLimit is not null)
        {
            if (_entryLimit.IsClosed)
            {
                _entryLimit = null;
            }
            else if (--_entryWaitLeft <= 0)
            {
                CancelOrder(_entryLimit);
            }
        }

        if (_exitLimit is not null)
        {
            if (_exitLimit.IsClosed)
            {
                _exitLimit = null;
            }
            else if (--_exitWaitLeft <= 0)
            {
                CancelOrder(_exitLimit);
                _exitLimit = null;
                if (Portfolio.IsNetLong(Config.MarketKey))
                {
                    CloseAllPositions(Config.MarketKey);
                }
            }
        }
    }

    protected override void OnOrderCanceled(OrderCanceled e)
    {
        if (_entryLimit is not null && e.ClientOrderId == _entryLimit.ClientOrderId)
        {
            _entryLimit = null;
        }
    }

    private bool HasOpenOrders() => Cache.OrdersOpen(marketKey: Config.MarketKey).Count > 0;

    private void CancelStop()
    {
        if (_stopOrder is { IsOpen: true })
        {
            CancelOrder(_stopOrder);
        }
    }
}
