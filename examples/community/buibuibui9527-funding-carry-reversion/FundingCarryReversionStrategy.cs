using System.Text.Json;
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

namespace Bytex.Community.FundingCarryReversion;

public sealed record FundingCarryReversionConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    /// <summary>Number of 8-hour funding observations used to compute the rolling mean and standard deviation.</summary>
    public int FundingLookback { get; init; } = 21;

    /// <summary>Minimum rolling funding z-score magnitude required to flag crowded positioning.</summary>
    public decimal FundingZScoreEntry { get; init; } = 1.0m;

    /// <summary>Absolute 8-hour funding rate floor required before entering a contrarian carry position.</summary>
    public decimal MinAbsFundingRate { get; init; } = 0.00004m;

    /// <summary>Outright extreme 8-hour funding rate that qualifies even when rolling variance is elevated.</summary>
    public decimal ExtremeFundingRate { get; init; } = 0.00009m;

    /// <summary>Absolute 8-hour funding threshold considered normalized for profit-taking carry exits.</summary>
    public decimal FundingNormalizationBand { get; init; } = 0.00002m;

    /// <summary>Short-horizon EMA used to measure intraday price stretch (24h default on 1h bars).</summary>
    public int FastEmaPeriod { get; init; } = 24;

    /// <summary>Macro-regime EMA used to align funding-carry trades with the dominant trend (200h default).</summary>
    public int MacroEmaPeriod { get; init; } = 200;

    /// <summary>When true, shorts require bearish macro regime (fast EMA below macro EMA) and longs require bullish macro regime.</summary>
    public bool RequireMacroRegimeAlignment { get; init; } = true;

    public int RsiPeriod { get; init; } = 14;

    public int AtrPeriod { get; init; } = 14;

    public decimal ShortRsiEntry { get; init; } = 58m;

    public decimal LongRsiEntry { get; init; } = 42m;

    /// <summary>Minimum price displacement from the fast EMA (in ATR multiples) to confirm short-term stretch.</summary>
    public decimal MinEmaStretchAtr { get; init; } = 0.30m;

    /// <summary>Lower bound on ATR / Close to avoid entries during dead-flat chop.</summary>
    public decimal MinAtrFraction { get; init; } = 0.0015m;

    /// <summary>Upper bound on ATR / Close to avoid entries during extreme volatility shocks.</summary>
    public decimal MaxAtrFraction { get; init; } = 0.0450m;

    /// <summary>Fraction of account equity risked per trade to the protective stop.</summary>
    public decimal RiskPerTradeFraction { get; init; } = 0.015m;

    /// <summary>Maximum position notional divided by account equity.</summary>
    public decimal MaxNotionalLeverage { get; init; } = 1.50m;

    /// <summary>Protective StopMarket distance in multiples of entry ATR.</summary>
    public decimal StopAtrMultiplier { get; init; } = 2.0m;

    /// <summary>Favorable ATR multiple that triggers take-profit exit.</summary>
    public decimal TakeProfitAtrMultiplier { get; init; } = 3.5m;

    /// <summary>Minimum favorable ATR move required before taking a funding-normalization profit exit.</summary>
    public decimal NormalizationExitMinAtr { get; init; } = 1.25m;

    /// <summary>Minimum bars to hold before evaluating funding-normalization profit exits.</summary>
    public int MinHoldBars { get; init; } = 8;

    /// <summary>Maximum bars to hold a position before forcing a time-stop exit.</summary>
    public int MaxHoldBars { get; init; } = 96;

    /// <summary>Bars to wait after closing a position before opening a new one.</summary>
    public int CooldownBars { get; init; } = 4;

    /// <summary>Portfolio drawdown from equity high-water mark that halts new entries.</summary>
    public decimal MaxDrawdownFraction { get; init; } = 0.10m;
}

/// <summary>
/// Regime-aligned perpetual futures funding-carry and exhaustion reversion strategy.
/// Subscribes to both 8-hour funding rate updates and 1-hour OHLCV bars, aligns contrarian carry entries with
/// the macro EMA trend regime, sizes positions by ATR volatility risk, places exchange-native reduce-only
/// protective StopMarket orders, enforces a portfolio drawdown circuit breaker, and persists state via
/// <see cref="OnSave"/> / <see cref="OnLoad"/>.
/// </summary>
public sealed class FundingCarryReversionStrategy : Strategy<FundingCarryReversionConfig>
{
    private const string StateKey = "funding-carry-reversion-state-v1";

