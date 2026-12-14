using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Bytex.Indicators;

namespace XyzyraiPerpDualRegime;

/// <summary>
/// Configuration for <see cref="PerpDualRegimeTrend"/>.
/// </summary>
public sealed record PerpDualRegimeTrendConfig : StrategyConfig
{
    public MarketKey MarketKey { get; init; } = MarketKey.Parse("bx-market:v2/BINANCE/ETHUSDT-PERP");

    public CandleSeries CandleSeries { get; init; } = CandleSeries.Parse("bx-candle:v2/BINANCE/ETHUSDT-PERP/hour/4/last/provider");

    public int FastEmaPeriod { get; init; } = 21;

    public int SlowEmaPeriod { get; init; } = 55;

    public int AdxPeriod { get; init; } = 14;

    public int LinRegPeriod { get; init; } = 20;

    public int CmoPeriod { get; init; } = 14;

    public int RsiPeriod { get; init; } = 14;

    public int AtrPeriod { get; init; } = 14;

    public int KeltnerPeriod { get; init; } = 20;

    public decimal KeltnerMultiplier { get; init; } = 1.5m;

    public int KeltnerAtrPeriod { get; init; } = 10;

    public decimal AdxThreshold { get; init; } = 20m;

    public decimal MinRSquared { get; init; } = 0.25m;

    public decimal CmoEntryThreshold { get; init; } = 15m;

    public decimal CmoExitThreshold { get; init; } = 25m;

    public decimal MaxLongRsi { get; init; } = 72m;

    public decimal MinShortRsi { get; init; } = 28m;

    public decimal RiskPerTradeFraction { get; init; } = 0.015m;

    public decimal MaxMarginUtilization { get; init; } = 0.70m;

    public decimal MaxLeverageMultiplier { get; init; } = 1.80m;

    public decimal AtrStopMultiplier { get; init; } = 2.4m;

    public decimal BreakevenAtrMultiple { get; init; } = 1.5m;

    public decimal TrailAtrMultiplier { get; init; } = 2.6m;

    public int CooldownBars { get; init; } = 3;
}

/// <summary>
/// Bidirectional perpetual trend strategy for ETHUSDT-PERP 4h combining EMA alignment,
/// ADX directional dominance, linear-regression trend quality (R-squared &amp; slope),
/// CMO momentum, Keltner trend-continuation filtering, and two-stage ATR stop ratcheting.
/// </summary>
public sealed class PerpDualRegimeTrend : Strategy<PerpDualRegimeTrendConfig>
{
    private readonly ExponentialMovingAverage _fastEma;
    private readonly ExponentialMovingAverage _slowEma;
    private readonly AverageDirectionalIndex _adx;
    private readonly LinearRegression _linReg;
    private readonly ChandeMomentumOscillator _cmo;
    private readonly RelativeStrengthIndex _rsi;
    private readonly AverageTrueRange _atr;
    private readonly KeltnerChannel _keltner;

    private Instrument? _instrument;
    private ClientOrderId? _pendingEntryOrderId;
    private ClientOrderId? _stopOrderId;
    private PositionSide? _activeSide;
    private decimal _entryPrice;
    private decimal _entryAtrSnapshot;
    private decimal _bestExtremePrice;
    private decimal _currentStopPrice;
    private bool _breakevenMoved;
    private bool _exitInFlight;
    private int _cooldownRemaining;

    public PerpDualRegimeTrend(PerpDualRegimeTrendConfig config)
        : base(config)
    {
        _fastEma = new ExponentialMovingAverage(config.FastEmaPeriod);
        _slowEma = new ExponentialMovingAverage(config.SlowEmaPeriod);
        _adx = new AverageDirectionalIndex(config.AdxPeriod);
        _linReg = new LinearRegression(config.LinRegPeriod);
        _cmo = new ChandeMomentumOscillator(config.CmoPeriod);
        _rsi = new RelativeStrengthIndex(config.RsiPeriod);
        _atr = new AverageTrueRange(config.AtrPeriod);
        _keltner = new KeltnerChannel(config.KeltnerPeriod, config.KeltnerMultiplier, config.KeltnerAtrPeriod);
    }

