using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Bytex.Indicators;

namespace XyzyraiMtfAvaxBtcRs;

/// <summary>
/// Configuration for <see cref="MtfAvaxBtcRelativeStrength"/>.
/// </summary>
public sealed record MtfAvaxBtcRsConfig : StrategyConfig
{
    public MarketKey ExecutionMarketKey { get; init; } = MarketKey.Parse("bx-market:v2/BINANCE/AVAXUSDT");

    public CandleSeries ExecutionCandleSeries { get; init; } = CandleSeries.Parse("bx-candle:v2/BINANCE/AVAXUSDT/hour/1/last/provider");

    public CandleSeries BenchmarkCandleSeries { get; init; } = CandleSeries.Parse("bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider");

    public CandleSeries MacroCandleSeries { get; init; } = CandleSeries.Parse("bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider");

    public int MacroFastEmaPeriod { get; init; } = 21;

    public int MacroSlowEmaPeriod { get; init; } = 55;

    public int MacroSupertrendPeriod { get; init; } = 10;

    public decimal MacroSupertrendMultiplier { get; init; } = 3.0m;

    public int MacroAdxPeriod { get; init; } = 14;

    public decimal MacroAdxThreshold { get; init; } = 18m;

    public int RelativeStrengthLookback { get; init; } = 24;

    public decimal MinRsSpread { get; init; } = 0.015m;

    public decimal ExitRsSpread { get; init; } = -0.020m;

    public int DonchianPeriod { get; init; } = 20;

    public int MfiPeriod { get; init; } = 14;

    public decimal MinMfi { get; init; } = 55m;

    public decimal MaxMfi { get; init; } = 82m;

    public int AtrPeriod { get; init; } = 14;

    public decimal RiskPerTradeFraction { get; init; } = 0.015m;

    public decimal MaxAllocationFraction { get; init; } = 0.75m;

    public decimal AtrStopMultiplier { get; init; } = 2.5m;

    public decimal BreakevenAtrMultiple { get; init; } = 1.5m;

    public decimal TrailAtrMultiplier { get; init; } = 2.6m;

    public int CooldownBars { get; init; } = 6;
}

/// <summary>
/// Multi-timeframe, cross-asset relative-strength breakout strategy trading Binance Spot AVAXUSDT
/// on 1h bars using a BTCUSDT 4h macro regime gate (EMA, Supertrend, ADX) and rolling 24h
/// AVAX-vs-BTC relative strength spread computed strictly in <see cref="decimal"/>.
/// </summary>
public sealed class MtfAvaxBtcRelativeStrength : Strategy<MtfAvaxBtcRsConfig>
{
    private readonly ExponentialMovingAverage _macroFastEma;
    private readonly ExponentialMovingAverage _macroSlowEma;
    private readonly Supertrend _macroSupertrend;
    private readonly AverageDirectionalIndex _macroAdx;
    private readonly DonchianChannel _execDonchian;
    private readonly MoneyFlowIndex _execMfi;
    private readonly AverageTrueRange _execAtr;

    private readonly Queue<decimal> _execCloses = new();
    private readonly Queue<decimal> _benchCloses = new();

    private Instrument? _instrument;
    private decimal _lastMacroClose;
    private bool _hasMacroBar;
    private ClientOrderId? _pendingEntryOrderId;
    private ClientOrderId? _pendingExitOrderId;
    private ClientOrderId? _stopOrderId;
    private decimal _entryPrice;
    private decimal _entryAtrSnapshot;
    private decimal _bestHigh;
    private decimal _currentStopPrice;
    private bool _breakevenMoved;
    private bool _exitQueued;
    private bool _exitInFlight;
    private int _cooldownRemaining;

