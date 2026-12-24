using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Bytex.Indicators;
using Microsoft.Extensions.Logging;

namespace Mihnof.SqueezeVolTarget;

/// <summary>
/// Long-only spot volatility-squeeze breakout strategy with fixed-fractional ATR position sizing,
/// ratcheting Chandelier trailing stop, and stalled-breakout time stop.
/// </summary>
public sealed class SqueezeVolTargetStrategy : Strategy<SqueezeVolTargetConfig>
{
    private readonly BollingerBands _bollinger;
    private readonly KeltnerChannel _keltner;
    private readonly DonchianChannel _donchian;
    private readonly ExponentialMovingAverage _trendEma;
    private readonly AverageTrueRange _atr;
    private readonly SimpleMovingAverage _volumeSma;

    private Instrument? _instrument;

    // Squeeze state machine
    private int _consecutiveSqueezeBars;
    private int _lastQualifiedSqueezeLength;
    private int _barsSinceSqueeze;

    // Position & risk management state
    private bool _entrySubmitted;
    private bool _exitSubmitted;
    private decimal _entryPrice;
    private decimal _initialRiskPerUnit;
    private decimal _activeStop;
    private decimal _highestClose;
    private int _barsHeld;
    private int _cooldownRemaining;

    public SqueezeVolTargetStrategy(SqueezeVolTargetConfig config)
        : base(config)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(config.ChannelPeriod, 2);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.BreakoutPeriod, 2);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.TrendEmaPeriod, 2);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.AtrPeriod, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.MinSqueezeBars, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.ReleaseWindowBars, 1);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(config.RiskPerTradeFraction, 0m);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(config.RiskPerTradeFraction, 0.25m);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(config.MaxNotionalFraction, 0m);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(config.MaxNotionalFraction, 0.99m);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(config.InitialStopAtr, 0m);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(config.TrailingStopAtr, 0m);

        _bollinger = new BollingerBands(config.ChannelPeriod, config.BollingerWidth);
        _keltner = new KeltnerChannel(config.ChannelPeriod, config.KeltnerMultiplier, config.ChannelPeriod);
        _donchian = new DonchianChannel(config.BreakoutPeriod, excludeCurrent: true);
        _trendEma = new ExponentialMovingAverage(config.TrendEmaPeriod);
        _atr = new AverageTrueRange(config.AtrPeriod);
        _volumeSma = new SimpleMovingAverage(config.ChannelPeriod);
    }

    protected override void OnStart()
    {
        _instrument = Cache.Instrument(Config.MarketKey);
        if (_instrument is null)
        {
            Log.LogError("Instrument {MarketKey} not found. Strategy will remain idle.", Config.MarketKey);
            return;
        }

        RegisterIndicatorForBars(Config.CandleSeries, _bollinger);
        RegisterIndicatorForBars(Config.CandleSeries, _keltner);
        RegisterIndicatorForBars(Config.CandleSeries, _donchian);
        RegisterIndicatorForBars(Config.CandleSeries, _trendEma);
        RegisterIndicatorForBars(Config.CandleSeries, _atr);
        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        if (_instrument is null)
        {
            return;
        }

        _volumeSma.UpdateRaw(bar.Volume.Value);

        if (!IndicatorsReady())
        {
            return;
        }

        UpdateSqueezeState();

        if (_cooldownRemaining > 0)
        {
            _cooldownRemaining--;
        }

        decimal close = bar.Close.Value;
        decimal atr = _atr.Value;

        if (Portfolio.IsNetLong(Config.MarketKey))
        {
            ManageOpenPosition(bar, close, atr);
            return;
        }

        if (_entrySubmitted || _exitSubmitted || _cooldownRemaining > 0)
        {
            return;
        }

        TryEnterLong(bar, close, atr);
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        if (e.OrderSide == OrderSide.Buy)
        {
            _entrySubmitted = false;
            _entryPrice = e.LastPx.Value;
            if (_highestClose < _entryPrice)
            {
                _highestClose = _entryPrice;
            }
        }
        else if (e.OrderSide == OrderSide.Sell)
        {
            _exitSubmitted = false;
            ResetPositionState();
        }
    }

    protected override void OnOrderRejected(OrderRejected e)
    {
        _entrySubmitted = false;
        _exitSubmitted = false;
    }

    protected override void OnOrderDenied(OrderDenied e)
    {
        _entrySubmitted = false;
        _exitSubmitted = false;
    }

    protected override void OnStop()
    {
        if (_instrument is null)
        {
            return;
        }

        CancelAllOrders(Config.MarketKey);
        if (!Portfolio.IsFlat(Config.MarketKey))
        {
            CloseAllPositions(Config.MarketKey);
        }
    }

    private bool IndicatorsReady() =>
        _bollinger.IsInitialized &&
        _keltner.IsInitialized &&
        _donchian.IsInitialized &&
        _trendEma.IsInitialized &&
        _atr.IsInitialized &&
        _volumeSma.IsInitialized;

    private void UpdateSqueezeState()
    {
        bool inSqueeze = _bollinger.Upper < _keltner.Upper && _bollinger.Lower > _keltner.Lower;
        if (inSqueeze)
        {
            _consecutiveSqueezeBars++;
            _barsSinceSqueeze = 0;
            return;
        }

        if (_consecutiveSqueezeBars >= Config.MinSqueezeBars)
        {
            _lastQualifiedSqueezeLength = _consecutiveSqueezeBars;
            _barsSinceSqueeze = 1;
        }
        else if (_barsSinceSqueeze > 0)
        {
            _barsSinceSqueeze++;
            if (_barsSinceSqueeze > Config.ReleaseWindowBars)
            {
                _lastQualifiedSqueezeLength = 0;
                _barsSinceSqueeze = 0;
            }
        }

        _consecutiveSqueezeBars = 0;
    }

    private void TryEnterLong(Bar bar, decimal close, decimal atr)
    {
        if (_lastQualifiedSqueezeLength < Config.MinSqueezeBars ||
            _barsSinceSqueeze < 1 ||
            _barsSinceSqueeze > Config.ReleaseWindowBars)
        {
            return;
        }

        if (atr <= 0m || close <= 0m)
        {
            return;
        }

        bool breakout = close > _donchian.Upper;
        bool trendAligned = close > _trendEma.Value;
        bool volumeConfirmed = _volumeSma.Value > 0m && bar.Volume.Value >= Config.VolumeMultiplier * _volumeSma.Value;

        if (!breakout || !trendAligned || !volumeConfirmed)
        {
            return;
        }

        decimal stopDistance = Config.InitialStopAtr * atr;
        Quantity? qty = ComputeVolatilityTargetedQuantity(close, stopDistance);
        if (qty is null)
        {
            return;
        }

        _entrySubmitted = true;
        _entryPrice = close;
        _initialRiskPerUnit = stopDistance;
        _activeStop = close - stopDistance;
        _highestClose = close;
        _barsHeld = 0;
        _lastQualifiedSqueezeLength = 0;
        _barsSinceSqueeze = 0;

        SubmitOrder(OrderFactory.Market(Config.MarketKey, OrderSide.Buy, qty.Value));
    }

    private void ManageOpenPosition(Bar bar, decimal close, decimal atr)
    {
        if (_exitSubmitted)
        {
            return;
        }

        _barsHeld++;
        if (close > _highestClose)
        {
            _highestClose = close;
        }

        if (atr > 0m)
        {
            decimal candidateStop = _highestClose - Config.TrailingStopAtr * atr;
            if (candidateStop > _activeStop)
            {
                _activeStop = candidateStop;
            }
        }

        bool hitStop = bar.Low.Value <= _activeStop || close <= _activeStop;
        bool stalledBreakout = _barsHeld >= Config.MaxHoldBars &&
                               close < _entryPrice + _initialRiskPerUnit;

        if (hitStop || stalledBreakout)
        {
            _exitSubmitted = true;
            _cooldownRemaining = Config.CooldownBars;
            CloseAllPositions(Config.MarketKey);
        }
    }

    private Quantity? ComputeVolatilityTargetedQuantity(decimal price, decimal stopDistance)
    {
        if (_instrument is null || price <= 0m || stopDistance <= 0m)
        {
            return null;
        }

        Account? account = Cache.AccountForVenue(_instrument.Id.Venue);
        Money? freeQuote = account?.BalanceFree(_instrument.CostCurrency);
        if (freeQuote is null || freeQuote.Value.Amount <= 0m)
        {
            return null;
        }

        decimal equity = freeQuote.Value.Amount;
        decimal riskBudget = equity * Config.RiskPerTradeFraction;
        decimal riskSizedQty = riskBudget / stopDistance;

        decimal maxNotional = equity * Config.MaxNotionalFraction;
        decimal cappedQty = maxNotional / price;

        decimal rawQty = Math.Min(riskSizedQty, cappedQty);
        if (rawQty <= 0m)
        {
            return null;
        }

        Quantity quantized = _instrument.MakeQuantity(rawQty, roundDown: true);
        if (quantized.Value <= 0m)
        {
            return null;
        }

        if (_instrument.MinQuantity is { } minQty && quantized.Value < minQty.Value)
        {
            return null;
        }

        if (_instrument.MinNotional is { } minNotional && quantized.Value * price < minNotional.Amount)
        {
            return null;
        }

        return quantized;
    }

    private void ResetPositionState()
    {
        _entryPrice = 0m;
        _initialRiskPerUnit = 0m;
        _activeStop = 0m;
        _highestClose = 0m;
        _barsHeld = 0;
    }
}
