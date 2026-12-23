using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Trading;
using Bytex.Indicators;
using Microsoft.Extensions.Logging;

namespace Xh1994.FundingRegimeCarry;

/// <summary>
/// Configuration for <see cref="FundingRegimeCarryStrategy"/>.
/// </summary>
public sealed record FundingRegimeCarryConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    public int FastEmaPeriod { get; init; } = 12;

    public int SlowEmaPeriod { get; init; } = 48;

    public int AdxPeriod { get; init; } = 14;

    public int AtrPeriod { get; init; } = 14;

    public int FundingWindow { get; init; } = 6;

    public decimal ShortCrowdingRateThreshold { get; init; } = 0.00042m;

    public decimal ShortMeanFundingThreshold { get; init; } = 0.00030m;

    public decimal LongCrowdingRateThreshold { get; init; } = -0.00035m;

    public decimal LongMeanFundingThreshold { get; init; } = -0.00024m;

    public decimal ShortExitFundingFlip { get; init; } = -0.00005m;

    public decimal LongExitFundingFlip { get; init; } = 0.00020m;

    public decimal MacroEquilibriumBufferAtr { get; init; } = 1.2m;

    public decimal MaxRunawayAdx { get; init; } = 40m;

    public decimal RiskPerTradeFraction { get; init; } = 0.010m;

    public decimal MaxNotionalLeverage { get; init; } = 1.25m;

    public decimal InitialStopAtr { get; init; } = 2.2m;

    public decimal TrailActivateAtr { get; init; } = 1.5m;

    public decimal TrailDistanceAtr { get; init; } = 1.8m;

    public decimal TakeProfitAtr { get; init; } = 3.8m;

    public int MaxHoldBars { get; init; } = 72;

    public int CooldownBars { get; init; } = 6;

    public decimal MaxDrawdownFraction { get; init; } = 0.12m;
}

/// <summary>
/// Perpetual futures carry-and-exhaustion strategy on an <see cref="AccountType.Margin"/> venue.
/// Combines 8-hour <see cref="FundingRateUpdate"/> crowding persistence with <c>EMA(12)</c>, <c>EMA(48)</c>,
/// and <c>ADX(14)</c> regime filters, entering via native <see cref="OrderFactory.BracketOrder"/> (linked
/// <c>reduceOnly</c> <c>StopMarket</c> + post-only <c>Limit</c> target evaluated along intrabar OHLC paths)
/// and ratcheting a Chandelier ATR trailing stop via <c>ModifyOrder</c>.
/// </summary>
public sealed class FundingRegimeCarryStrategy : Strategy<FundingRegimeCarryConfig>
{
    private readonly ExponentialMovingAverage _fastEma;
    private readonly ExponentialMovingAverage _slowEma;
    private readonly AverageDirectionalIndex _adx;
    private readonly AverageTrueRange _atr;
    private readonly RollingWindow _fundingHistory;

    private Instrument? _instrument;
    private ClientOrderId? _stopOrderId;
    private decimal? _latestFundingRate;
    private decimal _entryPrice;
    private decimal _entryAtr;
    private decimal _bestExtremePrice;
    private bool _trailArmed;
    private int _barsInPosition;
    private int _cooldownRemaining;
    private decimal _peakEquity;
    private bool _halted;

    public FundingRegimeCarryStrategy(FundingRegimeCarryConfig config)
        : base(config)
    {
        _fastEma = new ExponentialMovingAverage(config.FastEmaPeriod);
        _slowEma = new ExponentialMovingAverage(config.SlowEmaPeriod);
        _adx = new AverageDirectionalIndex(config.AdxPeriod);
        _atr = new AverageTrueRange(config.AtrPeriod);
        _fundingHistory = new RollingWindow(config.FundingWindow);
    }