    public MtfAvaxBtcRelativeStrength(MtfAvaxBtcRsConfig config)
        : base(config)
    {
        _macroFastEma = new ExponentialMovingAverage(config.MacroFastEmaPeriod);
        _macroSlowEma = new ExponentialMovingAverage(config.MacroSlowEmaPeriod);
        _macroSupertrend = new Supertrend(config.MacroSupertrendPeriod, config.MacroSupertrendMultiplier);
        _macroAdx = new AverageDirectionalIndex(config.MacroAdxPeriod);
        _execDonchian = new DonchianChannel(config.DonchianPeriod, excludeCurrent: true);
        _execMfi = new MoneyFlowIndex(config.MfiPeriod);
        _execAtr = new AverageTrueRange(config.AtrPeriod);
    }

    private bool IndicatorsReady =>
        _hasMacroBar &&
        _macroFastEma.IsInitialized &&
        _macroSlowEma.IsInitialized &&
        _macroSupertrend.IsInitialized &&
        _macroAdx.IsInitialized &&
        _execDonchian.IsInitialized &&
        _execMfi.IsInitialized &&
        _execAtr.IsInitialized &&
        _execCloses.Count == Config.RelativeStrengthLookback + 1 &&
        _benchCloses.Count == Config.RelativeStrengthLookback + 1;