    private bool IndicatorsReady =>
        _fastEma.IsInitialized &&
        _slowEma.IsInitialized &&
        _adx.IsInitialized &&
        _linReg.IsInitialized &&
        _cmo.IsInitialized &&
        _rsi.IsInitialized &&
        _atr.IsInitialized &&
        _keltner.IsInitialized;

    protected override void OnStart()
    {
        _instrument = Cache.Instrument(Config.MarketKey);
        RegisterIndicatorForBars(Config.CandleSeries, _fastEma);
        RegisterIndicatorForBars(Config.CandleSeries, _slowEma);
        RegisterIndicatorForBars(Config.CandleSeries, _adx);
        RegisterIndicatorForBars(Config.CandleSeries, _linReg);
        RegisterIndicatorForBars(Config.CandleSeries, _cmo);
        RegisterIndicatorForBars(Config.CandleSeries, _rsi);
        RegisterIndicatorForBars(Config.CandleSeries, _atr);
        RegisterIndicatorForBars(Config.CandleSeries, _keltner);
        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        _instrument ??= Cache.Instrument(Config.MarketKey);
        if (_instrument is null || !IndicatorsReady)
        {
            return;
        }

        if (!Portfolio.IsFlat(Config.MarketKey))
        {
            ManageOpenPosition(bar, _instrument);
            return;
        }

        if (_pendingEntryOrderId is not null || _exitInFlight)
        {
            return;
        }

        if (_cooldownRemaining > 0)
        {
            _cooldownRemaining--;
            return;
        }

        decimal close = bar.Close.Value;
        OrderSide? signalSide = EvaluateEntrySignal(close);
        if (signalSide is not { } side)
        {
            return;
        }

        Quantity? sizedQty = ComputeRiskTargetedQuantity(close, _instrument);
        if (sizedQty is not { } quantity)
        {
            return;
        }

        _entryAtrSnapshot = _atr.Value;
        MarketOrder entry = OrderFactory.Market(Config.MarketKey, side, quantity, TimeInForce.Gtc);
        _pendingEntryOrderId = entry.ClientOrderId;
        SubmitOrder(entry);
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        if (e.ClientOrderId == _pendingEntryOrderId)
        {
            _pendingEntryOrderId = null;
            _activeSide = e.OrderSide == OrderSide.Buy ? PositionSide.Long : PositionSide.Short;
            _entryPrice = e.LastPx.Value;
            _bestExtremePrice = _entryPrice;
            _breakevenMoved = false;
            _exitInFlight = false;

            if (_instrument is { } instrument && _entryAtrSnapshot > 0m)
            {
                decimal stopDist = Config.AtrStopMultiplier * _entryAtrSnapshot;
                decimal rawStop = _activeSide == PositionSide.Long
                    ? _entryPrice - stopDist
                    : _entryPrice + stopDist;

                Price stopPrice = ClampValidPrice(rawStop, instrument);
                _currentStopPrice = stopPrice.Value;

                OrderSide stopSide = _activeSide == PositionSide.Long ? OrderSide.Sell : OrderSide.Buy;
                StopMarketOrder stopOrder = OrderFactory.StopMarket(
                    Config.MarketKey,
                    stopSide,
                    e.LastQty,
                    stopPrice,
                    TriggerType.LastPrice,
                    TimeInForce.Gtc,
                    reduceOnly: true);

                _stopOrderId = stopOrder.ClientOrderId;
                SubmitOrder(stopOrder, positionId: e.PositionId);
            }

            return;
        }

        if (e.ClientOrderId == _stopOrderId)
        {
            _stopOrderId = null;
        }
    }

    protected override void OnOrderCanceled(OrderCanceled e) => HandleTerminalOrderEvent(e.ClientOrderId);

