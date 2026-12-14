using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Bytex.Indicators;
using Microsoft.Extensions.Logging;

namespace Driftwork.Strategies;

public sealed record KeltnerPullbackTrendConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    public int EmaFastPeriod { get; init; } = 21;

    public int EmaSlowPeriod { get; init; } = 89;

    public int KeltnerPeriod { get; init; } = 20;

    public decimal KeltnerWidth { get; init; } = 1.5m;

    public int AtrPeriod { get; init; } = 14;

    public int AdxPeriod { get; init; } = 14;

    public decimal MinAdx { get; init; } = 18m;

    public int RsiPeriod { get; init; } = 14;

    public decimal PullbackRsiThreshold { get; init; } = 50m;

    public decimal ReclaimRsiMax { get; init; } = 72m;

    public int MfiPeriod { get; init; } = 14;

    public decimal MinMfi { get; init; } = 42m;

    public int SupertrendPeriod { get; init; } = 10;

    public decimal SupertrendMultiplier { get; init; } = 3.0m;

    public decimal RiskPerTradeFraction { get; init; } = 0.015m;

    public decimal MaxAllocationFraction { get; init; } = 0.65m;

    public decimal FeeBufferFraction { get; init; } = 0.002m;

    public decimal StopAtrMultiple { get; init; } = 2.5m;

    public decimal TrailActivationR { get; init; } = 1.2m;

    public decimal TrailAtrMultiple { get; init; } = 2.2m;

    public decimal TightTrailR { get; init; } = 2.5m;

    public decimal TightTrailAtrMultiple { get; init; } = 1.5m;

    public int CooldownBars { get; init; } = 3;
}

/// <summary>
/// Long-only regime-filtered Keltner pullback trend strategy using pure decimal arithmetic.
/// Enters when a macro uptrend (EMA21 > EMA89, ADX >= threshold, +DI > -DI, Supertrend bullish)
/// pulls back into the Keltner mean / RSI reset zone and reclaims above the Keltner middle band
/// and prior bar high with Money Flow Index confirmation.
/// </summary>
public sealed class KeltnerPullbackTrend : Strategy<KeltnerPullbackTrendConfig>
{
    private readonly ExponentialMovingAverage _emaFast;
    private readonly ExponentialMovingAverage _emaSlow;
    private readonly KeltnerChannel _keltner;
    private readonly AverageTrueRange _atr;
    private readonly AverageDirectionalIndex _adx;
    private readonly RelativeStrengthIndex _rsi;
    private readonly MoneyFlowIndex _mfi;
    private readonly Supertrend _supertrend;

    private Instrument? _instrument;
    private bool _pullbackArmed;
    private int _cooldownRemaining;
    private decimal _prevHigh;
    private decimal _prevClose;
    private bool _hasPrevBar;

    private bool _entryPending;
    private bool _exitPending;
    private decimal _entryPrice;
    private decimal _initialStop;
    private decimal _initialRisk;
    private decimal _trailingStop;
    private decimal _highestCloseSinceEntry;

    public KeltnerPullbackTrend(KeltnerPullbackTrendConfig config)
        : base(config)
    {
        _emaFast = new ExponentialMovingAverage(config.EmaFastPeriod);
        _emaSlow = new ExponentialMovingAverage(config.EmaSlowPeriod);
        _keltner = new KeltnerChannel(config.KeltnerPeriod, config.KeltnerWidth, config.AtrPeriod);
        _atr = new AverageTrueRange(config.AtrPeriod);
        _adx = new AverageDirectionalIndex(config.AdxPeriod);
        _rsi = new RelativeStrengthIndex(config.RsiPeriod);
        _mfi = new MoneyFlowIndex(config.MfiPeriod);
        _supertrend = new Supertrend(config.SupertrendPeriod, config.SupertrendMultiplier);
    }

