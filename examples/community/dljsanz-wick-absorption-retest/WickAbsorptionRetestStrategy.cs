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

namespace Dljsanz.WickAbsorption;

/// <summary>
/// Configuration for <see cref="WickAbsorptionRetestStrategy"/>.
/// </summary>
public sealed record WickAbsorptionRetestConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    /// <summary>EMA period defining the local structural mean that absorption wicks must test.</summary>
    public int EmaPeriod { get; init; } = 25;

    /// <summary>Bollinger Bands period used alongside EMA for oversold wick context.</summary>
    public int BollingerPeriod { get; init; } = 20;

    /// <summary>Bollinger Bands standard deviation multiplier.</summary>
    public decimal BollingerWidth { get; init; } = 2.0m;

    /// <summary>ATR period used for stop buffer and volatility normalization.</summary>
    public int AtrPeriod { get; init; } = 14;

    /// <summary>RSI period used to avoid buying into exhausted momentum.</summary>
    public int RsiPeriod { get; init; } = 14;

    /// <summary>Rolling window for baseline bar volume.</summary>
    public int VolumePeriod { get; init; } = 20;

    /// <summary>Minimum lower-wick share of the total bar range (0–1).</summary>
    public decimal MinLowerWickRatio { get; init; } = 0.50m;

    /// <summary>Minimum volume multiple vs rolling SMA(volume) to filter out dead-cat low-volume noise.</summary>
    public decimal MinVolumeRatio { get; init; } = 1.35m;

    /// <summary>Minimum signal-bar range expressed in ATR multiples to ignore tiny noise candles.</summary>
    public decimal MinRangeAtr { get; init; } = 0.65m;

    /// <summary>Maximum RSI allowed on the signal bar (prevents chasing overbought tops).</summary>
    public decimal MaxSignalRsi { get; init; } = 65m;

    /// <summary>Fraction of the lower wick above the bar low where the resting limit buy is placed (0.382–0.50).</summary>
    public decimal RetestFraction { get; init; } = 0.45m;

    /// <summary>Maximum number of subsequent bars to keep an unfilled retest limit order resting.</summary>
    public int MaxRetestBars { get; init; } = 2;

    /// <summary>ATR buffer placed below the absorption candle low for the protective stop.</summary>
    public decimal StopAtrBuffer { get; init; } = 0.35m;

    /// <summary>Reward-to-risk multiple for the limit take-profit target.</summary>
    public decimal TargetRMultiple { get; init; } = 2.2m;

    /// <summary>Profit multiple at which the protective stop ratchets to breakeven plus round-trip fees.</summary>
    public decimal BreakevenRMultiple { get; init; } = 1.0m;

    /// <summary>Minimum expected reward expressed as a multiple of estimated round-trip fees.</summary>
    public decimal MinFeeCoverageMultiple { get; init; } = 2.5m;

    /// <summary>Share of free quote balance risked per trade (e.g. 0.01 = 1%).</summary>
    public decimal RiskPerTradePct { get; init; } = 0.01m;

    /// <summary>Cap on position notional as a share of free quote balance (e.g. 0.35 = 35%).</summary>
    public decimal MaxNotionalPct { get; init; } = 0.35m;

    /// <summary>Maximum bars a position may stay open before a deterministic time stop exits it.</summary>
    public int MaxHoldBars { get; init; } = 32;

    /// <summary>UTC daily realized loss limit as a share of UTC day-start quote balance (e.g. 0.025 = 2.5%).</summary>
    public decimal DailyLossLimitPct { get; init; } = 0.025m;

    /// <summary>Number of bars to cool down after a losing trade closes.</summary>
    public int CooldownBarsAfterLoss { get; init; } = 4;
}