    protected override void OnOrderRejected(OrderRejected e) => HandleTerminalOrderEvent(e.ClientOrderId);

    protected override void OnOrderDenied(OrderDenied e) => HandleTerminalOrderEvent(e.ClientOrderId);

    protected override void OnPositionClosed(PositionClosed e)
    {
        if (e.MarketKey != Config.MarketKey)
        {
            return;
        }

        CancelAllOrders(Config.MarketKey);
        ResetPositionState();
        _cooldownRemaining = Config.CooldownBars;
    }

    protected override void OnStop()
    {
        CancelAllOrders(Config.MarketKey);
        if (!Portfolio.IsFlat(Config.MarketKey))
        {
            CloseAllPositions(Config.MarketKey);
        }

        ResetPositionState();
    }

    private OrderSide? EvaluateEntrySignal(decimal close)
    {
        bool strongTrend = _adx.Value >= Config.AdxThreshold && _linReg.RSquared >= Config.MinRSquared;
        if (!strongTrend)
        {
            return null;
        }

        bool longRegime =
            _fastEma.Value > _slowEma.Value &&
            close > _fastEma.Value &&
            close >= _keltner.Middle &&
            _adx.PlusDi > _adx.MinusDi &&
            _linReg.Slope > 0m &&
            _cmo.Value >= Config.CmoEntryThreshold &&
            _rsi.Value <= Config.MaxLongRsi;

        if (longRegime)
        {
            return OrderSide.Buy;
        }

        bool shortRegime =
            _fastEma.Value < _slowEma.Value &&
            close < _fastEma.Value &&
            close <= _keltner.Middle &&
            _adx.MinusDi > _adx.PlusDi &&
            _linReg.Slope < 0m &&
            _cmo.Value <= -Config.CmoEntryThreshold &&
            _rsi.Value >= Config.MinShortRsi;

        return shortRegime ? OrderSide.Sell : null;
    }

    private Quantity? ComputeRiskTargetedQuantity(decimal close, Instrument instrument)
    {
        if (close <= 0m || _atr.Value <= 0m)
        {
            return null;
        }

        Money? freeBalance = Portfolio.Account(Config.MarketKey.Venue)?.BalanceFree(instrument.SettlementCurrency);
        if (freeBalance is not { Amount: > 0m } freeQuote)
        {
            return null;
        }

        decimal stopDistance = Config.AtrStopMultiplier * _atr.Value;
        if (stopDistance <= 0m)
        {
            return null;
        }

        decimal riskBudget = freeQuote.Amount * Config.RiskPerTradeFraction;
        decimal riskSizedQty = riskBudget / stopDistance;
        decimal maxNotional = freeQuote.Amount * Config.MaxMarginUtilization * Config.MaxLeverageMultiplier;
        decimal leverageCappedQty = maxNotional / close;

        decimal rawQty = Math.Min(riskSizedQty, leverageCappedQty);
        if (rawQty <= 0m)
        {
            return null;
        }

        Quantity quantized = instrument.MakeQuantity(rawQty, roundDown: true);
        if (!quantized.IsPositive)
        {
            return null;
        }

        if (instrument.MinQuantity is { } minQty && quantized < minQty)
        {
            return null;
        }

        if (instrument.MinNotional is { } minNotional && quantized.Value * close < minNotional.Amount)
        {
            return null;
        }

        return quantized;
    }