    protected override void OnStart()
    {
        _instrument = Cache.Instrument(Config.MarketKey);
        if (_instrument is null)
        {
            Log.LogError("Instrument {MarketKey} not found in cache.", Config.MarketKey);
            return;
        }

        RegisterIndicatorForBars(Config.CandleSeries, _fastEma);
        RegisterIndicatorForBars(Config.CandleSeries, _slowEma);
        RegisterIndicatorForBars(Config.CandleSeries, _adx);
        RegisterIndicatorForBars(Config.CandleSeries, _atr);

        SubscribeBars(Config.CandleSeries);
        SubscribeFundingRates(Config.MarketKey);
    }

    protected override void OnFundingRate(FundingRateUpdate update)
    {
        if (update.MarketKey != Config.MarketKey)
        {
            return;
        }

        _latestFundingRate = update.Rate;
        _fundingHistory.Add(update.Rate);
    }

    protected override void OnBar(Bar bar)
    {
        if (_instrument is null || _halted)
        {
            return;
        }

        if (_cooldownRemaining > 0)
        {
            _cooldownRemaining--;
        }

        decimal close = bar.Close.Value;
        decimal high = bar.High.Value;
        decimal low = bar.Low.Value;

        if (CheckPortfolioDrawdown())
        {
            return;
        }

        decimal netPosition = Portfolio.NetPosition(Config.MarketKey);
        if (netPosition != 0m)
        {
            _barsInPosition++;
            ManageOpenPosition(netPosition, high, low, close);
            return;
        }

        _barsInPosition = 0;
        if (!_fastEma.IsInitialized
            || !_slowEma.IsInitialized
            || !_adx.IsInitialized
            || !_atr.IsInitialized
            || !_fundingHistory.IsFull
            || _latestFundingRate is not { } currentFunding
            || _cooldownRemaining > 0
            || Cache.OrdersOpenCount(marketKey: Config.MarketKey, strategyId: StrategyId) > 0)
        {
            return;
        }

        EvaluateCarryEntry(close, currentFunding);
    }

    private bool CheckPortfolioDrawdown()
    {
        decimal equity = CurrentEquityUsdt();
        if (equity <= 0m)
        {
            return false;
        }

        if (equity > _peakEquity)
        {
            _peakEquity = equity;
        }

        if (_peakEquity > 0m && ((_peakEquity - equity) / _peakEquity) >= Config.MaxDrawdownFraction)
        {
            _halted = true;
            Log.LogWarning("Drawdown guard tripped: peak {Peak} USDT, current {Equity} USDT.", _peakEquity, equity);
            CancelAllOrders(Config.MarketKey);
            if (!Portfolio.IsFlat(Config.MarketKey))
            {
                CloseAllPositions(Config.MarketKey);
            }

            return true;
        }

        return false;
    }

