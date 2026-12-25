using System.Globalization;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Bytex.Indicators;
using Microsoft.Extensions.Logging;

namespace Bytex.Community.VolRegimeReclaim;

public sealed record VolRegimeReclaimConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    public int BollingerPeriod { get; init; } = 20;

    public decimal BollingerStdDev { get; init; } = 2.0m;

    public int RsiPeriod { get; init; } = 14;

    public decimal RsiThreshold { get; init; } = 36m;

    public int FastAtrPeriod { get; init; } = 14;

    public int SlowAtrPeriod { get; init; } = 56;

    /// <summary>Blocks entries when short-term ATR exceeds this multiple of long-term ATR (cascade filter).</summary>
    public decimal MaxVolRatio { get; init; } = 1.45m;

    public int AdxPeriod { get; init; } = 14;

    /// <summary>Blocks mean-reversion entries during runaway directional trends.</summary>
    public decimal MaxAdx { get; init; } = 34m;

    public int TrendEmaPeriod { get; init; } = 200;

    /// <summary>Below the slow EMA, require a deeper RSI washout before arming a counter-trend reclaim.</summary>
    public decimal BearRsiThreshold { get; init; } = 26m;

    public int VolumePeriod { get; init; } = 20;

    public decimal MinVolumeRatio { get; init; } = 1.05m;

    public decimal StopAtrMultiple { get; init; } = 1.75m;

    public decimal MinTargetRMultiple { get; init; } = 1.25m;

    public decimal TargetRMultiple { get; init; } = 2.5m;

    public decimal BreakevenTriggerR { get; init; } = 1.0m;

    /// <summary>Fee buffer added above entry when moving the stop to breakeven (default 20 bps for OKX round-trip taker).</summary>
    public decimal BreakevenBufferFraction { get; init; } = 0.002m;

    public decimal RiskFraction { get; init; } = 0.01m;

    public decimal MaxNotionalFraction { get; init; } = 0.35m;

    public decimal MaxDailyLossFraction { get; init; } = 0.025m;

    public int MaxHoldBars { get; init; } = 36;

    public int CooldownBars { get; init; } = 6;
}

/// <summary>
/// Volatility-regime gated exhaustion reclaim strategy with an explicit order-lifecycle state machine.
///
/// <para>
/// Waits for an oversold lower-Bollinger excursion in a controlled volatility regime (requiring deeper
/// RSI washout below the 200-bar trend EMA), enters long on a volume-confirmed bullish reclaim candle
/// (compared against prior-N-bar average volume), protects the trade with an exchange-side ATR stop
/// managed via cancel-confirmed transitions, ratchets to fee-buffered breakeven after +1R, and exits
/// on profitable Bollinger mean reversion, target R, hard stop, or time stop.
/// </para>
/// </summary>
public sealed class VolRegimeReclaimStrategy : Strategy<VolRegimeReclaimConfig>
{
    private enum TradePhase
    {
        Flat,
        EntryPending,
        Open,
        ReplacingStop,
        Exiting,
    }

    private readonly BollingerBands _bb;
    private readonly RelativeStrengthIndex _rsi;
    private readonly AverageTrueRange _fastAtr;
    private readonly AverageTrueRange _slowAtr;
    private readonly AverageDirectionalIndex _adx;
    private readonly ExponentialMovingAverage _trendEma;
    private readonly SimpleMovingAverage _volSma;

    private Instrument? _instrument;
    private TradePhase _phase = TradePhase.Flat;

    private bool _exhaustionArmed;
    private decimal _exhaustionMid;
    private int _barsSinceExhaustion;

    private ClientOrderId? _entryOrderId;
    private ClientOrderId? _activeStopId;
    private decimal _pendingStopPrice;
    private decimal _entryPrice;
    private decimal _stopPrice;
    private decimal _initialRisk;
    private bool _movedToBreakeven;
    private int _barsHeld;
    private int _cooldownRemaining;