/// <summary>
/// Long-only spot strategy that detects high-volume lower-wick absorption candles and enters on a delayed
/// resting limit order inside the wick retest zone instead of chasing the bar close.
/// Protects filled positions with an ATR-buffered stop below the absorption low, a maker limit take-profit,
/// a 1R breakeven ratchet, a bar-count time stop, a UTC daily loss circuit breaker, and a post-loss cooldown.
/// </summary>
public sealed class WickAbsorptionRetestStrategy : Strategy<WickAbsorptionRetestConfig>
{
    private readonly ExponentialMovingAverage _ema;
    private readonly BollingerBands _bb;
    private readonly AverageTrueRange _atr;
    private readonly RelativeStrengthIndex _rsi;
    private readonly RollingWindow _volumes;

    private Instrument? _instrument;

    // Pending retest entry tracking
    private ClientOrderId? _pendingEntryId;
    private int _pendingEntryAge;
    private decimal _plannedStopPrice;
    private decimal _plannedRiskPerUnit;

    // Open position exit tracking
    private ClientOrderId? _stopOrderId;
    private ClientOrderId? _targetOrderId;
    private decimal _activeEntryPrice;
    private decimal _activeRiskPerUnit;
    private decimal _activeStopPrice;
    private bool _breakevenApplied;
    private int _barsHeld;

    // Daily risk & cooldown state
    private DateOnly _currentUtcDay;
    private decimal _dayStartQuoteBalance;
    private decimal _dayRealizedPnl;
    private int _cooldownRemaining;

    public WickAbsorptionRetestStrategy(WickAbsorptionRetestConfig config)
        : base(config)
    {
        _ema = new ExponentialMovingAverage(config.EmaPeriod);
        _bb = new BollingerBands(config.BollingerPeriod, config.BollingerWidth);
        _atr = new AverageTrueRange(config.AtrPeriod);
        _rsi = new RelativeStrengthIndex(config.RsiPeriod);
        _volumes = new RollingWindow(config.VolumePeriod);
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

        RegisterIndicatorForBars(Config.CandleSeries, _ema);
        RegisterIndicatorForBars(Config.CandleSeries, _bb);
        RegisterIndicatorForBars(Config.CandleSeries, _atr);
        RegisterIndicatorForBars(Config.CandleSeries, _rsi);
        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        if (_instrument is null)
        {
            return;
        }

        DateOnly barDay = DateOnly.FromDateTime(bar.EventTime.ToDateTimeUtc());
        if (barDay != _currentUtcDay)
        {
            _currentUtcDay = barDay;
            _dayRealizedPnl = 0m;
            _dayStartQuoteBalance = CurrentTotalQuoteBalance();
        }

        // Capture prior average volume before adding current bar so volume ratio is strictly out-of-sample.
        bool volumeReady = _volumes.IsFull;
        decimal priorAvgVolume = volumeReady ? _volumes.Average : 0m;
        _volumes.Add(bar.Volume.Value);

        if (_cooldownRemaining > 0)
        {
            _cooldownRemaining--;
        }

        if (!Portfolio.IsFlat(Config.MarketKey))
        {
            ManageOpenPosition(bar);
            return;
        }

        // Expire stale resting retest limit orders that were not filled within MaxRetestBars.
        if (_pendingEntryId is { } pendingId)
        {
            Order? pending = Cache.Order(pendingId);
            if (pending is { IsOpen: true })
            {
                _pendingEntryAge++;
                if (_pendingEntryAge >= Config.MaxRetestBars || bar.Low.Value <= _plannedStopPrice)
                {
                    CancelOrder(pending);
                    _pendingEntryId = null;
                    _pendingEntryAge = 0;
                }
                else
                {
                    return;
                }
            }
            else
            {
                _pendingEntryId = null;
                _pendingEntryAge = 0;
            }
        }

        if (!_ema.IsInitialized || !_bb.IsInitialized || !_atr.IsInitialized || !_rsi.IsInitialized || !volumeReady)
        {
            return;
        }

        if (_cooldownRemaining > 0 || IsDailyLossLimitHit())
        {
            return;
        }

        EvaluateAbsorptionSignal(bar, priorAvgVolume);
    }

