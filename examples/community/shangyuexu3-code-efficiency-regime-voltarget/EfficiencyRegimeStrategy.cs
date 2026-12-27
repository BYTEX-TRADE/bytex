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

namespace Shangyuexu3.EfficiencyRegime;

public enum TradeRegime
{
    None = 0,
    TrendContinuation = 1,
    MeanReversion = 2,
}

public sealed record EfficiencyRegimeConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    // Regime detection
    public int EfficiencyPeriod { get; init; } = 12;
    public decimal TrendErThreshold { get; init; } = 0.18m;
    public decimal ChopErThreshold { get; init; } = 0.35m;

    // Trend leg indicators
    public int AdxPeriod { get; init; } = 14;
    public decimal MinAdx { get; init; } = 14m;
    public int TrendHmaPeriod { get; init; } = 34;
    public int KeltnerPeriod { get; init; } = 20;
    public decimal KeltnerBandWidth { get; init; } = 1.5m;
    public int KeltnerAtrPeriod { get; init; } = 10;

    // Mean-reversion leg indicators
    public int BollingerPeriod { get; init; } = 20;
    public decimal BollingerBandWidth { get; init; } = 1.8m;
    public int MfiPeriod { get; init; } = 14;
    public decimal OversoldMfi { get; init; } = 52m;
    public int LinRegPeriod { get; init; } = 25;
    public decimal MaxFallingKnifeRSquared { get; init; } = 0.60m;

    // Volatility, exits, and time stops
    public int AtrPeriod { get; init; } = 14;
    public decimal MinStopPct { get; init; } = 0.65m;
    public decimal MinTrailDistancePct { get; init; } = 0.45m;
    public decimal TrendStopAtrMult { get; init; } = 3.5m;
    public decimal TrendTargetR { get; init; } = 2.4m;
    public decimal TrendTrailAfterR { get; init; } = 1.1m;
    public decimal TrendTrailAtrMult { get; init; } = 2.2m;
    public int TrendTimeStopBars { get; init; } = 240;

    public decimal MeanRevStopAtrMult { get; init; } = 3.0m;
    public decimal MeanRevTargetR { get; init; } = 2.2m;
    public decimal MeanRevTrailAfterR { get; init; } = 1.0m;
    public decimal MeanRevTrailAtrMult { get; init; } = 1.8m;
    public int MeanRevTimeStopBars { get; init; } = 180;

    // Portfolio risk & drawdown circuit breakers
    public decimal RiskPct { get; init; } = 0.75m;
    public decimal MaxBalancePct { get; init; } = 15m;
    public int CooldownBarsAfterLoss { get; init; } = 8;
    public decimal ThrottleStartDrawdownPct { get; init; } = 1.5m;
    public decimal HardStopDrawdownPct { get; init; } = 5.0m;
    public decimal MinDrawdownScale { get; init; } = 0.35m;
    public decimal DailyLossLimitPct { get; init; } = 2.5m;
}

/// <summary>
/// Dual-regime C# strategy combining a pure-decimal Kaufman Efficiency Ratio
/// regime classifier with volatility-targeted risk sizing, a continuous equity
/// high-water-mark drawdown throttle, explicit reduce-only stop/target orders,
/// trailing stop tightening, daily loss circuit breaker, and <c>OnSave</c>/<c>OnLoad</c> persistence.
/// </summary>
public sealed class EfficiencyRegimeStrategy : Strategy<EfficiencyRegimeConfig>
{
    private const string StateKey = "efficiency-regime-state-v1";

    private readonly EfficiencyRatioIndicator _er;
    private readonly AverageDirectionalIndex _adx;
    private readonly HullMovingAverage _hma;
    private readonly KeltnerChannel _keltner;
    private readonly BollingerBands _bbands;
    private readonly MoneyFlowIndex _mfi;
    private readonly LinearRegression _linreg;
    private readonly AverageTrueRange _atr;

    private Instrument? _instrument;

    // Prior bar state for clean cross detection
    private bool _hasPrevBar;
    private decimal _prevClose;
    private decimal _prevKeltnerMid;
    private decimal _prevBbLower;