    private readonly ExponentialMovingAverage _fastEma;
    private readonly ExponentialMovingAverage _macroEma;
    private readonly RelativeStrengthIndex _rsi;
    private readonly AverageTrueRange _atr;
    private readonly Queue<decimal> _fundingWindow = new();

    private Instrument? _instrument;
    private decimal? _latestFundingRate;
    private int _fundingUpdatesSeen;
    private int _barsProcessed;
    private int _barsInPosition;
    private int _cooldownRemaining;

    private decimal _entryPrice;
    private decimal _entryAtr;
    private OrderSide? _positionDirection;
    private ClientOrderId? _activeStopOrderId;
    private bool _entryPending;
    private bool _exitPending;

    private decimal _equityHighWaterMark;
    private bool _drawdownHalted;

    public FundingCarryReversionStrategy(FundingCarryReversionConfig config)
        : base(config)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(config.FundingLookback, 3);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.FastEmaPeriod, 2);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.MacroEmaPeriod, config.FastEmaPeriod);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(config.RiskPerTradeFraction, 0m);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(config.MaxNotionalLeverage, 0m);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(config.StopAtrMultiplier, 0m);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(config.TakeProfitAtrMultiplier, 0m);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.MaxHoldBars, 1);

        _fastEma = new ExponentialMovingAverage(config.FastEmaPeriod);
        _macroEma = new ExponentialMovingAverage(config.MacroEmaPeriod);
        _rsi = new RelativeStrengthIndex(config.RsiPeriod);
        _atr = new AverageTrueRange(config.AtrPeriod);
    }

    public decimal? LatestFundingRate => _latestFundingRate;

    public bool IsDrawdownHalted => _drawdownHalted;

    public decimal EquityHighWaterMark => _equityHighWaterMark;

    protected override void OnStart()
    {
        _instrument = Cache.Instrument(Config.MarketKey);
        if (_instrument is null)
        {
            Log.LogError("Instrument {MarketKey} not found in cache. Strategy will remain idle.", Config.MarketKey);
            return;
        }

        RegisterIndicatorForBars(Config.CandleSeries, _fastEma);
        RegisterIndicatorForBars(Config.CandleSeries, _macroEma);
        RegisterIndicatorForBars(Config.CandleSeries, _rsi);
        RegisterIndicatorForBars(Config.CandleSeries, _atr);
        SubscribeBars(Config.CandleSeries);
        SubscribeFundingRates(Config.MarketKey);
    }

    protected override void OnReset()
    {
        base.OnReset();
        _fundingWindow.Clear();
        _latestFundingRate = null;
        _fundingUpdatesSeen = 0;
        _barsProcessed = 0;
        _barsInPosition = 0;
        _cooldownRemaining = 0;
        _entryPrice = 0m;
        _entryAtr = 0m;
        _positionDirection = null;
        _activeStopOrderId = null;
        _entryPending = false;
        _exitPending = false;
        _equityHighWaterMark = 0m;
        _drawdownHalted = false;
    }

    protected override void OnFundingRate(FundingRateUpdate update)
    {
        if (update.MarketKey != Config.MarketKey)
        {
            return;
        }

        _latestFundingRate = update.Rate;
        _fundingUpdatesSeen++;
        _fundingWindow.Enqueue(update.Rate);
        while (_fundingWindow.Count > Config.FundingLookback)
        {
            _fundingWindow.Dequeue();
        }
    }

    protected override void OnBar(Bar bar)
    {
        if (_instrument is null)
        {
            return;
        }

        _barsProcessed++;
        UpdateDrawdownGuard();

        bool isFlat = Portfolio.IsFlat(Config.MarketKey);
        if (isFlat)
        {
            _barsInPosition = 0;
            if (_cooldownRemaining > 0)
            {
                _cooldownRemaining--;
            }
        }
        else
        {
            _barsInPosition++;
            ManageOpenPosition(bar);
            return;
        }

        if (_entryPending || _exitPending || _drawdownHalted || _cooldownRemaining > 0)
        {
            return;
        }

        if (!_fastEma.IsInitialized || !_macroEma.IsInitialized || !_rsi.IsInitialized || !_atr.IsInitialized)
        {
            return;
        }

        if (_latestFundingRate is not { } currentFunding || _fundingWindow.Count < Config.FundingLookback)
        {
            return;
        }

        decimal close = bar.Close.Value;
        decimal atr = _atr.Value;
        if (close <= 0m || atr <= 0m)
        {
            return;
        }

        decimal atrFraction = atr / close;
        if (atrFraction < Config.MinAtrFraction || atrFraction > Config.MaxAtrFraction)
        {
            return;
        }

        decimal zScore = ComputeFundingZScore(currentFunding);
        decimal stretchAtr = (close - _fastEma.Value) / atr;

        bool bearishMacro = !Config.RequireMacroRegimeAlignment || _fastEma.Value < _macroEma.Value;
        bool bullishMacro = !Config.RequireMacroRegimeAlignment || _fastEma.Value > _macroEma.Value;

        // Crowded positive funding during an overbought bounce in a bearish macro regime -> short carry + reversion.
        bool shortFundingExtreme = currentFunding >= Config.MinAbsFundingRate
            && (zScore >= Config.FundingZScoreEntry || currentFunding >= Config.ExtremeFundingRate);
        bool shortSignal = bearishMacro
            && shortFundingExtreme
            && _rsi.Value >= Config.ShortRsiEntry
            && stretchAtr >= Config.MinEmaStretchAtr;

        // Crowded negative funding during an oversold flush in a bullish macro regime -> long carry + reversion.
        bool longFundingExtreme = currentFunding <= -Config.MinAbsFundingRate
            && (zScore <= -Config.FundingZScoreEntry || currentFunding <= -Config.ExtremeFundingRate);
        bool longSignal = bullishMacro
            && longFundingExtreme
            && _rsi.Value <= Config.LongRsiEntry
            && stretchAtr <= -Config.MinEmaStretchAtr;

        if (!shortSignal && !longSignal)
        {
            return;
        }

        OrderSide entrySide = shortSignal ? OrderSide.Sell : OrderSide.Buy;
        Quantity? qty = ComputeVolatilityTargetedQuantity(close, atr);
        if (qty is null)
        {
            return;
        }

        _entryPending = true;
        _entryAtr = atr;
        _positionDirection = entrySide;

        string tag = shortSignal ? "CARRY_SHORT_ENTRY" : "CARRY_LONG_ENTRY";
        MarketOrder order = OrderFactory.Market(Config.MarketKey, entrySide, qty.Value, tags: [tag]);
        SubmitOrder(order);
    }

    private void ManageOpenPosition(Bar bar)
    {
        if (_exitPending || _instrument is null || _entryPrice <= 0m || _entryAtr <= 0m)
        {
            return;
        }

        decimal close = bar.Close.Value;
        bool isLong = Portfolio.IsNetLong(Config.MarketKey);
        bool isShort = Portfolio.IsNetShort(Config.MarketKey);
        if (!isLong && !isShort)
        {
            return;
        }

        decimal favorableMove = isLong ? close - _entryPrice : _entryPrice - close;
        bool takeProfitHit = favorableMove >= Config.TakeProfitAtrMultiplier * _entryAtr;
        bool timeStopHit = _barsInPosition >= Config.MaxHoldBars;

        bool fundingNormalized = _latestFundingRate is { } rate && (isShort
            ? rate <= Config.FundingNormalizationBand
            : rate >= -Config.FundingNormalizationBand);

        bool carryNormalizedWithProfit = _barsInPosition >= Config.MinHoldBars
            && fundingNormalized
            && favorableMove >= Config.NormalizationExitMinAtr * _entryAtr;

        if (!takeProfitHit && !timeStopHit && !carryNormalizedWithProfit)
        {
            return;
        }

        _exitPending = true;
        CancelActiveStop();
        CloseAllPositions(Config.MarketKey);
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        if (_instrument is null || e.MarketKey != Config.MarketKey)
        {
            return;
        }

        if (_entryPending && _positionDirection is { } dir && e.OrderSide == dir && !Portfolio.IsFlat(Config.MarketKey))
        {
            _entryPending = false;
            _entryPrice = e.LastPx.Value;
            _barsInPosition = 0;

            decimal netQty = Math.Abs(Portfolio.NetPosition(Config.MarketKey));
            if (netQty > 0m && _entryAtr > 0m)
            {
                decimal stopDistance = Config.StopAtrMultiplier * _entryAtr;
                decimal rawTrigger = dir == OrderSide.Buy
                    ? _entryPrice - stopDistance
                    : _entryPrice + stopDistance;

                if (rawTrigger > 0m)
                {
                    OrderSide stopSide = dir.Opposite();
                    Price triggerPrice = _instrument.MakePrice(rawTrigger);
                    Quantity stopQty = _instrument.MakeQuantity(netQty);
                    StopMarketOrder stopOrder = OrderFactory.StopMarket(
                        Config.MarketKey,
                        stopSide,
                        stopQty,
                        triggerPrice,
                        reduceOnly: true,
                        tags: ["PROTECTIVE_STOP"]);
                    _activeStopOrderId = stopOrder.ClientOrderId;
                    SubmitOrder(stopOrder);
                }
            }
        }
    }

    protected override void OnOrderRejected(OrderRejected e)
    {
        if (_entryPending)
        {
            _entryPending = false;
            _positionDirection = null;
            _entryAtr = 0m;
        }

        if (_activeStopOrderId == e.ClientOrderId)
        {
            _activeStopOrderId = null;
        }
    }

    protected override void OnOrderDenied(OrderDenied e)
    {
        if (_entryPending)
        {
            _entryPending = false;
            _positionDirection = null;
            _entryAtr = 0m;
        }

        if (_activeStopOrderId == e.ClientOrderId)
        {
            _activeStopOrderId = null;
        }
    }

    protected override void OnPositionClosed(PositionClosed e)
    {
        if (e.MarketKey != Config.MarketKey)
        {
            return;
        }

        CancelActiveStop();
        _entryPending = false;
        _exitPending = false;
        _positionDirection = null;
        _entryPrice = 0m;
        _entryAtr = 0m;
        _barsInPosition = 0;
        _cooldownRemaining = Config.CooldownBars;
        UpdateDrawdownGuard();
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

    protected override IDictionary<string, byte[]> OnSave()
    {
        PersistedState snapshot = new(
            [.. _fundingWindow],
            _latestFundingRate,
            _fundingUpdatesSeen,
            _barsProcessed,
            _barsInPosition,
            _cooldownRemaining,
            _entryPrice,
            _entryAtr,
            _positionDirection?.ToString(),
            _activeStopOrderId?.Value,
            _equityHighWaterMark,
            _drawdownHalted);

        return new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            [StateKey] = JsonSerializer.SerializeToUtf8Bytes(snapshot),
        };
    }

    protected override void OnLoad(IDictionary<string, byte[]> state)
    {
        if (!state.TryGetValue(StateKey, out byte[]? payload) || payload.Length == 0)
        {
            return;
        }

        PersistedState? snapshot = JsonSerializer.Deserialize<PersistedState>(payload);
        if (snapshot is null)
        {
            return;
        }

        _fundingWindow.Clear();
        foreach (decimal rate in snapshot.FundingWindow)
        {
            _fundingWindow.Enqueue(rate);
            while (_fundingWindow.Count > Config.FundingLookback)
            {
                _fundingWindow.Dequeue();
            }
        }

        _latestFundingRate = snapshot.LatestFundingRate;
        _fundingUpdatesSeen = snapshot.FundingUpdatesSeen;
        _barsProcessed = snapshot.BarsProcessed;
        _barsInPosition = snapshot.BarsInPosition;
        _cooldownRemaining = snapshot.CooldownRemaining;
        _entryPrice = snapshot.EntryPrice;
        _entryAtr = snapshot.EntryAtr;
        _positionDirection = snapshot.PositionDirection is { } text && Enum.TryParse<OrderSide>(text, out OrderSide parsed)
            ? parsed
            : null;
        _activeStopOrderId = snapshot.ActiveStopOrderId is { } id ? new ClientOrderId(id) : null;
        _equityHighWaterMark = snapshot.EquityHighWaterMark;
        _drawdownHalted = snapshot.DrawdownHalted;
    }

    private void CancelActiveStop()
    {
        if (_activeStopOrderId is not { } stopId)
        {
            return;
        }

        Order? existing = Cache.Order(stopId);
        if (existing is { IsOpen: true })
        {
            CancelOrder(existing);
        }

        _activeStopOrderId = null;
    }

    private decimal CurrentEquity()
    {
        if (_instrument is null)
        {
            return 0m;
        }

        Account? account = Portfolio.Account(_instrument.Venue);
        Currency settlement = _instrument.SettlementCurrency;
        decimal balance = account?.Balance(settlement)?.Total.Amount ?? 0m;
        decimal unrealized = Portfolio.UnrealizedPnl(Config.MarketKey)?.Amount ?? 0m;
        return balance + unrealized;
    }

    private void UpdateDrawdownGuard()
    {
        decimal equity = CurrentEquity();
        if (equity <= 0m)
        {
            return;
        }

        if (equity > _equityHighWaterMark)
        {
            _equityHighWaterMark = equity;
        }

        if (_equityHighWaterMark > 0m && !_drawdownHalted)
        {
            decimal drawdown = (_equityHighWaterMark - equity) / _equityHighWaterMark;
            if (drawdown >= Config.MaxDrawdownFraction)
            {
                _drawdownHalted = true;
                Log.LogWarning(
                    "Drawdown circuit breaker triggered at {Drawdown:P2} (equity {Equity:F2} vs HWM {Hwm:F2}). Halting new entries.",
                    drawdown,
                    equity,
                    _equityHighWaterMark);
            }
        }
    }

    private Quantity? ComputeVolatilityTargetedQuantity(decimal price, decimal atr)
    {
        if (_instrument is null || price <= 0m || atr <= 0m)
        {
            return null;
        }

        decimal equity = CurrentEquity();
        if (equity <= 0m)
        {
            return null;
        }

        decimal stopDistance = Config.StopAtrMultiplier * atr;
        if (stopDistance <= 0m)
        {
            return null;
        }

        decimal riskBasedQty = (equity * Config.RiskPerTradeFraction) / stopDistance;
        decimal leverageCappedQty = (equity * Config.MaxNotionalLeverage) / price;
        decimal targetQty = Math.Min(riskBasedQty, leverageCappedQty);

        decimal step = _instrument.SizeIncrement.Value;
        if (step > 0m)
        {
            targetQty = Math.Floor(targetQty / step) * step;
        }

        if (_instrument.MaxQuantity is { } maxQty && targetQty > maxQty.Value)
        {
            targetQty = maxQty.Value;
        }

        if (targetQty <= 0m || (_instrument.MinQuantity is { } minQty && targetQty < minQty.Value))
        {
            return null;
        }

        if (_instrument.MinNotional is { } minNotional && targetQty * price < minNotional.Amount)
        {
            return null;
        }

        return _instrument.MakeQuantity(targetQty);
    }

    private decimal ComputeFundingZScore(decimal current)
    {
        int count = _fundingWindow.Count;
        if (count < 2)
        {
            return 0m;
        }

        decimal sum = 0m;
        foreach (decimal value in _fundingWindow)
        {
            sum += value;
        }

        decimal mean = sum / count;
        decimal sumSq = 0m;
        foreach (decimal value in _fundingWindow)
        {
            decimal diff = value - mean;
            sumSq += diff * diff;
        }

        decimal variance = sumSq / count;
        if (variance <= 0m)
        {
            return 0m;
        }

        decimal stdDev = DecimalSqrt(variance);
        return stdDev > 0m ? (current - mean) / stdDev : 0m;
    }

    /// <summary>
    /// Pure <see cref="decimal"/> Newton-Raphson square root so no binary floating-point types enter signal logic.
    /// </summary>
    public static decimal DecimalSqrt(decimal value)
    {
        if (value <= 0m)
        {
            return 0m;
        }

        decimal guess = value > 1m ? value / 2m : 1m;
        for (int i = 0; i < 40; i++)
        {
            decimal next = (guess + (value / guess)) / 2m;
            if (Math.Abs(next - guess) <= 0.00000000000000000001m)
            {
                return next;
            }

            guess = next;
        }

        return guess;
    }

    private sealed record PersistedState(
        decimal[] FundingWindow,
        decimal? LatestFundingRate,
        int FundingUpdatesSeen,
        int BarsProcessed,
        int BarsInPosition,
        int CooldownRemaining,
        decimal EntryPrice,
        decimal EntryAtr,
        string? PositionDirection,
        string? ActiveStopOrderId,
        decimal EquityHighWaterMark,
        bool DrawdownHalted);
}