    private void EvaluateAbsorptionSignal(Bar bar, decimal priorAvgVolume)
    {
        if (_instrument is null || priorAvgVolume <= 0m || _atr.Value <= 0m)
        {
            return;
        }

        decimal open = bar.Open.Value;
        decimal high = bar.High.Value;
        decimal low = bar.Low.Value;
        decimal close = bar.Close.Value;
        decimal range = high - low;
        if (range <= 0m)
        {
            return;
        }

        // 1. Absolute volume gate (filters out thin low-volume bounces).
        decimal volumeRatio = bar.Volume.Value / priorAvgVolume;
        if (volumeRatio < Config.MinVolumeRatio)
        {
            return;
        }

        // 2. Minimum candle range relative to ATR (avoids micro-bar noise).
        if (range < _atr.Value * Config.MinRangeAtr)
        {
            return;
        }

        // 3. Lower-wick absorption geometry: deep rejection tail with bullish reclaim (close >= open)
        //    so falling-knife red candles without buyer reclaim are skipped.
        if (close < open)
        {
            return;
        }

        decimal lowerBodyEdge = Math.Min(open, close);
        decimal lowerWick = lowerBodyEdge - low;
        decimal lowerWickRatio = lowerWick / range;
        if (lowerWickRatio < Config.MinLowerWickRatio)
        {
            return;
        }

        // 4. Structural support context: wick must sweep into or below EMA or lower Bollinger Band,
        //    and RSI must not be overbought.
        bool sweptSupport = low <= _ema.Value || low <= _bb.Lower;
        if (!sweptSupport || _rsi.Value > Config.MaxSignalRsi)
        {
            return;
        }

        // 5. Delayed limit retest entry price inside the lower wick (avoids chasing bar close).
        decimal rawEntry = low + lowerWick * Config.RetestFraction;
        decimal rawStop = low - _atr.Value * Config.StopAtrBuffer;
        if (rawEntry <= rawStop || rawEntry >= close)
        {
            return;
        }

        Price entryPrice = _instrument.MakePrice(rawEntry);
        Price stopPrice = _instrument.MakePrice(rawStop);
        decimal riskPerUnit = entryPrice.Value - stopPrice.Value;
        if (riskPerUnit <= 0m)
        {
            return;
        }

        // 6. Fee-coverage gate: expected target reward must comfortably cover round-trip fees.
        decimal roundTripFeeRate = _instrument.MakerFee + _instrument.TakerFee;
        decimal expectedRewardRate = (riskPerUnit * Config.TargetRMultiple) / entryPrice.Value;
        if (roundTripFeeRate > 0m && expectedRewardRate < roundTripFeeRate * Config.MinFeeCoverageMultiple)
        {
            return;
        }

        // 7. Risk-budget position sizing capped by MaxNotionalPct and instrument constraints.
        decimal freeQuote = CurrentFreeQuoteBalance();
        if (freeQuote <= 0m)
        {
            return;
        }

        decimal riskBudgetQuote = freeQuote * Config.RiskPerTradePct;
        decimal qtyByRisk = riskBudgetQuote / riskPerUnit;
        decimal qtyByNotionalCap = (freeQuote * Config.MaxNotionalPct) / entryPrice.Value;
        decimal rawQty = Math.Min(qtyByRisk, qtyByNotionalCap);

        Quantity qty = _instrument.MakeQuantity(rawQty);
        if (qty.Value <= 0m)
        {
            return;
        }

        if (_instrument.MinQuantity is { } minQty && qty.Value < minQty.Value)
        {
            return;
        }

        if (_instrument.MinNotional is { } minNotional && qty.Value * entryPrice.Value < minNotional.Amount)
        {
            return;
        }

        LimitOrder entryOrder = OrderFactory.Limit(
            Config.MarketKey,
            OrderSide.Buy,
            qty,
            entryPrice,
            timeInForce: TimeInForce.Gtc);

        _pendingEntryId = entryOrder.ClientOrderId;
        _pendingEntryAge = 0;
        _plannedStopPrice = stopPrice.Value;
        _plannedRiskPerUnit = riskPerUnit;

        SubmitOrder(entryOrder);
    }