    private void ManageOpenPosition(decimal netPosition, decimal high, decimal low, decimal close)
    {
        if (_instrument is null)
        {
            return;
        }

        decimal tick = _instrument.PriceIncrement.Value;
        decimal atrRef = _entryAtr > 0m ? _entryAtr : (_atr.IsInitialized ? _atr.Value : 1m);
        decimal currentFunding = _latestFundingRate ?? 0m;

        if (netPosition < 0m)
        {
            if (low < _bestExtremePrice)
            {
                _bestExtremePrice = low;
            }

            if (_entryPrice - _bestExtremePrice >= Config.TrailActivateAtr * atrRef)
            {
                _trailArmed = true;
            }

            bool carryReversed = currentFunding <= Config.ShortExitFundingFlip && close > _fastEma.Value;
            bool timeExpired = _barsInPosition >= Config.MaxHoldBars;
            if (carryReversed || timeExpired)
            {
                CancelAllOrders(Config.MarketKey);
                CloseAllPositions(Config.MarketKey);
                return;
            }

            if (_trailArmed
                && _stopOrderId is { } stopId
                && Cache.IsOrderOpen(stopId)
                && Cache.Order(stopId) is { TriggerPrice: { } currentTrigger } stopOrder)
            {
                decimal candidateStop = AlignUpToTick(_bestExtremePrice + (Config.TrailDistanceAtr * atrRef), tick);
                if (candidateStop <= currentTrigger.Value - tick)
                {
                    if (candidateStop <= close + tick)
                    {
                        CancelAllOrders(Config.MarketKey);
                        CloseAllPositions(Config.MarketKey);
                    }
                    else
                    {
                        ModifyOrder(stopOrder, triggerPrice: _instrument.MakePrice(candidateStop));
                    }
                }
            }
        }
        else if (netPosition > 0m)
        {
            if (high > _bestExtremePrice)
            {
                _bestExtremePrice = high;
            }

            if (_bestExtremePrice - _entryPrice >= Config.TrailActivateAtr * atrRef)
            {
                _trailArmed = true;
            }

            bool carryReversed = currentFunding >= Config.LongExitFundingFlip && close < _fastEma.Value;
            bool timeExpired = _barsInPosition >= Config.MaxHoldBars;
            if (carryReversed || timeExpired)
            {
                CancelAllOrders(Config.MarketKey);
                CloseAllPositions(Config.MarketKey);
                return;
            }

            if (_trailArmed
                && _stopOrderId is { } stopId
                && Cache.IsOrderOpen(stopId)
                && Cache.Order(stopId) is { TriggerPrice: { } currentTrigger } stopOrder)
            {
                decimal candidateStop = AlignDownToTick(_bestExtremePrice - (Config.TrailDistanceAtr * atrRef), tick);
                if (candidateStop >= currentTrigger.Value + tick)
                {
                    if (candidateStop >= close - tick)
                    {
                        CancelAllOrders(Config.MarketKey);
                        CloseAllPositions(Config.MarketKey);
                    }
                    else
                    {
                        ModifyOrder(stopOrder, triggerPrice: _instrument.MakePrice(candidateStop));
                    }
                }
            }
        }
    }

    private void EvaluateCarryEntry(decimal close, decimal currentFunding)
    {
        if (_instrument is null || _atr.Value <= 0m || close <= 0m)
        {
            return;
        }

        decimal tick = _instrument.PriceIncrement.Value;
        decimal atr = _atr.Value;
        decimal meanFunding = _fundingHistory.Average;
        bool notRunawayTrend = _adx.Value <= Config.MaxRunawayAdx;
        decimal macroBuffer = Config.MacroEquilibriumBufferAtr * atr;

        // Short Carry + Long-Crowding Exhaustion:
        // Persistent positive funding while price stalls below EMA(12) from near/above macro EMA(48) equilibrium.
        bool shortSignal = currentFunding >= Config.ShortCrowdingRateThreshold
            && meanFunding >= Config.ShortMeanFundingThreshold
            && close < _fastEma.Value
            && _fastEma.Value >= _slowEma.Value - macroBuffer
            && (notRunawayTrend || _adx.MinusDi >= _adx.PlusDi);

        // Long Carry + Short-Crowding Squeeze:
        // Persistent negative funding while price reclaims EMA(12) from near/below macro EMA(48) equilibrium.
        bool longSignal = currentFunding <= Config.LongCrowdingRateThreshold
            && meanFunding <= Config.LongMeanFundingThreshold
            && close > _fastEma.Value
            && _fastEma.Value <= _slowEma.Value + macroBuffer
            && (notRunawayTrend || _adx.PlusDi >= _adx.MinusDi);

        if (!shortSignal && !longSignal)
        {
            return;
        }

        decimal sizeBtc = ComputeAtrRiskSizedQuantity(close, atr);
        decimal minQty = _instrument.MinQuantity?.Value ?? 0.001m;
        if (sizeBtc < minQty)
        {
            return;
        }

        OrderSide side = shortSignal ? OrderSide.Sell : OrderSide.Buy;
        string entryTag = shortSignal ? "SHORT_FUNDING_CARRY" : "LONG_FUNDING_CARRY";

        decimal rawStop = shortSignal
            ? close + (Config.InitialStopAtr * atr)
            : Math.Max(tick * 2m, close - (Config.InitialStopAtr * atr));
        decimal rawTarget = shortSignal
            ? Math.Max(tick * 2m, close - (Config.TakeProfitAtr * atr))
            : close + (Config.TakeProfitAtr * atr);

        decimal alignedStop = shortSignal
            ? Math.Max(close + (tick * 2m), AlignUpToTick(rawStop, tick))
            : Math.Min(close - (tick * 2m), AlignDownToTick(rawStop, tick));
        decimal alignedTarget = shortSignal
            ? Math.Min(close - (tick * 2m), AlignDownToTick(rawTarget, tick))
            : Math.Max(close + (tick * 2m), AlignUpToTick(rawTarget, tick));

        if (alignedStop <= 0m || alignedTarget <= 0m)
        {
            return;
        }

        OrderList bracket = OrderFactory.BracketOrder(
            Config.MarketKey,
            side,
            _instrument.MakeQuantity(sizeBtc),
            stopLossTrigger: _instrument.MakePrice(alignedStop),
            takeProfitPrice: _instrument.MakePrice(alignedTarget),
            takeProfitPostOnly: true,
            entryTags: [entryTag],
            stopLossTags: ["CARRY_ATR_STOP"],
            takeProfitTags: ["CARRY_MAKER_TP"]);

        _stopOrderId = bracket.Orders.Count > 1 ? bracket.Orders[1].ClientOrderId : null;
        SubmitOrderList(bracket);
    }