    // Active trade & order lifecycle state
    private bool _entryInFlight;
    private TradeRegime _pendingRegime = TradeRegime.None;
    private decimal _pendingAtr;
    private TradeRegime _activeRegime = TradeRegime.None;
    private decimal _entryPrice;
    private decimal _riskDistance;
    private decimal _activeStopPrice;
    private decimal _activeTargetPrice;
    private ClientOrderId? _stopOrderId;
    private ClientOrderId? _targetOrderId;
    private int _barsInPosition;

    // Risk & drawdown state (persisted via OnSave / OnLoad)
    private int _cooldownRemaining;
    private decimal _highWaterMark;
    private long _currentUtcDay = -1;
    private decimal _dayStartEquity;
    private bool _dailyHalted;

    public EfficiencyRegimeStrategy(EfficiencyRegimeConfig config)
        : base(config)
    {
        _er = new EfficiencyRatioIndicator(config.EfficiencyPeriod);
        _adx = new AverageDirectionalIndex(config.AdxPeriod);
        _hma = new HullMovingAverage(config.TrendHmaPeriod);
        _keltner = new KeltnerChannel(config.KeltnerPeriod, config.KeltnerBandWidth, config.KeltnerAtrPeriod);
        _bbands = new BollingerBands(config.BollingerPeriod, config.BollingerBandWidth);
        _mfi = new MoneyFlowIndex(config.MfiPeriod);
        _linreg = new LinearRegression(config.LinRegPeriod);
        _atr = new AverageTrueRange(config.AtrPeriod);
    }

    protected override void OnStart()
    {
        _instrument = Cache.Instrument(Config.MarketKey);
        if (_instrument is null)
        {
            Log.LogError("Instrument {MarketKey} not found; stopping strategy", Config.MarketKey);
            Stop();
            return;
        }

        RegisterIndicatorForBars(Config.CandleSeries, _er);
        RegisterIndicatorForBars(Config.CandleSeries, _adx);
        RegisterIndicatorForBars(Config.CandleSeries, _hma);
        RegisterIndicatorForBars(Config.CandleSeries, _keltner);
        RegisterIndicatorForBars(Config.CandleSeries, _bbands);
        RegisterIndicatorForBars(Config.CandleSeries, _mfi);
        RegisterIndicatorForBars(Config.CandleSeries, _linreg);
        RegisterIndicatorForBars(Config.CandleSeries, _atr);
        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        if (_instrument is null)
        {
            return;
        }

        decimal close = bar.Close.Value;
        decimal keltnerMid = _keltner.Middle;
        decimal bbLower = _bbands.Lower;

        UpdateDailyAndEquityTrackers(bar);

        if (_cooldownRemaining > 0 && Portfolio.IsFlat(Config.MarketKey) && !_entryInFlight)
        {
            _cooldownRemaining--;
        }

        if (!IndicatorsInitialized)
        {
            RecordPrevBar(close, keltnerMid, bbLower);
            return;
        }

        if (!_hasPrevBar)
        {
            RecordPrevBar(close, keltnerMid, bbLower);
            return;
        }

        if (Portfolio.IsNetLong(Config.MarketKey))
        {
            ManageOpenPosition(bar);
            RecordPrevBar(close, keltnerMid, bbLower);
            return;
        }

        if (_entryInFlight || !Portfolio.IsFlat(Config.MarketKey) || _cooldownRemaining > 0 || _dailyHalted)
        {
            RecordPrevBar(close, keltnerMid, bbLower);
            return;
        }

        decimal atrValue = _atr.Value;
        if (atrValue <= 0m)
        {
            RecordPrevBar(close, keltnerMid, bbLower);
            return;
        }

        TradeRegime signal = EvaluateEntryRegime(close, keltnerMid, bbLower);
        if (signal != TradeRegime.None)
        {
            TryEnterLong(signal, close, atrValue);
        }

        RecordPrevBar(close, keltnerMid, bbLower);
    }

