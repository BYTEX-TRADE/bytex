using System.Globalization;
using System.Text;
using System.Text.Json;
using Bytex.Core.Model;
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

namespace ZoeLeaf.EfficiencyRegime;

/// <summary>
/// Long-only adaptive regime strategy powered by Kaufman's Efficiency Ratio (ER).
///
/// <para>
/// Classifies each closed bar into three mutually exclusive regimes:
/// <list type="bullet">
///   <item><b>Trending</b> (<c>ER &gt;= TrendEfficiencyThreshold</c>): enters directional momentum aligned with Hull Moving Averages and healthy RSI, scaling out partially at a fixed R-multiple and trailing the runner with an ATR chandelier stop.</item>
///   <item><b>Range-bound</b> (<c>ER &lt;= RangeEfficiencyThreshold</c>): fades lower-Bollinger oversold extensions with RSI confirmation, scaling out partially and targeting the Bollinger midline with a strict holding-bar time stop.</item>
///   <item><b>Neutral dead zone</b> (between thresholds): stays flat to avoid low-expectancy whipsaw.</item>
/// </list>
/// </para>
/// </summary>
public sealed class EfficiencyRegimeStrategy : Strategy<EfficiencyRegimeConfig>
{
    private const string StateKey = "efficiency_regime_state_v1";

    private readonly HullMovingAverage _fastHma;
    private readonly HullMovingAverage _slowHma;
    private readonly AverageTrueRange _atr;
    private readonly BollingerBands _bollinger;
    private readonly RelativeStrengthIndex _rsi;
    private readonly RollingWindow _closes;

    private Instrument? _instrument;
    private decimal _previousFastHma;
    private bool _hasPreviousFastHma;

    private TradeRegime _activeRegime = TradeRegime.None;
    private TradeRegime _pendingRegime = TradeRegime.None;
    private ClientOrderId? _entryOrderId;
    private ClientOrderId? _stopOrderId;
    private ClientOrderId? _takeProfitOrderId;
    private decimal _plannedStopDistance;
    private decimal _plannedRangeMidTarget;
    private decimal _entryPrice;
    private decimal _initialRiskPerUnit;
    private decimal _currentStopPrice;
    private decimal _highestCloseSinceEntry;
    private bool _partialTaken;
    private bool _exitInFlight;
    private int _barsHeld;
    private int _cooldownRemaining;