    private decimal ComputeAtrRiskSizedQuantity(decimal entryPrice, decimal atr)
    {
        if (_instrument is null)
        {
            return 0m;
        }

        decimal equity = CurrentEquityUsdt();
        if (equity <= 0m)
        {
            return 0m;
        }

        decimal stopDistance = Config.InitialStopAtr * atr;
        if (stopDistance <= 0m)
        {
            return 0m;
        }

        decimal riskBudgetUsdt = equity * Config.RiskPerTradeFraction;
        decimal rawRiskQty = riskBudgetUsdt / stopDistance;
        decimal maxNotionalQty = (equity * Config.MaxNotionalLeverage) / entryPrice;
        decimal cappedQty = Math.Min(rawRiskQty, maxNotionalQty);

        decimal step = _instrument.SizeIncrement.Value;
        if (step <= 0m)
        {
            return cappedQty;
        }

        return Math.Floor(cappedQty / step) * step;
    }

    private decimal CurrentEquityUsdt()
    {
        if (_instrument is null)
        {
            return 0m;
        }

        Account? account = Portfolio.Account(Config.MarketKey.Venue);
        if (account is null)
        {
            return 0m;
        }

        decimal cashBalance = account.BalanceTotal(_instrument.SettlementCurrency)?.Amount ?? 0m;
        decimal unrealized = Portfolio.UnrealizedPnl(Config.MarketKey)?.Amount ?? 0m;
        return cashBalance + unrealized;
    }

    private static decimal AlignUpToTick(decimal price, decimal tick) =>
        tick <= 0m ? price : Math.Ceiling(price / tick) * tick;

    private static decimal AlignDownToTick(decimal price, decimal tick) =>
        tick <= 0m ? price : Math.Floor(price / tick) * tick;

    protected override void OnPositionOpened(PositionOpened e)
    {
        if (e.MarketKey != Config.MarketKey)
        {
            return;
        }

        _entryPrice = e.AvgPxOpen;
        _entryAtr = _atr.IsInitialized && _atr.Value > 0m ? _atr.Value : (_entryPrice * 0.01m);
        _bestExtremePrice = _entryPrice;
        _trailArmed = false;
        _barsInPosition = 0;
    }

    protected override void OnPositionClosed(PositionClosed e)
    {
        if (e.MarketKey != Config.MarketKey)
        {
            return;
        }

        _stopOrderId = null;
        _entryPrice = 0m;
        _entryAtr = 0m;
        _trailArmed = false;
        _barsInPosition = 0;

        CancelAllOrders(Config.MarketKey);
        if (e.RealizedPnl.Amount < 0m)
        {
            _cooldownRemaining = Config.CooldownBars;
        }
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
}