    private TradeRegime EvaluateEntryRegime(decimal close, decimal keltnerMid, decimal bbLower)
    {
        decimal er = _er.Value;

        // Regime 1: High-efficiency trend continuation on Keltner midline reclaim
        bool trendCross = _prevClose <= _prevKeltnerMid && close > keltnerMid;
        bool trendGate = er >= Config.TrendErThreshold
            && _er.NetChange > 0m
            && _adx.Value >= Config.MinAdx
            && _adx.PlusDi > _adx.MinusDi
            && close > _hma.Value;
        if (trendCross && trendGate)
        {
            return TradeRegime.TrendContinuation;
        }

        // Regime 2: Low-efficiency choppy mean-reversion on Bollinger lower-band reclaim
        bool bbReclaim = _prevClose < _prevBbLower && close >= bbLower;
        bool antiFallingKnife = _linreg.RSquared < Config.MaxFallingKnifeRSquared || _linreg.Slope >= 0m;
        bool meanRevGate = er <= Config.ChopErThreshold
            && _mfi.Value < Config.OversoldMfi
            && antiFallingKnife;
        if (bbReclaim && meanRevGate)
        {
            return TradeRegime.MeanReversion;
        }

        return TradeRegime.None;
    }

    private void TryEnterLong(TradeRegime regime, decimal close, decimal atrValue)
    {
        if (_instrument is null)
        {
            return;
        }

        decimal equity = GetMarkToMarketEquity(close);
        decimal freeQuote = GetQuoteFreeBalance();
        decimal ddScale = RiskMath.ComputeDrawdownScale(
            _highWaterMark,
            equity,
            Config.ThrottleStartDrawdownPct,
            Config.HardStopDrawdownPct,
            Config.MinDrawdownScale);
        if (ddScale <= 0m)
        {
            return;
        }

        decimal stopMult = regime == TradeRegime.TrendContinuation
            ? Config.TrendStopAtrMult
            : Config.MeanRevStopAtrMult;
        decimal stopDist = Math.Max(atrValue * stopMult, close * (Config.MinStopPct / 100m));

        decimal rawQty = RiskMath.ComputeOrderQuantity(
            freeQuote,
            close,
            stopDist,
            Config.RiskPct,
            Config.MaxBalancePct,
            ddScale);

        Quantity qty = _instrument.MakeQuantity(rawQty, roundDown: true);
        if (qty.IsZero || (_instrument.MinQuantity is { } minQty && qty.Value < minQty.Value))
        {
            return;
        }

        _entryInFlight = true;
        _pendingRegime = regime;
        _pendingAtr = atrValue;

        MarketOrder entry = OrderFactory.Market(
            Config.MarketKey,
            OrderSide.Buy,
            qty,
            tags: [regime.ToString()]);
        SubmitOrder(entry);
    }

    private void ManageOpenPosition(Bar bar)
    {
        if (_instrument is null || _activeRegime == TradeRegime.None)
        {
            return;
        }

        _barsInPosition++;
        int maxBars = _activeRegime == TradeRegime.TrendContinuation
            ? Config.TrendTimeStopBars
            : Config.MeanRevTimeStopBars;
        if (_barsInPosition >= maxBars)
        {
            CancelProtectiveOrders();
            CloseAllPositions(Config.MarketKey);
            return;
        }

        decimal trailAfterR = _activeRegime == TradeRegime.TrendContinuation
            ? Config.TrendTrailAfterR
            : Config.MeanRevTrailAfterR;
        decimal trailAtrMult = _activeRegime == TradeRegime.TrendContinuation
            ? Config.TrendTrailAtrMult
            : Config.MeanRevTrailAtrMult;

        decimal triggerThreshold = _entryPrice + _riskDistance * trailAfterR;
        if (bar.Close.Value < triggerThreshold || _atr.Value <= 0m)
        {
            return;
        }

        decimal trailDist = Math.Max(_atr.Value * trailAtrMult, bar.Close.Value * (Config.MinTrailDistancePct / 100m));
        decimal candidateStop = bar.Close.Value - trailDist;
        // Lock in at least round-trip commission buffer (+0.25%) once trailing activates, and only tighten upwards.
        candidateStop = Math.Max(candidateStop, _entryPrice * 1.0025m);
        if (candidateStop <= _activeStopPrice || candidateStop >= bar.Close.Value)
        {
            return;
        }

        Price roundedStop = _instrument.MakePrice(candidateStop);
        if (roundedStop.Value <= _activeStopPrice)
        {
            return;
        }

        if (_stopOrderId is { } stopId && Cache.Order(stopId) is { IsOpen: true } openStop)
        {
            _activeStopPrice = roundedStop.Value;
            ModifyOrder(openStop, triggerPrice: roundedStop);
        }
    }