    public EfficiencyRegimeStrategy(EfficiencyRegimeConfig config)
        : base(config)
    {
        ValidateConfig(config);
        _fastHma = new HullMovingAverage(config.FastHmaPeriod);
        _slowHma = new HullMovingAverage(config.SlowHmaPeriod);
        _atr = new AverageTrueRange(config.AtrPeriod);
        _bollinger = new BollingerBands(config.BollingerPeriod, config.BollingerStdDev);
        _rsi = new RelativeStrengthIndex(config.RsiPeriod);
        _closes = new RollingWindow(config.EfficiencyPeriod + 1);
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

        RegisterIndicatorForBars(Config.CandleSeries, _fastHma);
        RegisterIndicatorForBars(Config.CandleSeries, _slowHma);
        RegisterIndicatorForBars(Config.CandleSeries, _atr);
        RegisterIndicatorForBars(Config.CandleSeries, _bollinger);
        RegisterIndicatorForBars(Config.CandleSeries, _rsi);
        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnReset()
    {
        base.OnReset();
        _fastHma.Reset();
        _slowHma.Reset();
        _atr.Reset();
        _bollinger.Reset();
        _rsi.Reset();
        _closes.Clear();
        _previousFastHma = 0m;
        _hasPreviousFastHma = false;
        ResetActiveTradeState();
        _cooldownRemaining = 0;
    }

    protected override void OnBar(Bar bar)
    {
        if (_instrument is null)
        {
            return;
        }

        decimal close = bar.Close.Value;
        _closes.Add(close);

        decimal previousFastHma = _previousFastHma;
        bool hadPreviousFastHma = _hasPreviousFastHma;
        if (_fastHma.IsInitialized)
        {
            _previousFastHma = _fastHma.Value;
            _hasPreviousFastHma = true;
        }

        if (!_closes.IsFull || !IndicatorsInitialized || !hadPreviousFastHma)
        {
            return;
        }

        if (_cooldownRemaining > 0 && Portfolio.IsFlat(Config.MarketKey) && _entryOrderId is null)
        {
            _cooldownRemaining--;
        }

        if (_entryOrderId is not null || _exitInFlight)
        {
            return;
        }

        if (Portfolio.IsNetLong(Config.MarketKey))
        {
            ManageOpenLongPosition(bar);
            return;
        }

        if (!Portfolio.IsFlat(Config.MarketKey) || _cooldownRemaining > 0)
        {
            return;
        }

        TryEvaluateEntry(bar, previousFastHma);
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        if (_instrument is null || e.MarketKey != Config.MarketKey)
        {
            return;
        }

        if (_entryOrderId is { } entryId && e.ClientOrderId == entryId)
        {
            Order? entryOrder = Cache.Order(entryId);
            if (entryOrder is not { IsOpen: true })
            {
                _entryOrderId = null;
                OnEntryFullyFilled(e);
            }

            return;
        }

        if (_takeProfitOrderId is { } tpId && e.ClientOrderId == tpId)
        {
            Order? tpOrder = Cache.Order(tpId);
            if (tpOrder is not { IsOpen: true })
            {
                _takeProfitOrderId = null;
                _partialTaken = true;
                AdjustStopAfterPartialTakeProfit(e.LastPx.Value);
            }

            return;
        }

        if (_stopOrderId is { } stopId && e.ClientOrderId == stopId)
        {
            Order? stopOrder = Cache.Order(stopId);
            if (stopOrder is not { IsOpen: true })
            {
                _stopOrderId = null;
            }
        }
    }

    protected override void OnOrderRejected(OrderRejected e) => HandleTerminalOrderFailure(e.ClientOrderId);

    protected override void OnOrderDenied(OrderDenied e) => HandleTerminalOrderFailure(e.ClientOrderId);

    protected override void OnOrderCanceled(OrderCanceled e)
    {
        if (_entryOrderId == e.ClientOrderId)
        {
            _entryOrderId = null;
            _pendingRegime = TradeRegime.None;
        }
        else if (_stopOrderId == e.ClientOrderId)
        {
            _stopOrderId = null;
        }
        else if (_takeProfitOrderId == e.ClientOrderId)
        {
            _takeProfitOrderId = null;
        }
    }

    protected override void OnPositionClosed(PositionClosed e)
    {
        if (e.MarketKey != Config.MarketKey)
        {
            return;
        }

        CancelAllOrders(Config.MarketKey);
        _cooldownRemaining = e.RealizedPnl.Amount < 0m
            ? Math.Max(Config.BaseCooldownBars, Config.LossCooldownBars)
            : Config.BaseCooldownBars;
        ResetActiveTradeState();
    }

    protected override void OnStop()
    {
        CancelAllOrders(Config.MarketKey);
        CloseAllPositions(Config.MarketKey);
    }

    protected override IDictionary<string, byte[]> OnSave()
    {
        PersistedState state = new(
            ActiveRegime: _activeRegime.ToString(),
            PendingRegime: _pendingRegime.ToString(),
            EntryOrderId: _entryOrderId?.Value,
            StopOrderId: _stopOrderId?.Value,
            TakeProfitOrderId: _takeProfitOrderId?.Value,
            PlannedStopDistance: _plannedStopDistance.ToString(CultureInfo.InvariantCulture),
            PlannedRangeMidTarget: _plannedRangeMidTarget.ToString(CultureInfo.InvariantCulture),
            EntryPrice: _entryPrice.ToString(CultureInfo.InvariantCulture),
            InitialRiskPerUnit: _initialRiskPerUnit.ToString(CultureInfo.InvariantCulture),
            CurrentStopPrice: _currentStopPrice.ToString(CultureInfo.InvariantCulture),
            HighestCloseSinceEntry: _highestCloseSinceEntry.ToString(CultureInfo.InvariantCulture),
            PartialTaken: _partialTaken,
            ExitInFlight: _exitInFlight,
            BarsHeld: _barsHeld,
            CooldownRemaining: _cooldownRemaining);

        return new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            [StateKey] = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(state)),
        };
    }

    protected override void OnLoad(IDictionary<string, byte[]> state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (!state.TryGetValue(StateKey, out byte[]? payload) || payload is null || payload.Length == 0)
        {
            return;
        }

        PersistedState? restored = JsonSerializer.Deserialize<PersistedState>(Encoding.UTF8.GetString(payload));
        if (restored is null)
        {
            return;
        }

        _activeRegime = Enum.TryParse(restored.ActiveRegime, out TradeRegime active) ? active : TradeRegime.None;
        _pendingRegime = Enum.TryParse(restored.PendingRegime, out TradeRegime pending) ? pending : TradeRegime.None;
        _entryOrderId = string.IsNullOrEmpty(restored.EntryOrderId) ? null : new ClientOrderId(restored.EntryOrderId);
        _stopOrderId = string.IsNullOrEmpty(restored.StopOrderId) ? null : new ClientOrderId(restored.StopOrderId);
        _takeProfitOrderId = string.IsNullOrEmpty(restored.TakeProfitOrderId) ? null : new ClientOrderId(restored.TakeProfitOrderId);
        _plannedStopDistance = ParseDecimal(restored.PlannedStopDistance);
        _plannedRangeMidTarget = ParseDecimal(restored.PlannedRangeMidTarget);
        _entryPrice = ParseDecimal(restored.EntryPrice);
        _initialRiskPerUnit = ParseDecimal(restored.InitialRiskPerUnit);
        _currentStopPrice = ParseDecimal(restored.CurrentStopPrice);
        _highestCloseSinceEntry = ParseDecimal(restored.HighestCloseSinceEntry);
        _partialTaken = restored.PartialTaken;
        _exitInFlight = restored.ExitInFlight;
        _barsHeld = restored.BarsHeld;
        _cooldownRemaining = restored.CooldownRemaining;
    }

    private void TryEvaluateEntry(Bar bar, decimal previousFastHma)
    {
        decimal close = bar.Close.Value;
        decimal atr = _atr.Value;
        if (close <= 0m || atr <= 0m || (atr / close) < Config.MinAtrFraction)
        {
            return;
        }

        decimal efficiencyRatio = ComputeEfficiencyRatio();
        TradeRegime candidateRegime = TradeRegime.None;
        decimal stopDistance = 0m;
        decimal rangeMidTarget = 0m;

        if (efficiencyRatio >= Config.TrendEfficiencyThreshold)
        {
            bool trendAligned = _fastHma.Value > _slowHma.Value
                && _fastHma.Value > previousFastHma
                && close > _fastHma.Value
                && _rsi.Value >= Config.TrendRsiMin
                && _rsi.Value <= Config.TrendRsiMax;

            if (trendAligned)
            {
                candidateRegime = TradeRegime.Trend;
                stopDistance = Config.TrendStopAtrMultiple * atr;
            }
        }
        else if (efficiencyRatio <= Config.RangeEfficiencyThreshold)
        {
            decimal upsideToMiddle = _bollinger.Middle - close;
            bool oversoldInRange = close <= _bollinger.Lower
                && _rsi.Value <= Config.RangeRsiMax
                && upsideToMiddle >= Config.RangeMinRewardAtrMultiple * atr;

            if (oversoldInRange)
            {
                candidateRegime = TradeRegime.MeanReversion;
                stopDistance = Config.RangeStopAtrMultiple * atr;
                rangeMidTarget = _bollinger.Middle;
            }
        }

        if (candidateRegime == TradeRegime.None || stopDistance <= 0m)
        {
            return;
        }

        decimal roundTripFeeFraction = Math.Max(0m, _instrument!.TakerFee + _instrument.MakerFee);
        decimal plannedTargetDistance = candidateRegime == TradeRegime.Trend
            ? stopDistance * Config.TrendPartialTargetR
            : Math.Min(stopDistance * Config.RangePartialTargetR, Math.Max(0m, rangeMidTarget - close));

        if (roundTripFeeFraction > 0m && Config.MinRewardToFeeMultiple > 0m
            && (plannedTargetDistance / close) < (roundTripFeeFraction * Config.MinRewardToFeeMultiple))
        {
            return;
        }

        Quantity? quantity = CalculateOrderQuantity(close, stopDistance);
        if (quantity is null)
        {
            return;
        }

        _pendingRegime = candidateRegime;
        _plannedStopDistance = stopDistance;
        _plannedRangeMidTarget = rangeMidTarget;

        string tag = candidateRegime == TradeRegime.Trend ? "ENTRY_TREND" : "ENTRY_RANGE";
        Log.LogInformation(
            "Submitting {Regime} entry {Qty} @ ~{Close} (ER={EfficiencyRatio}, ATR={Atr}, stopDist={StopDist})",
            candidateRegime,
            quantity.Value,
            bar.Close,
            efficiencyRatio.ToString("F3", CultureInfo.InvariantCulture),
            atr.ToString("F2", CultureInfo.InvariantCulture),
            stopDistance.ToString("F2", CultureInfo.InvariantCulture));
        MarketOrder order = OrderFactory.Market(Config.MarketKey, OrderSide.Buy, quantity.Value, tags: [tag]);
        _entryOrderId = order.ClientOrderId;
        SubmitOrder(order);
    }

    private void OnEntryFullyFilled(OrderFilled lastFill)
    {
        if (_instrument is null)
        {
            return;
        }

        decimal openQty = Portfolio.NetPosition(Config.MarketKey);
        if (openQty <= 0m)
        {
            ResetActiveTradeState();
            return;
        }

        Position? position = Cache.PositionsOpen(marketKey: Config.MarketKey, strategyId: StrategyId).FirstOrDefault();
        decimal avgEntry = position is not null && position.AvgPxOpen > 0m ? position.AvgPxOpen : lastFill.LastPx.Value;
        decimal tick = _instrument.PriceIncrement.Value;
        decimal referencePrice = lastFill.LastPx.Value;

        _activeRegime = _pendingRegime != TradeRegime.None ? _pendingRegime : TradeRegime.Trend;
        _pendingRegime = TradeRegime.None;
        _entryPrice = avgEntry;
        _initialRiskPerUnit = Math.Max(_plannedStopDistance, tick * 4m);
        _highestCloseSinceEntry = Math.Max(avgEntry, referencePrice);
        _barsHeld = 0;
        _partialTaken = false;

        decimal rawStop = Math.Min(avgEntry - _initialRiskPerUnit, referencePrice - tick * 2m);
        if (rawStop <= tick)
        {
            rawStop = tick;
        }

        Price stopPrice = RoundDownPrice(rawStop);
        _currentStopPrice = stopPrice.Value;

        Quantity fullQuantity = _instrument.MakeQuantity(openQty);
        StopMarketOrder stopOrder = OrderFactory.StopMarket(
            Config.MarketKey,
            OrderSide.Sell,
            fullQuantity,
            stopPrice,
            reduceOnly: true,
            tags: ["PROTECTIVE_STOP"]);
        _stopOrderId = stopOrder.ClientOrderId;
        SubmitOrder(stopOrder);

        decimal partialRawQty = FloorToIncrement(openQty * Config.PartialTakeProfitFraction, _instrument.SizeIncrement.Value);
        decimal remainingAfterPartial = openQty - partialRawQty;
        decimal minQty = _instrument.MinQuantity?.Value ?? _instrument.SizeIncrement.Value;

        if (partialRawQty >= minQty && remainingAfterPartial >= minQty)
        {
            decimal rawTarget = _activeRegime == TradeRegime.Trend
                ? avgEntry + (Config.TrendPartialTargetR * _initialRiskPerUnit)
                : (_plannedRangeMidTarget > avgEntry
                    ? avgEntry + ((_plannedRangeMidTarget - avgEntry) * 0.60m)
                    : avgEntry + (Config.RangePartialTargetR * _initialRiskPerUnit));

            decimal safeTarget = Math.Max(rawTarget, referencePrice + tick * 2m);
            Price targetPrice = RoundUpPrice(safeTarget);

            LimitOrder takeProfitOrder = OrderFactory.Limit(
                Config.MarketKey,
                OrderSide.Sell,
                _instrument.MakeQuantity(partialRawQty),
                targetPrice,
                postOnly: false,
                reduceOnly: true,
                tags: ["PARTIAL_TP"]);
            _takeProfitOrderId = takeProfitOrder.ClientOrderId;
            SubmitOrder(takeProfitOrder);
        }
    }

    private void AdjustStopAfterPartialTakeProfit(decimal fillPrice)
    {
        if (_instrument is null)
        {
            return;
        }

        decimal remainingQty = Portfolio.NetPosition(Config.MarketKey);
        if (remainingQty <= 0m)
        {
            return;
        }

        decimal tick = _instrument.PriceIncrement.Value;
        decimal breakevenTarget = _entryPrice * (1m + Config.BreakevenBufferFraction);
        decimal cappedStop = Math.Min(Math.Max(_currentStopPrice, breakevenTarget), fillPrice - tick * 2m);
        Price newStopPrice = RoundDownPrice(Math.Max(cappedStop, tick));
        Quantity remainingQuantity = _instrument.MakeQuantity(remainingQty);

        if (_stopOrderId is { } stopId && Cache.Order(stopId) is { IsOpen: true } openStop)
        {
            _currentStopPrice = newStopPrice.Value;
            ModifyOrder(openStop, quantity: remainingQuantity, triggerPrice: newStopPrice);
        }
        else
        {
            _currentStopPrice = newStopPrice.Value;
            StopMarketOrder replacement = OrderFactory.StopMarket(
                Config.MarketKey,
                OrderSide.Sell,
                remainingQuantity,
                newStopPrice,
                reduceOnly: true,
                tags: ["BREAKEVEN_STOP"]);
            _stopOrderId = replacement.ClientOrderId;
            SubmitOrder(replacement);
        }
    }

    private void ManageOpenLongPosition(Bar bar)
    {
        if (_instrument is null)
        {
            return;
        }

        decimal close = bar.Close.Value;
        _barsHeld++;
        if (close > _highestCloseSinceEntry)
        {
            _highestCloseSinceEntry = close;
        }

        if (_activeRegime == TradeRegime.MeanReversion)
        {
            bool reachedMeanTarget = close >= _bollinger.Middle;
            bool timedOut = _barsHeld >= Config.RangeMaxHoldBars;
            if (reachedMeanTarget || timedOut)
            {
                ExitRemainingPosition(reachedMeanTarget ? "RANGE_MID_EXIT" : "RANGE_TIME_STOP");
                return;
            }
        }
        else if (_activeRegime == TradeRegime.Trend)
        {
            bool structuralBreak = !_partialTaken
                && _barsHeld >= Config.TrendMinHoldBars
                && _fastHma.Value < _slowHma.Value
                && close < _slowHma.Value - (0.5m * _atr.Value);

            if (structuralBreak)
            {
                ExitRemainingPosition("TREND_BREAK_EXIT");
                return;
            }

            if (_partialTaken || (close - _entryPrice) >= _initialRiskPerUnit)
            {
                TryRatchetTrailingStop(close);
            }
        }
    }

    private void TryRatchetTrailingStop(decimal close)
    {
        if (_instrument is null || _stopOrderId is not { } stopId)
        {
            return;
        }

        Order? openStop = Cache.Order(stopId);
        if (openStop is not { IsOpen: true } || openStop.IsPending)
        {
            return;
        }

        decimal tick = _instrument.PriceIncrement.Value;
        decimal trailCandidate = _highestCloseSinceEntry - (Config.TrendTrailAtrMultiple * _atr.Value);
        decimal maxAllowedStop = close - (tick * 2m);
        decimal desired = Math.Min(trailCandidate, maxAllowedStop);

        if (desired <= _currentStopPrice + tick)
        {
            return;
        }

        Price newStopPrice = RoundDownPrice(desired);
        if (newStopPrice.Value <= _currentStopPrice)
        {
            return;
        }

        _currentStopPrice = newStopPrice.Value;
        ModifyOrder(openStop, triggerPrice: newStopPrice);
    }

    private void ExitRemainingPosition(string reasonTag)
    {
        _exitInFlight = true;
        CancelAllOrders(Config.MarketKey);
        CloseAllPositions(Config.MarketKey, tags: [reasonTag]);
    }

    private void HandleTerminalOrderFailure(ClientOrderId orderId)
    {
        if (_entryOrderId == orderId)
        {
            _entryOrderId = null;
            _pendingRegime = TradeRegime.None;
        }
        else if (_stopOrderId == orderId)
        {
            _stopOrderId = null;
        }
        else if (_takeProfitOrderId == orderId)
        {
            _takeProfitOrderId = null;
        }
        else if (_exitInFlight)
        {
            _exitInFlight = false;
        }
    }

    private void ResetActiveTradeState()
    {
        _activeRegime = TradeRegime.None;
        _pendingRegime = TradeRegime.None;
        _entryOrderId = null;
        _stopOrderId = null;
        _takeProfitOrderId = null;
        _plannedStopDistance = 0m;
        _plannedRangeMidTarget = 0m;
        _entryPrice = 0m;
        _initialRiskPerUnit = 0m;
        _currentStopPrice = 0m;
        _highestCloseSinceEntry = 0m;
        _partialTaken = false;
        _exitInFlight = false;
        _barsHeld = 0;
    }

    private decimal ComputeEfficiencyRatio()
    {
        decimal netChange = Math.Abs(_closes.Latest - _closes.Oldest);
        decimal pathLength = 0m;
        for (int i = 1; i < _closes.Count; i++)
        {
            pathLength += Math.Abs(_closes[i] - _closes[i - 1]);
        }

        return pathLength == 0m ? 0m : netChange / pathLength;
    }

    private Quantity? CalculateOrderQuantity(decimal closePrice, decimal stopDistance)
    {
        if (_instrument is null || closePrice <= 0m || stopDistance <= 0m)
        {
            return null;
        }

        decimal freeQuote = Portfolio.Account(Config.MarketKey.Venue)?.BalanceFree(_instrument.QuoteCurrency)?.Amount ?? 0m;
        if (freeQuote <= 0m)
        {
            return null;
        }

        decimal riskBudget = freeQuote * Config.RiskPerTradeFraction;
        decimal riskSizedQty = riskBudget / stopDistance;
        decimal notionalCappedQty = (freeQuote * Config.MaxQuoteFraction) / closePrice;
        decimal rawQty = Math.Min(Config.MaxOrderQuantity, Math.Min(riskSizedQty, notionalCappedQty));

        decimal flooredQty = FloorToIncrement(rawQty, _instrument.SizeIncrement.Value);
        decimal minQty = _instrument.MinQuantity?.Value ?? _instrument.SizeIncrement.Value;
        if (flooredQty < minQty)
        {
            return null;
        }

        return _instrument.MakeQuantity(flooredQty);
    }

    private Price RoundDownPrice(decimal raw)
    {
        decimal increment = _instrument!.PriceIncrement.Value;
        decimal rounded = FloorToIncrement(raw, increment);
        return _instrument.MakePrice(Math.Max(increment, rounded));
    }

    private Price RoundUpPrice(decimal raw)
    {
        decimal increment = _instrument!.PriceIncrement.Value;
        decimal rounded = Math.Ceiling(raw / increment) * increment;
        return _instrument.MakePrice(Math.Max(increment, rounded));
    }

    private static decimal FloorToIncrement(decimal value, decimal increment) =>
        increment <= 0m ? value : Math.Floor(value / increment) * increment;

    private static decimal ParseDecimal(string? text) =>
        decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal value) ? value : 0m;

    private static void ValidateConfig(EfficiencyRegimeConfig config)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(config.EfficiencyPeriod, 2);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.FastHmaPeriod, 2);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(config.SlowHmaPeriod, config.FastHmaPeriod);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.AtrPeriod, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.BollingerPeriod, 2);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.RsiPeriod, 2);

        if (config.RangeEfficiencyThreshold <= 0m || config.TrendEfficiencyThreshold >= 1m
            || config.RangeEfficiencyThreshold >= config.TrendEfficiencyThreshold)
        {
            throw new ArgumentOutOfRangeException(
                nameof(config),
                "Expected 0 < RangeEfficiencyThreshold < TrendEfficiencyThreshold < 1.");
        }

        if (config.RiskPerTradeFraction <= 0m || config.RiskPerTradeFraction > 0.25m)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "RiskPerTradeFraction must be in (0, 0.25].");
        }

        if (config.PartialTakeProfitFraction <= 0m || config.PartialTakeProfitFraction >= 1m)
        {
            throw new ArgumentOutOfRangeException(nameof(config), "PartialTakeProfitFraction must be in (0, 1).");
        }
    }

    private enum TradeRegime
    {
        None = 0,
        Trend = 1,
        MeanReversion = 2,
    }

    private sealed record PersistedState(
        string ActiveRegime,
        string PendingRegime,
        string? EntryOrderId,
        string? StopOrderId,
        string? TakeProfitOrderId,
        string PlannedStopDistance,
        string PlannedRangeMidTarget,
        string EntryPrice,
        string InitialRiskPerUnit,
        string CurrentStopPrice,
        string HighestCloseSinceEntry,
        bool PartialTaken,
        bool ExitInFlight,
        int BarsHeld,
        int CooldownRemaining);
}