    protected override void OnStart()
    {
        _instrument = Cache.Instrument(Config.MarketKey);
        if (_instrument is null)
        {
            Log.LogError("Instrument {MarketKey} not found; stopping", Config.MarketKey);
            Stop();
            return;
        }

        RegisterIndicatorForBars(Config.CandleSeries, _emaFast);
        RegisterIndicatorForBars(Config.CandleSeries, _emaSlow);
        RegisterIndicatorForBars(Config.CandleSeries, _keltner);
        RegisterIndicatorForBars(Config.CandleSeries, _atr);
        RegisterIndicatorForBars(Config.CandleSeries, _adx);
        RegisterIndicatorForBars(Config.CandleSeries, _rsi);
        RegisterIndicatorForBars(Config.CandleSeries, _mfi);
        RegisterIndicatorForBars(Config.CandleSeries, _supertrend);
        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnReset()
    {
        base.OnReset();
        _emaFast.Reset();
        _emaSlow.Reset();
        _keltner.Reset();
        _atr.Reset();
        _adx.Reset();
        _rsi.Reset();
        _mfi.Reset();
        _supertrend.Reset();
        _pullbackArmed = false;
        _cooldownRemaining = 0;
        _prevHigh = 0m;
        _prevClose = 0m;
        _hasPrevBar = false;
        ResetTradeState();
    }

    protected override void OnBar(Bar bar)
    {
        if (_instrument is null)
        {
            return;
        }

        decimal close = bar.Close.Value;
        decimal high = bar.High.Value;
        decimal low = bar.Low.Value;

        if (!_emaFast.IsInitialized
            || !_emaSlow.IsInitialized
            || !_keltner.IsInitialized
            || !_atr.IsInitialized
            || !_adx.IsInitialized
            || !_rsi.IsInitialized
            || !_mfi.IsInitialized
            || !_supertrend.IsInitialized)
        {
            _prevHigh = high;
            _prevClose = close;
            _hasPrevBar = true;
            return;
        }

        if (_cooldownRemaining > 0)
        {
            _cooldownRemaining--;
        }

        bool isFlat = Portfolio.IsFlat(Config.MarketKey);
        if (!isFlat && !_exitPending)
        {
            ManageOpenPosition(close, low);
        }
        else if (isFlat && !_entryPending)
        {
            EvaluateEntry(close, low);
        }

        _prevHigh = high;
        _prevClose = close;
        _hasPrevBar = true;
    }

    private void ManageOpenPosition(decimal close, decimal low)
    {
        if (close > _highestCloseSinceEntry)
        {
            _highestCloseSinceEntry = close;
        }

        if (_initialRisk > 0m && _atr.Value > 0m)
        {
            decimal unrealizedR = (close - _entryPrice) / _initialRisk;
            if (unrealizedR >= Config.TightTrailR)
            {
                decimal tight = _highestCloseSinceEntry - (Config.TightTrailAtrMultiple * _atr.Value);
                if (tight > _trailingStop)
                {
                    _trailingStop = tight;
                }
            }
            else if (unrealizedR >= Config.TrailActivationR)
            {
                decimal trail = _highestCloseSinceEntry - (Config.TrailAtrMultiple * _atr.Value);
                if (trail > _trailingStop)
                {
                    _trailingStop = trail;
                }
            }
        }

        decimal effectiveStop = Math.Max(_initialStop, _trailingStop);
        bool stopHit = close <= effectiveStop || low <= _initialStop;
        bool trendBroken = _supertrend.Direction < 0 || _emaFast.Value < _emaSlow.Value;

        if (stopHit || trendBroken)
        {
            _exitPending = true;
            CloseAllPositions(Config.MarketKey);
        }
    }

    private void EvaluateEntry(decimal close, decimal low)
    {
        bool macroUptrend = _emaFast.Value > _emaSlow.Value
            && close > _emaSlow.Value
            && _supertrend.Direction > 0
            && _adx.Value >= Config.MinAdx
            && _adx.PlusDi > _adx.MinusDi;

        if (!macroUptrend)
        {
            _pullbackArmed = false;
            return;
        }

        if (_hasPrevBar && (_prevClose <= _keltner.Middle || low <= _keltner.Middle || _rsi.Value <= Config.PullbackRsiThreshold))
        {
            _pullbackArmed = true;
        }

        if (!_pullbackArmed || _cooldownRemaining > 0 || !_hasPrevBar)
        {
            return;
        }

        bool reclaimed = close > _keltner.Middle && close > _prevHigh;
        bool momentumOk = _rsi.Value >= Config.PullbackRsiThreshold
            && _rsi.Value <= Config.ReclaimRsiMax
            && _mfi.Value >= Config.MinMfi;

        if (!reclaimed || !momentumOk)
        {
            return;
        }

        Quantity? size = CalculateEntrySize(close);
        if (size is not { } qty)
        {
            return;
        }

        _pullbackArmed = false;
        _entryPending = true;
        SubmitOrder(OrderFactory.Market(Config.MarketKey, OrderSide.Buy, qty));
    }

    private Quantity? CalculateEntrySize(decimal price)
    {
        if (_instrument is null || price <= 0m || _atr.Value <= 0m)
        {
            return null;
        }

        Account? account = Portfolio.Account(Config.MarketKey.Venue);
        decimal freeQuote = account?.BalanceFree(_instrument.QuoteCurrency)?.Amount ?? 0m;
        if (freeQuote <= 0m)
        {
            return null;
        }

        decimal stopDistance = Config.StopAtrMultiple * _atr.Value;
        if (stopDistance <= 0m)
        {
            return null;
        }

        decimal riskBudget = freeQuote * Config.RiskPerTradeFraction;
        decimal riskQty = riskBudget / (stopDistance * _instrument.Multiplier.Value);

        decimal spendable = freeQuote * Config.MaxAllocationFraction * (1m - Config.FeeBufferFraction);
        decimal maxQty = spendable / (price * _instrument.Multiplier.Value);

        decimal rawQty = Math.Min(riskQty, maxQty);
        Quantity qty = _instrument.MakeQuantity(rawQty, roundDown: true);
        if (qty.IsZero)
        {
            return null;
        }

        if (_instrument.MinQuantity is { } minQty && qty < minQty)
        {
            return null;
        }

        if (_instrument.MinNotional is { } minNotional && _instrument.NotionalValue(qty, _instrument.MakePrice(price)).Amount < minNotional.Amount)
        {
            return null;
        }

        return qty;
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        if (e.OrderSide == OrderSide.Buy)
        {
            _entryPending = false;
            _entryPrice = e.LastPx.Value;
            _highestCloseSinceEntry = _entryPrice;
            _initialRisk = _atr.Value > 0m ? Config.StopAtrMultiple * _atr.Value : _entryPrice * 0.05m;
            _initialStop = _entryPrice - _initialRisk;
            _trailingStop = _initialStop;
            Log.LogInformation("Opened long {Qty} @ {Px}, stop={Stop:F2}", e.LastQty, e.LastPx, _initialStop);
        }
        else
        {
            _exitPending = false;
            Log.LogInformation("Closed long {Qty} @ {Px}", e.LastQty, e.LastPx);
        }
    }

    protected override void OnOrderRejected(OrderRejected e)
    {
        _entryPending = false;
        _exitPending = false;
    }

    protected override void OnOrderCanceled(OrderCanceled e)
    {
        _entryPending = false;
        _exitPending = false;
    }

    protected override void OnPositionClosed(PositionClosed e)
    {
        if (e.RealizedPnl.Amount < 0m)
        {
            _cooldownRemaining = Config.CooldownBars;
        }

        ResetTradeState();
    }

    protected override void OnStop()
    {
        CancelAllOrders(Config.MarketKey);
        CloseAllPositions(Config.MarketKey);
    }

    private void ResetTradeState()
    {
        _entryPending = false;
        _exitPending = false;
        _entryPrice = 0m;
        _initialStop = 0m;
        _initialRisk = 0m;
        _trailingStop = 0m;
        _highestCloseSinceEntry = 0m;
    }
}