    protected override void OnPositionOpened(PositionOpened e)
    {
        if (e.MarketKey != Config.MarketKey || _instrument is null)
        {
            return;
        }

        _entryInFlight = false;
        _activeRegime = _pendingRegime == TradeRegime.None ? TradeRegime.TrendContinuation : _pendingRegime;
        _entryPrice = e.AvgPxOpen;
        _barsInPosition = 0;

        decimal atrRef = _pendingAtr > 0m ? _pendingAtr : Math.Max(_atr.Value, _entryPrice * 0.005m);
        decimal stopMult = _activeRegime == TradeRegime.TrendContinuation
            ? Config.TrendStopAtrMult
            : Config.MeanRevStopAtrMult;
        decimal targetR = _activeRegime == TradeRegime.TrendContinuation
            ? Config.TrendTargetR
            : Config.MeanRevTargetR;

        decimal minEconomicStop = _entryPrice * (Config.MinStopPct / 100m);
        _riskDistance = Math.Max(Math.Max(atrRef * stopMult, minEconomicStop), _instrument.PriceIncrement.Value * 2m);
        Price stopPx = _instrument.MakePrice(Math.Max(_instrument.PriceIncrement.Value, _entryPrice - _riskDistance));
        Price targetPx = _instrument.MakePrice(_entryPrice + _riskDistance * targetR);

        _activeStopPrice = stopPx.Value;
        _activeTargetPrice = targetPx.Value;

        Quantity posQty = e.Quantity;
        StopMarketOrder stopOrder = OrderFactory.StopMarket(
            Config.MarketKey,
            OrderSide.Sell,
            posQty,
            stopPx,
            reduceOnly: true,
            tags: ["PROTECT_SL"]);
        LimitOrder targetOrder = OrderFactory.Limit(
            Config.MarketKey,
            OrderSide.Sell,
            posQty,
            targetPx,
            reduceOnly: true,
            tags: ["PROTECT_TP"]);

        _stopOrderId = stopOrder.ClientOrderId;
        _targetOrderId = targetOrder.ClientOrderId;
        SubmitOrder(stopOrder);
        SubmitOrder(targetOrder);
    }

    protected override void OnPositionChanged(PositionChanged e)
    {
        if (e.MarketKey != Config.MarketKey || _instrument is null || e.Quantity.IsZero)
        {
            return;
        }

        // Only expand reduce-only protective orders while entry partial fills are still scaling in;
        // never amend downward during exit fills (which would violate FilledQuantity <= Quantity).
        _entryPrice = e.AvgPxOpen;
        if (_stopOrderId is { } stopId && Cache.Order(stopId) is { IsOpen: true } openStop && e.Quantity.Value > openStop.Quantity.Value)
        {
            ModifyOrder(openStop, quantity: e.Quantity);
        }

        if (_targetOrderId is { } targetId && Cache.Order(targetId) is { IsOpen: true } openTarget && e.Quantity.Value > openTarget.Quantity.Value)
        {
            ModifyOrder(openTarget, quantity: e.Quantity);
        }
    }

    protected override void OnPositionClosed(PositionClosed e)
    {
        if (e.MarketKey != Config.MarketKey)
        {
            return;
        }

        CancelProtectiveOrders();

        if (e.RealizedPnl.Amount < 0m)
        {
            _cooldownRemaining = Config.CooldownBarsAfterLoss;
        }

        _entryInFlight = false;
        _activeRegime = TradeRegime.None;
        _pendingRegime = TradeRegime.None;
        _entryPrice = 0m;
        _riskDistance = 0m;
        _activeStopPrice = 0m;
        _activeTargetPrice = 0m;
        _barsInPosition = 0;
    }