    private void ManageOpenPosition(Bar bar)
    {
        if (_instrument is null)
        {
            return;
        }

        _barsHeld++;

        // Time stop: exit stagnant positions cleanly and cancel sibling protective orders.
        if (_barsHeld >= Config.MaxHoldBars)
        {
            CancelExitOrders();
            CloseAllPositions(Config.MarketKey);
            return;
        }

        // Breakeven ratchet once price closes >= BreakevenRMultiple in profit.
        if (!_breakevenApplied && _activeRiskPerUnit > 0m && _stopOrderId is { } stopId)
        {
            decimal triggerLevel = _activeEntryPrice + _activeRiskPerUnit * Config.BreakevenRMultiple;
            if (bar.Close.Value >= triggerLevel)
            {
                decimal feeBuffer = _activeEntryPrice * (_instrument.MakerFee + _instrument.TakerFee);
                Price breakevenStop = _instrument.MakePrice(_activeEntryPrice + feeBuffer);
                if (breakevenStop.Value > _activeStopPrice && breakevenStop.Value < bar.Close.Value)
                {
                    Order? stopOrder = Cache.Order(stopId);
                    if (stopOrder is { IsOpen: true, IsPending: false })
                    {
                        ModifyOrder(stopOrder, triggerPrice: breakevenStop);
                        _activeStopPrice = breakevenStop.Value;
                        _breakevenApplied = true;
                    }
                }
            }
        }
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        if (_instrument is null)
        {
            return;
        }

        if (_pendingEntryId is { } entryId && e.ClientOrderId == entryId)
        {
            Order? filledEntry = Cache.Order(entryId);
            if (filledEntry is not { IsClosed: true })
            {
                return;
            }

            _pendingEntryId = null;
            _pendingEntryAge = 0;
            _barsHeld = 0;
            _breakevenApplied = false;

            decimal avgEntry = filledEntry.AvgPx ?? e.LastPx.Value;
            Quantity posQty = filledEntry.FilledQuantity;
            if (posQty.Value <= 0m)
            {
                return;
            }

            decimal stopPxRaw = Math.Min(_plannedStopPrice, avgEntry - _instrument.PriceIncrement.Value);
            decimal riskPerUnit = Math.Max(_plannedRiskPerUnit, avgEntry - stopPxRaw);
            Price stopPx = _instrument.MakePrice(stopPxRaw);
            Price targetPx = _instrument.MakePrice(avgEntry + riskPerUnit * Config.TargetRMultiple);

            _activeEntryPrice = avgEntry;
            _activeRiskPerUnit = riskPerUnit;
            _activeStopPrice = stopPx.Value;

            // If the fill bar already moved through the planned stop level, exit immediately rather than
            // leaving an unguarded position after a rejected stop order.
            if (Cache.Price(Config.MarketKey, PriceType.Last) is { } currentPx && currentPx.Value <= stopPx.Value)
            {
                CloseAllPositions(Config.MarketKey);
                return;
            }

            StopMarketOrder stopOrder = OrderFactory.StopMarket(
                Config.MarketKey,
                OrderSide.Sell,
                posQty,
                stopPx,
                reduceOnly: true);

            LimitOrder targetOrder = OrderFactory.Limit(
                Config.MarketKey,
                OrderSide.Sell,
                posQty,
                targetPx,
                timeInForce: TimeInForce.Gtc,
                reduceOnly: true);

            _stopOrderId = stopOrder.ClientOrderId;
            SubmitOrder(stopOrder);

            // If stopOrder was immediately rejected (trigger already through intrabar market) and OnOrderRejected
            // flattened the position, skip submitting the sibling take-profit order.
            if (!Portfolio.IsFlat(Config.MarketKey) && _stopOrderId is not null)
            {
                _targetOrderId = targetOrder.ClientOrderId;
                SubmitOrder(targetOrder);
            }
            return;
        }

        // Emulate OCO locally: when either stop or take-profit fills completely, cancel the sibling order.
        if (_stopOrderId is { } sId && e.ClientOrderId == sId)
        {
            _stopOrderId = null;
            CancelIfOpen(_targetOrderId);
            _targetOrderId = null;
        }
        else if (_targetOrderId is { } tId && e.ClientOrderId == tId)
        {
            _targetOrderId = null;
            CancelIfOpen(_stopOrderId);
            _stopOrderId = null;
        }
    }