    protected override void OnStart()
    {
        _instrument = Cache.Instrument(Config.ExecutionMarketKey);

        RegisterIndicatorForBars(Config.MacroCandleSeries, _macroFastEma);
        RegisterIndicatorForBars(Config.MacroCandleSeries, _macroSlowEma);
        RegisterIndicatorForBars(Config.MacroCandleSeries, _macroSupertrend);
        RegisterIndicatorForBars(Config.MacroCandleSeries, _macroAdx);

        RegisterIndicatorForBars(Config.ExecutionCandleSeries, _execDonchian);
        RegisterIndicatorForBars(Config.ExecutionCandleSeries, _execMfi);
        RegisterIndicatorForBars(Config.ExecutionCandleSeries, _execAtr);

        SubscribeBars(Config.MacroCandleSeries);
        SubscribeBars(Config.BenchmarkCandleSeries);
        SubscribeBars(Config.ExecutionCandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        if (bar.CandleSeries == Config.MacroCandleSeries)
        {
            _lastMacroClose = bar.Close.Value;
            _hasMacroBar = true;
            return;
        }

        if (bar.CandleSeries == Config.BenchmarkCandleSeries)
        {
            PushClose(_benchCloses, bar.Close.Value);
            return;
        }

        if (bar.CandleSeries != Config.ExecutionCandleSeries)
        {
            return;
        }

        PushClose(_execCloses, bar.Close.Value);
        _instrument ??= Cache.Instrument(Config.ExecutionMarketKey);
        if (_instrument is null || !IndicatorsReady)
        {
            return;
        }

        if (!TryGetRelativeStrength(out decimal execReturn, out decimal rsSpread))
        {
            return;
        }

        if (!Portfolio.IsFlat(Config.ExecutionMarketKey))
        {
            ManageOpenPosition(bar, _instrument, rsSpread);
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
        bool macroBullish =
            _macroFastEma.Value > _macroSlowEma.Value &&
            _lastMacroClose > _macroSupertrend.Value &&
            _macroAdx.Value >= Config.MacroAdxThreshold;

        bool relativeStrengthBullish = execReturn > 0m && rsSpread >= Config.MinRsSpread;
        bool breakoutConfirmed =
            close > _execDonchian.Upper &&
            _execMfi.Value >= Config.MinMfi &&
            _execMfi.Value <= Config.MaxMfi;

        if (!macroBullish || !relativeStrengthBullish || !breakoutConfirmed)
        {
            return;
        }

        Quantity? sizedQty = ComputeRiskTargetedQuantity(close, _instrument);
        if (sizedQty is not { } quantity)
        {
            return;
        }

        _entryAtrSnapshot = _execAtr.Value;
        MarketOrder entry = OrderFactory.Market(Config.ExecutionMarketKey, OrderSide.Buy, quantity, TimeInForce.Gtc);
        _pendingEntryOrderId = entry.ClientOrderId;
        SubmitOrder(entry);
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        if (e.ClientOrderId == _pendingEntryOrderId)
        {
            if (_entryPrice <= 0m)
            {
                _entryPrice = e.LastPx.Value;
                _bestHigh = _entryPrice;
                _breakevenMoved = false;
                _exitQueued = false;
                _exitInFlight = false;
                _pendingExitOrderId = null;
            }

            if (Cache.Order(e.ClientOrderId) is { IsClosed: true })
            {
                _pendingEntryOrderId = null;
            }

            return;
        }

        if (e.ClientOrderId == _pendingExitOrderId && Cache.Order(e.ClientOrderId) is { IsClosed: true })
        {
            _pendingExitOrderId = null;
            _exitInFlight = false;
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
        if (e.MarketKey != Config.ExecutionMarketKey)
        {
            return;
        }

        CancelAllOrders(Config.ExecutionMarketKey);
        ResetPositionState();
        _cooldownRemaining = Config.CooldownBars;
    }

    protected override void OnStop()
    {
        CancelAllOrders(Config.ExecutionMarketKey);
        if (!Portfolio.IsFlat(Config.ExecutionMarketKey))
        {
            CloseAllPositions(Config.ExecutionMarketKey, reduceOnly: false);
        }

        ResetPositionState();
    }

    private void PushClose(Queue<decimal> window, decimal close)
    {
        window.Enqueue(close);
        int capacity = Config.RelativeStrengthLookback + 1;
        while (window.Count > capacity)
        {
            window.Dequeue();
        }
    }

    private bool TryGetRelativeStrength(out decimal execReturn, out decimal rsSpread)
    {
        execReturn = 0m;
        rsSpread = 0m;

        decimal execOld = _execCloses.Peek();
        decimal benchOld = _benchCloses.Peek();
        if (execOld <= 0m || benchOld <= 0m)
        {
            return false;
        }

        decimal execNew = 0m;
        foreach (decimal c in _execCloses)
        {
            execNew = c;
        }

        decimal benchNew = 0m;
        foreach (decimal c in _benchCloses)
        {
            benchNew = c;
        }

        execReturn = (execNew - execOld) / execOld;
        decimal benchReturn = (benchNew - benchOld) / benchOld;
        rsSpread = execReturn - benchReturn;
        return true;
    }

    private Quantity? ComputeRiskTargetedQuantity(decimal close, Instrument instrument)
    {
        if (close <= 0m || _execAtr.Value <= 0m)
        {
            return null;
        }

        Money? freeBalance = Portfolio.Account(Config.ExecutionMarketKey.Venue)?.BalanceFree(instrument.QuoteCurrency);
        if (freeBalance is not { Amount: > 0m } freeQuote)
        {
            return null;
        }

        decimal stopDistance = Config.AtrStopMultiplier * _execAtr.Value;
        if (stopDistance <= 0m)
        {
            return null;
        }

        decimal riskQty = freeQuote.Amount * Config.RiskPerTradeFraction / stopDistance;
        decimal maxNotionalQty = freeQuote.Amount * Config.MaxAllocationFraction / close;
        decimal rawQty = Math.Min(riskQty, maxNotionalQty);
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

    private void ManageOpenPosition(Bar bar, Instrument instrument, decimal rsSpread)
    {
        if (_exitInFlight || _execAtr.Value <= 0m || _entryPrice <= 0m)
        {
            return;
        }

        if (_pendingEntryOrderId is { } entryId && Cache.Order(entryId) is { IsClosed: false })
        {
            return;
        }

        _pendingEntryOrderId = null;
        _bestHigh = Math.Max(_bestHigh, bar.High.Value);
        decimal close = bar.Close.Value;

        if (_exitQueued)
        {
            if (_stopOrderId is { } queuedStopId && Cache.Order(queuedStopId) is { IsOpen: true } queuedStop)
            {
                if (!queuedStop.IsPending)
                {
                    CancelOrder(queuedStop);
                }

                return;
            }

            Money? freeToExit = Portfolio.Account(Config.ExecutionMarketKey.Venue)?.BalanceFree(instrument.BaseCurrency);
            if (freeToExit is { Amount: > 0m } exitBase)
            {
                Quantity exitQty = instrument.MakeQuantity(exitBase.Amount, roundDown: true);
                if (exitQty.IsPositive && (instrument.MinQuantity is null || exitQty >= instrument.MinQuantity))
                {
                    MarketOrder exit = OrderFactory.Market(Config.ExecutionMarketKey, OrderSide.Sell, exitQty, TimeInForce.Gtc, reduceOnly: false);
                    _pendingExitOrderId = exit.ClientOrderId;
                    _exitInFlight = true;
                    _exitQueued = false;
                    SubmitOrder(exit);
                }
            }

            return;
        }

        bool macroBreakdown = _lastMacroClose < _macroSupertrend.Value && _macroFastEma.Value < _macroSlowEma.Value;
        if (macroBreakdown || rsSpread <= Config.ExitRsSpread)
        {
            _exitQueued = true;
            if (_stopOrderId is { } openStopId && Cache.Order(openStopId) is { IsOpen: true, IsPending: false } openStop)
            {
                CancelOrder(openStop);
            }

            return;
        }

        if (_stopOrderId is null)
        {
            Money? freeBaseMoney = Portfolio.Account(Config.ExecutionMarketKey.Venue)?.BalanceFree(instrument.BaseCurrency);
            if (freeBaseMoney is { Amount: > 0m } freeBase)
            {
                Quantity stopQty = instrument.MakeQuantity(freeBase.Amount, roundDown: true);
                if (stopQty.IsPositive && (instrument.MinQuantity is null || stopQty >= instrument.MinQuantity))
                {
                    decimal rawStop = _entryPrice - (Config.AtrStopMultiplier * _entryAtrSnapshot);
                    if (rawStop < close - instrument.PriceIncrement.Value)
                    {
                        Price stopPrice = ClampValidPrice(rawStop, instrument);
                        _currentStopPrice = stopPrice.Value;
                        StopMarketOrder stopOrder = OrderFactory.StopMarket(
                            Config.ExecutionMarketKey,
                            OrderSide.Sell,
                            stopQty,
                            stopPrice,
                            TriggerType.LastPrice,
                            TimeInForce.Gtc,
                            reduceOnly: false);

                        _stopOrderId = stopOrder.ClientOrderId;
                        SubmitOrder(stopOrder);
                    }
                }
            }

            return;
        }

        decimal candidateStop = _currentStopPrice;
        if (!_breakevenMoved && bar.High.Value - _entryPrice >= Config.BreakevenAtrMultiple * _entryAtrSnapshot)
        {
            decimal beStop = _entryPrice + (0.15m * _entryAtrSnapshot);
            if (beStop > candidateStop)
            {
                candidateStop = beStop;
                _breakevenMoved = true;
            }
        }

        decimal trailStop = _bestHigh - (Config.TrailAtrMultiplier * _execAtr.Value);
        if (trailStop > candidateStop)
        {
            candidateStop = trailStop;
        }

        TryTightenStop(candidateStop, close, instrument);
    }

    private void TryTightenStop(decimal candidateStop, decimal close, Instrument instrument)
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
        if (clampedStop.Value <= _currentStopPrice + stepThreshold ||
            clampedStop.Value >= close - instrument.PriceIncrement.Value)
        {
            return;
        }

        _currentStopPrice = clampedStop.Value;
        ModifyOrder(stopOrder, triggerPrice: clampedStop);
    }

    private void HandleTerminalOrderEvent(ClientOrderId orderId)
    {
        if (orderId == _pendingEntryOrderId)
        {
            _pendingEntryOrderId = null;
        }

        if (orderId == _pendingExitOrderId)
        {
            _pendingExitOrderId = null;
            _exitInFlight = false;
        }

        if (orderId == _stopOrderId)
        {
            _stopOrderId = null;
        }
    }

    private void ResetPositionState()
    {
        _pendingEntryOrderId = null;
        _pendingExitOrderId = null;
        _stopOrderId = null;
        _entryPrice = 0m;
        _entryAtrSnapshot = 0m;
        _bestHigh = 0m;
        _currentStopPrice = 0m;
        _breakevenMoved = false;
        _exitQueued = false;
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