    protected override void OnOrderRejected(OrderRejected e)
    {
        if (e.MarketKey == Config.MarketKey && Portfolio.IsFlat(Config.MarketKey))
        {
            _entryInFlight = false;
        }
    }

    protected override void OnOrderDenied(OrderDenied e)
    {
        if (e.MarketKey == Config.MarketKey && Portfolio.IsFlat(Config.MarketKey))
        {
            _entryInFlight = false;
        }
    }

    protected override void OnStop()
    {
        CancelAllOrders(Config.MarketKey);
        CloseAllPositions(Config.MarketKey);
    }

    protected override IDictionary<string, byte[]> OnSave()
    {
        PersistedState snapshot = new(
            _cooldownRemaining,
            _highWaterMark,
            _currentUtcDay,
            _dayStartEquity,
            _dailyHalted);
        return new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            [StateKey] = JsonSerializer.SerializeToUtf8Bytes(snapshot),
        };
    }

    protected override void OnLoad(IDictionary<string, byte[]> state)
    {
        if (!state.TryGetValue(StateKey, out byte[]? raw) || raw is null || raw.Length == 0)
        {
            return;
        }

        PersistedState? snapshot = JsonSerializer.Deserialize<PersistedState>(raw);
        if (snapshot is null)
        {
            return;
        }

        _cooldownRemaining = snapshot.CooldownRemaining;
        _highWaterMark = snapshot.HighWaterMark;
        _currentUtcDay = snapshot.CurrentUtcDay;
        _dayStartEquity = snapshot.DayStartEquity;
        _dailyHalted = snapshot.DailyHalted;
    }

    private void CancelProtectiveOrders()
    {
        if (_stopOrderId is { } stopId && Cache.Order(stopId) is { IsOpen: true } openStop)
        {
            CancelOrder(openStop);
        }

        if (_targetOrderId is { } targetId && Cache.Order(targetId) is { IsOpen: true } openTarget)
        {
            CancelOrder(openTarget);
        }

        _stopOrderId = null;
        _targetOrderId = null;
    }

    private void UpdateDailyAndEquityTrackers(Bar bar)
    {
        decimal equity = GetMarkToMarketEquity(bar.Close.Value);
        if (equity <= 0m)
        {
            return;
        }

        if (equity > _highWaterMark)
        {
            _highWaterMark = equity;
        }

        long utcDay = bar.EventTime.Value / 86_400_000_000_000L;
        if (utcDay != _currentUtcDay)
        {
            _currentUtcDay = utcDay;
            _dayStartEquity = equity;
            _dailyHalted = false;
        }
        else if (_dayStartEquity > 0m)
        {
            decimal dailyLossPct = (_dayStartEquity - equity) / _dayStartEquity * 100m;
            if (dailyLossPct >= Config.DailyLossLimitPct)
            {
                _dailyHalted = true;
            }
        }
    }

    private decimal GetMarkToMarketEquity(decimal markPrice)
    {
        if (_instrument is null)
        {
            return 0m;
        }

        Account? account = Portfolio.Account(Config.MarketKey.Venue);
        decimal quoteTotal = account?.BalanceTotal(_instrument.QuoteCurrency)?.Amount ?? 0m;
        // Include only strategy-opened position inventory at mark price so cash-to-base conversion
        // during spot fills does not look like a quote drawdown.
        decimal netPos = Portfolio.NetPosition(Config.MarketKey);
        return quoteTotal + netPos * markPrice;
    }

    private decimal GetQuoteFreeBalance()
    {
        if (_instrument is null)
        {
            return 0m;
        }

        Account? account = Portfolio.Account(Config.MarketKey.Venue);
        return account?.BalanceFree(_instrument.QuoteCurrency)?.Amount ?? 0m;
    }

    private void RecordPrevBar(decimal close, decimal keltnerMid, decimal bbLower)
    {
        _prevClose = close;
        _prevKeltnerMid = keltnerMid;
        _prevBbLower = bbLower;
        _hasPrevBar = true;
    }

    private sealed record PersistedState(
        int CooldownRemaining,
        decimal HighWaterMark,
        long CurrentUtcDay,
        decimal DayStartEquity,
        bool DailyHalted);
}