    protected override void OnOrderRejected(OrderRejected e)
    {
        if (_stopOrderId is { } sId && e.ClientOrderId == sId)
        {
            _stopOrderId = null;
            CancelIfOpen(_targetOrderId);
            _targetOrderId = null;
            if (!Portfolio.IsFlat(Config.MarketKey))
            {
                CloseAllPositions(Config.MarketKey);
            }
        }
        else if (_pendingEntryId is { } entryId && e.ClientOrderId == entryId)
        {
            _pendingEntryId = null;
            _pendingEntryAge = 0;
        }
    }

    protected override void OnPositionClosed(PositionClosed e)
    {
        CancelExitOrders();
        _barsHeld = 0;
        _breakevenApplied = false;

        decimal realized = e.RealizedPnl.Amount;
        _dayRealizedPnl += realized;

        if (realized < 0m)
        {
            _cooldownRemaining = Config.CooldownBarsAfterLoss;
        }

        Log.LogInformation(
            "Closed position realizedPnL={RealizedPnl} dayPnL={DayPnl}",
            string.Create(CultureInfo.InvariantCulture, $"{realized:F2}"),
            string.Create(CultureInfo.InvariantCulture, $"{_dayRealizedPnl:F2}"));
    }

    protected override void OnStop()
    {
        CancelAllOrders(Config.MarketKey);
        CloseAllPositions(Config.MarketKey);
    }

    protected override void OnReset()
    {
        base.OnReset();
        _volumes.Clear();
        _pendingEntryId = null;
        _pendingEntryAge = 0;
        _plannedStopPrice = 0m;
        _plannedRiskPerUnit = 0m;
        _stopOrderId = null;
        _targetOrderId = null;
        _activeEntryPrice = 0m;
        _activeRiskPerUnit = 0m;
        _activeStopPrice = 0m;
        _breakevenApplied = false;
        _barsHeld = 0;
        _currentUtcDay = default;
        _dayStartQuoteBalance = 0m;
        _dayRealizedPnl = 0m;
        _cooldownRemaining = 0;
    }

    private void CancelExitOrders()
    {
        CancelIfOpen(_stopOrderId);
        CancelIfOpen(_targetOrderId);
        _stopOrderId = null;
        _targetOrderId = null;
    }

    private void CancelIfOpen(ClientOrderId? id)
    {
        if (id is not { } orderId)
        {
            return;
        }

        Order? order = Cache.Order(orderId);
        if (order is { IsOpen: true })
        {
            CancelOrder(order);
        }
    }

    private decimal CurrentFreeQuoteBalance()
    {
        if (_instrument is null)
        {
            return 0m;
        }

        Account? account = Portfolio.Account(Config.MarketKey.Venue);
        return account?.BalanceFree(_instrument.QuoteCurrency)?.Amount ?? 0m;
    }

    private decimal CurrentTotalQuoteBalance()
    {
        if (_instrument is null)
        {
            return 0m;
        }

        Account? account = Portfolio.Account(Config.MarketKey.Venue);
        return account?.BalanceTotal(_instrument.QuoteCurrency)?.Amount ?? 0m;
    }

    private bool IsDailyLossLimitHit()
    {
        if (_dayStartQuoteBalance <= 0m || Config.DailyLossLimitPct <= 0m)
        {
            return false;
        }

        return _dayRealizedPnl <= -(_dayStartQuoteBalance * Config.DailyLossLimitPct);
    }
}