    private DateOnly _currentUtcDay;
    private decimal _dayStartEquity;
    private decimal _dayRealizedPnl;
    private bool _dailyLossHalted;

    public VolRegimeReclaimStrategy(VolRegimeReclaimConfig config)
        : base(config)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(config.BollingerPeriod, 2);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(config.BollingerStdDev, 0m);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.RsiPeriod, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.FastAtrPeriod, 1);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(config.SlowAtrPeriod, config.FastAtrPeriod);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.AdxPeriod, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.TrendEmaPeriod, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.VolumePeriod, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(config.BearRsiThreshold, config.RsiThreshold);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(config.StopAtrMultiple, 0m);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(config.MinTargetRMultiple, config.TargetRMultiple);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(config.RiskFraction, 0m);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(config.RiskFraction, 1m);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(config.MaxNotionalFraction, 0m);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(config.MaxNotionalFraction, 1m);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(config.MaxDailyLossFraction, 0m);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.MaxHoldBars, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(config.CooldownBars);
        ArgumentOutOfRangeException.ThrowIfNegative(config.BreakevenBufferFraction);

        _bb = new BollingerBands(config.BollingerPeriod, config.BollingerStdDev);
        _rsi = new RelativeStrengthIndex(config.RsiPeriod);
        _fastAtr = new AverageTrueRange(config.FastAtrPeriod);
        _slowAtr = new AverageTrueRange(config.SlowAtrPeriod);
        _adx = new AverageDirectionalIndex(config.AdxPeriod);
        _trendEma = new ExponentialMovingAverage(config.TrendEmaPeriod);
        _volSma = new SimpleMovingAverage(config.VolumePeriod);
    }

    protected override void OnStart()
    {
        _instrument = Cache.Instrument(Config.MarketKey);
        if (_instrument is null)
        {
            Log.LogError("Instrument {MarketKey} not found; strategy remaining idle.", Config.MarketKey);
            return;
        }

        RegisterIndicatorForBars(Config.CandleSeries, _bb);
        RegisterIndicatorForBars(Config.CandleSeries, _rsi);
        RegisterIndicatorForBars(Config.CandleSeries, _fastAtr);
        RegisterIndicatorForBars(Config.CandleSeries, _slowAtr);
        RegisterIndicatorForBars(Config.CandleSeries, _adx);
        RegisterIndicatorForBars(Config.CandleSeries, _trendEma);
        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        if (_instrument is null)
        {
            return;
        }

        // Snapshot prior-N-bar volume average before adding the current bar to avoid self-inclusion.
        bool volReady = _volSma.IsInitialized;
        decimal priorAvgVolume = _volSma.Value;
        _volSma.UpdateRaw(bar.Volume.Value);

        UpdateUtcDay(bar.EventTime, bar.Close.Value);

        if (!_bb.IsInitialized || !_rsi.IsInitialized || !_fastAtr.IsInitialized ||
            !_slowAtr.IsInitialized || !_adx.IsInitialized || !_trendEma.IsInitialized || !volReady)
        {
            return;
        }

        if (_phase == TradePhase.Open)
        {
            if (Portfolio.IsNetLong(Config.MarketKey))
            {
                ManageOpenPosition(bar);
                return;
            }

            ResetTradeState();
        }
        else if (_phase != TradePhase.Flat)
        {
            // EntryPending, ReplacingStop, or Exiting: wait for order lifecycle callbacks.
            return;
        }

        if (_cooldownRemaining > 0)
        {
            _cooldownRemaining--;
            _exhaustionArmed = false;
            return;
        }

        if (_dailyLossHalted)
        {
            _exhaustionArmed = false;
            return;
        }

        // Regime filter: block waterfall cascades and runaway directional trends.
        decimal slowAtr = _slowAtr.Value;
        decimal volRatio = slowAtr > 0m ? _fastAtr.Value / slowAtr : decimal.MaxValue;
        bool regimeSafe = volRatio <= Config.MaxVolRatio && _adx.Value <= Config.MaxAdx;

        // Step 1: Check for a volume-confirmed bullish reclaim while armed (within 2 bars).
        if (_exhaustionArmed)
        {
            _barsSinceExhaustion++;
            bool bullishReclaim = bar.Close.Value > bar.Open.Value
                && bar.Close.Value > _bb.Lower
                && bar.Close.Value >= _exhaustionMid;
            bool volumeConfirmed = priorAvgVolume > 0m && bar.Volume.Value >= priorAvgVolume * Config.MinVolumeRatio;

            if (regimeSafe && bullishReclaim && volumeConfirmed)
            {
                _exhaustionArmed = false;
                TryEnterLong(bar);
                return;
            }

            if (_barsSinceExhaustion >= 2)
            {
                _exhaustionArmed = false;
            }
        }

        // Step 2: Arm exhaustion when price pierces lower Bollinger with regime-adaptive RSI washout.
        decimal activeRsiLimit = bar.Close.Value >= _trendEma.Value ? Config.RsiThreshold : Config.BearRsiThreshold;
        if (regimeSafe && bar.Low.Value < _bb.Lower && _rsi.Value <= activeRsiLimit)
        {
            _exhaustionArmed = true;
            _exhaustionMid = (bar.High.Value + bar.Low.Value) / 2m;
            _barsSinceExhaustion = 0;
        }
    }

    private void TryEnterLong(Bar bar)
    {
        if (_instrument is null || !Portfolio.IsFlat(Config.MarketKey))
        {
            return;
        }

        Account? account = Portfolio.Account(Config.MarketKey.Venue);
        decimal freeQuote = account?.BalanceFree(_instrument.QuoteCurrency)?.Amount ?? 0m;
        if (freeQuote <= 0m)
        {
            return;
        }

        decimal entryRef = bar.Close.Value;
        decimal stopDist = _fastAtr.Value * Config.StopAtrMultiple;
        if (stopDist <= 0m || entryRef <= stopDist)
        {
            return;
        }

        decimal equity = EstimateEquity(entryRef);
        decimal riskBudget = equity * Config.RiskFraction;
        decimal qtyByRisk = riskBudget / stopDist;
        decimal maxNotional = Math.Min(freeQuote * 0.99m, equity * Config.MaxNotionalFraction);
        decimal qtyByNotional = maxNotional / entryRef;
        decimal rawQty = Math.Min(qtyByRisk, qtyByNotional);

        Quantity qty = _instrument.MakeQuantity(rawQty);
        if (qty.Value <= 0m || qty.Value < _instrument.LotSize.Value)
        {
            return;
        }

        _initialRisk = stopDist;
        _stopPrice = entryRef - stopDist;
        _movedToBreakeven = false;
        _barsHeld = 0;

        MarketOrder order = OrderFactory.Market(Config.MarketKey, OrderSide.Buy, qty);
        _entryOrderId = order.ClientOrderId;
        _phase = TradePhase.EntryPending;
        SubmitOrder(order);
    }

    private void ManageOpenPosition(Bar bar)
    {
        if (_instrument is null)
        {
            return;
        }

        _barsHeld++;
        decimal close = bar.Close.Value;

        // Bar-close safety backstop in case a gap or rejected stop left the position below stop price.
        if (_stopPrice > 0m && close <= _stopPrice)
        {
            BeginExit("hard-stop");
            return;
        }

        // Place the resting exchange-side stop once base balance is free and no stop is currently working.
        if (_activeStopId is null && _stopPrice > 0m)
        {
            PlaceProtectiveStop(_stopPrice);
        }

        // Exit 1: Profitable mean reversion to Bollinger middle band (>= MinTargetRMultiple) or full R target.
        decimal minProfitTarget = _entryPrice + _initialRisk * Config.MinTargetRMultiple;
        decimal fullRTarget = _entryPrice + _initialRisk * Config.TargetRMultiple;
        if ((close >= _bb.Middle && close >= minProfitTarget) || close >= fullRTarget)
        {
            BeginExit("target");
            return;
        }

        // Exit 2: Time stop if mean reversion stalls.
        if (_barsHeld >= Config.MaxHoldBars)
        {
            BeginExit("time-stop");
            return;
        }

        // Ratchet stop to fee-buffered breakeven once unrealized gain reaches +BreakevenTriggerR.
        if (!_movedToBreakeven && _initialRisk > 0m && close >= _entryPrice + _initialRisk * Config.BreakevenTriggerR)
        {
            decimal bePrice = _entryPrice * (1m + Config.BreakevenBufferFraction);
            if (bePrice > _stopPrice && bePrice < close)
            {
                BeginStopReplace(bePrice);
            }
        }
    }

    private void BeginStopReplace(decimal newStopPrice)
    {
        if (_activeStopId is { } id)
        {
            Order? existing = Cache.Order(id);
            if (existing is not null && !existing.IsClosed)
            {
                _pendingStopPrice = newStopPrice;
                _phase = TradePhase.ReplacingStop;
                CancelOrder(existing);
                return;
            }

            _activeStopId = null;
        }

        if (PlaceProtectiveStop(newStopPrice))
        {
            _stopPrice = newStopPrice;
            _movedToBreakeven = true;
        }
    }

    private void BeginExit(string reason)
    {
        Log.LogInformation("Exiting position ({Reason}) after {Bars} bars.", reason, _barsHeld);

        if (_activeStopId is { } id)
        {
            Order? existing = Cache.Order(id);
            if (existing is not null && !existing.IsClosed)
            {
                _phase = TradePhase.Exiting;
                CancelOrder(existing);
                return;
            }

            _activeStopId = null;
        }

        _phase = TradePhase.Exiting;
        CloseAllPositions(Config.MarketKey);
    }

    private bool PlaceProtectiveStop(decimal triggerPrice)
    {
        if (_instrument is null || triggerPrice <= 0m)
        {
            return false;
        }

        decimal netQty = Portfolio.NetPosition(Config.MarketKey);
        Account? account = Portfolio.Account(Config.MarketKey.Venue);
        decimal freeBase = account?.BalanceFree(_instrument.BaseCurrency)?.Amount ?? 0m;
        decimal sellable = Math.Min(netQty, freeBase);
        Quantity qty = _instrument.MakeQuantity(sellable);
        if (qty.Value <= 0m || qty.Value < _instrument.LotSize.Value)
        {
            return false;
        }

        StopMarketOrder stopOrder = OrderFactory.StopMarket(
            Config.MarketKey,
            OrderSide.Sell,
            qty,
            _instrument.MakePrice(triggerPrice));
        _activeStopId = stopOrder.ClientOrderId;
        SubmitOrder(stopOrder);
        return true;
    }

    protected override void OnPositionOpened(PositionOpened e)
    {
        if (_instrument is null || e.MarketKey != Config.MarketKey)
        {
            return;
        }

        _entryOrderId = null;
        _entryPrice = e.AvgPxOpen;
        _stopPrice = Math.Max(0m, _entryPrice - _initialRisk);
        _activeStopId = null;
        _phase = TradePhase.Open;
    }

    protected override void OnPositionChanged(PositionChanged e)
    {
        if (_instrument is null || e.MarketKey != Config.MarketKey)
        {
            return;
        }

        // Keep entry average synchronized if an entry fills across multiple partials.
        _entryPrice = e.AvgPxOpen;
        if (!_movedToBreakeven)
        {
            _stopPrice = Math.Max(0m, _entryPrice - _initialRisk);
        }
    }

    protected override void OnOrderCanceled(OrderCanceled e)
    {
        if (e.ClientOrderId != _activeStopId)
        {
            if (e.ClientOrderId == _entryOrderId && _phase == TradePhase.EntryPending)
            {
                ResetTradeState();
            }

            return;
        }

        _activeStopId = null;

        if (_phase == TradePhase.Exiting)
        {
            if (Portfolio.IsNetLong(Config.MarketKey))
            {
                CloseAllPositions(Config.MarketKey);
            }
            else
            {
                ResetTradeState();
            }
        }
        else if (_phase == TradePhase.ReplacingStop)
        {
            _phase = TradePhase.Open;
            if (Portfolio.IsNetLong(Config.MarketKey) && PlaceProtectiveStop(_pendingStopPrice))
            {
                _stopPrice = _pendingStopPrice;
                _movedToBreakeven = true;
            }
        }
    }

    protected override void OnOrderRejected(OrderRejected e) => HandleFailedOrder(e.ClientOrderId);

    protected override void OnOrderDenied(OrderDenied e) => HandleFailedOrder(e.ClientOrderId);

    protected override void OnOrderExpired(OrderExpired e) => HandleFailedOrder(e.ClientOrderId);

    private void HandleFailedOrder(ClientOrderId id)
    {
        if (id == _entryOrderId && _phase == TradePhase.EntryPending)
        {
            ResetTradeState();
        }
        else if (id == _activeStopId)
        {
            _activeStopId = null;
            if (_phase == TradePhase.ReplacingStop)
            {
                _phase = TradePhase.Open;
            }
        }
    }

    protected override void OnPositionClosed(PositionClosed e)
    {
        if (e.MarketKey != Config.MarketKey)
        {
            return;
        }

        if (_activeStopId is { } id)
        {
            Order? existing = Cache.Order(id);
            if (existing is not null && !existing.IsClosed)
            {
                CancelOrder(existing);
            }
        }

        ResetTradeState();
        _cooldownRemaining = Config.CooldownBars;

        _dayRealizedPnl += e.RealizedPnl.Amount;
        if (_dayStartEquity > 0m && _dayRealizedPnl <= -(_dayStartEquity * Config.MaxDailyLossFraction))
        {
            _dailyLossHalted = true;
            Log.LogWarning(
                "Daily loss limit reached ({Pnl}); pausing entries until next UTC day.",
                _dayRealizedPnl.ToString("F2", CultureInfo.InvariantCulture));
        }
    }

    private void ResetTradeState()
    {
        _phase = TradePhase.Flat;
        _entryOrderId = null;
        _activeStopId = null;
        _pendingStopPrice = 0m;
        _entryPrice = 0m;
        _stopPrice = 0m;
        _initialRisk = 0m;
        _movedToBreakeven = false;
        _barsHeld = 0;
        _exhaustionArmed = false;
    }

    private decimal EstimateEquity(decimal markPrice)
    {
        if (_instrument is null)
        {
            return 0m;
        }

        Account? account = Portfolio.Account(Config.MarketKey.Venue);
        decimal quoteTotal = account?.Balance(_instrument.QuoteCurrency)?.Total.Amount ?? 0m;
        decimal baseTotal = account?.Balance(_instrument.BaseCurrency)?.Total.Amount ?? 0m;
        return quoteTotal + baseTotal * markPrice;
    }

    private void UpdateUtcDay(UnixNanos eventTime, decimal markPrice)
    {
        DateOnly day = DateOnly.FromDateTime(eventTime.ToDateTimeUtc());
        if (day == _currentUtcDay)
        {
            return;
        }

        _currentUtcDay = day;
        _dayRealizedPnl = 0m;
        _dailyLossHalted = false;
        _dayStartEquity = EstimateEquity(markPrice);
    }

    protected override void OnStop()
    {
        if (_instrument is null)
        {
            return;
        }

        CancelAllOrders(Config.MarketKey);
        if (Portfolio.IsNetLong(Config.MarketKey))
        {
            CloseAllPositions(Config.MarketKey);
        }
    }
}