    private void ManageOpenPosition(Bar bar, Instrument instrument)
    {
        if (_activeSide is not { } side || _exitInFlight || _atr.Value <= 0m)
        {
            return;
        }

        decimal close = bar.Close.Value;
        decimal atr = _atr.Value;

        if (side == PositionSide.Long)
        {
            _bestExtremePrice = Math.Max(_bestExtremePrice, bar.High.Value);

            if (_fastEma.Value < _slowEma.Value && _cmo.Value <= -Config.CmoExitThreshold)
            {
                TriggerRegimeExit();
                return;
            }

            decimal candidateStop = _currentStopPrice;
            if (!_breakevenMoved && bar.High.Value - _entryPrice >= Config.BreakevenAtrMultiple * _entryAtrSnapshot)
            {
                decimal breakevenTarget = _entryPrice + (0.15m * _entryAtrSnapshot);
                if (breakevenTarget > candidateStop)
                {
                    candidateStop = breakevenTarget;
                    _breakevenMoved = true;
                }
            }

            decimal trailTarget = _bestExtremePrice - (Config.TrailAtrMultiplier * atr);
            if (trailTarget > candidateStop)
            {
                candidateStop = trailTarget;
            }

            TryTightenStop(candidateStop, close, side, instrument);
            return;
        }

        _bestExtremePrice = Math.Min(_bestExtremePrice, bar.Low.Value);

        if (_fastEma.Value > _slowEma.Value && _cmo.Value >= Config.CmoExitThreshold)
        {
            TriggerRegimeExit();
            return;
        }

        decimal shortCandidate = _currentStopPrice;
        if (!_breakevenMoved && _entryPrice - bar.Low.Value >= Config.BreakevenAtrMultiple * _entryAtrSnapshot)
        {
            decimal breakevenTarget = _entryPrice - (0.15m * _entryAtrSnapshot);
            if (breakevenTarget < shortCandidate)
            {
                shortCandidate = breakevenTarget;
                _breakevenMoved = true;
            }
        }

        decimal shortTrailTarget = _bestExtremePrice + (Config.TrailAtrMultiplier * atr);
        if (shortTrailTarget < shortCandidate)
        {
            shortCandidate = shortTrailTarget;
        }

        TryTightenStop(shortCandidate, close, side, instrument);
    }

    private void TryTightenStop(decimal candidateStop, decimal close, PositionSide side, Instrument instrument)
    {
        if (_stopOrderId is not { } stopId)
        {
            return;
        }

        Order? stopOrder = Cache.Order(stopId);
        if (stopOrder is not { IsOpen: true, IsPending: false })
        {
            return;
        }

        Price clampedStop = ClampValidPrice(candidateStop, instrument);
        decimal stepThreshold = instrument.PriceIncrement.Value * 5m;

        bool tightened = side == PositionSide.Long
            ? clampedStop.Value > _currentStopPrice + stepThreshold && clampedStop.Value < close - instrument.PriceIncrement.Value
            : clampedStop.Value < _currentStopPrice - stepThreshold && clampedStop.Value > close + instrument.PriceIncrement.Value;

        if (!tightened)
        {
            return;
        }

        _currentStopPrice = clampedStop.Value;
        ModifyOrder(stopOrder, triggerPrice: clampedStop);
    }

    private void TriggerRegimeExit()
    {
        _exitInFlight = true;
        CancelAllOrders(Config.MarketKey);
        CloseAllPositions(Config.MarketKey);
    }

    private void HandleTerminalOrderEvent(ClientOrderId orderId)
    {
        if (orderId == _pendingEntryOrderId)
        {
            _pendingEntryOrderId = null;
        }

        if (orderId == _stopOrderId)
        {
            _stopOrderId = null;
        }
    }

    private void ResetPositionState()
    {
        _activeSide = null;
        _pendingEntryOrderId = null;
        _stopOrderId = null;
        _entryPrice = 0m;
        _entryAtrSnapshot = 0m;
        _bestExtremePrice = 0m;
        _currentStopPrice = 0m;
        _breakevenMoved = false;
        _exitInFlight = false;
    }

    private static Price ClampValidPrice(decimal rawPrice, Instrument instrument)
    {
        decimal floor = instrument.MinPrice?.Value ?? instrument.PriceIncrement.Value;
        decimal bounded = Math.Max(rawPrice, floor);
        if (instrument.MaxPrice is { } maxPx)
        {
            bounded = Math.Min(bounded, maxPx.Value);
        }

        return instrument.MakePrice(bounded);
    }
}
