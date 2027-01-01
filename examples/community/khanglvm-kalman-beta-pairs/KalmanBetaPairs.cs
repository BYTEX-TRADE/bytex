using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Microsoft.Extensions.Logging;

namespace Khanglvm.KalmanBetaPairs;

public sealed record KalmanBetaPairsConfig : StrategyConfig
{
    public required MarketKey DependentMarket { get; init; }

    public required MarketKey HedgeMarket { get; init; }

    public required CandleSeries DependentSeries { get; init; }

    public required CandleSeries HedgeSeries { get; init; }

    public int WarmupBars { get; init; } = 60;

    public double ProcessNoiseAlpha { get; init; } = 5e-7;

    public double ProcessNoiseBeta { get; init; } = 5e-9;

    public double MeasurementNoise { get; init; } = 1e-4;

    public double InitialBeta { get; init; } = 1.0;

    public double EntryZ { get; init; } = 2.0;

    public double MinTurnZ { get; init; } = 0.25;

    public double ExitZ { get; init; } = 0.0;

    public double StopZ { get; init; } = 4.0;

    public int MaxHoldBars { get; init; } = 60;

    public int CooldownBars { get; init; } = 3;

    public decimal RiskPerTradePct { get; init; } = 0.01m;

    public decimal MaxGrossNotionalPct { get; init; } = 0.80m;

    public decimal HardTradeStopPct { get; init; } = 0.025m;

    public decimal MaxDrawdownPct { get; init; } = 0.12m;

    public decimal MinBeta { get; init; } = 0.35m;

    public decimal MaxBeta { get; init; } = 2.25m;

    public decimal OrderCollarBps { get; init; } = 10m;
}

/// <summary>
/// Beta-neutral (return-hedged) statistical pairs strategy on two synchronized perpetual instruments.
/// Estimates the time-varying log-price hedge ratio with an online two-state Kalman filter
/// and trades beta-weighted mean reversion of one-step-ahead standardized residuals.
/// </summary>
public sealed class KalmanBetaPairs : Strategy<KalmanBetaPairsConfig>
{
    private readonly OnlineKalmanFilter _kalman;
    private Instrument? _dependent;
    private Instrument? _hedge;

    private Bar? _pendingDependent;
    private Bar? _pendingHedge;
    private UnixNanos _lastEvaluatedTime;

    private decimal _lastDepPrice;
    private decimal _lastHedgePrice;
    private int _spreadDirection; // +1 = long dependent / short hedge; -1 = short dependent / long hedge; 0 = flat
    private int _barsHeld;
    private int _cooldownRemaining;
    private double _previousZ;
    private bool _hasPreviousZ;
    private decimal _entryEquity;
    private decimal _peakEquity;
    private bool _drawdownHalted;
    private bool _submittingPair;

    public KalmanBetaPairs(KalmanBetaPairsConfig config)
        : base(config)
    {
        _kalman = new OnlineKalmanFilter(
            config.ProcessNoiseAlpha,
            config.ProcessNoiseBeta,
            config.MeasurementNoise,
            config.InitialBeta);
    }

    protected override void OnStart()
    {
        _dependent = Cache.Instrument(Config.DependentMarket);
        _hedge = Cache.Instrument(Config.HedgeMarket);

        if (_dependent is null || _hedge is null)
        {
            Log.LogError(
                "Missing instrument(s): dependent={DependentFound}, hedge={HedgeFound}. Staying idle.",
                _dependent is not null,
                _hedge is not null);
            return;
        }

        SubscribeBars(Config.DependentSeries);
        SubscribeBars(Config.HedgeSeries);
    }

    protected override void OnBar(Bar bar)
    {
        if (_dependent is null || _hedge is null)
        {
            return;
        }

        if (bar.CandleSeries == Config.DependentSeries)
        {
            _pendingDependent = bar;
        }
        else if (bar.CandleSeries == Config.HedgeSeries)
        {
            _pendingHedge = bar;
        }
        else
        {
            return;
        }

        if (_pendingDependent is not { } depBar || _pendingHedge is not { } hedgeBar)
        {
            return;
        }

        // Wait until both legs have closed at the exact same bar timestamp.
        if (depBar.EventTime != hedgeBar.EventTime)
        {
            return;
        }

        if (depBar.EventTime == _lastEvaluatedTime)
        {
            return;
        }

        _lastEvaluatedTime = depBar.EventTime;

        EvaluatePair(depBar, hedgeBar);
    }

    private void EvaluatePair(Bar depBar, Bar hedgeBar)
    {
        if (_dependent is null || _hedge is null)
        {
            return;
        }

        _lastDepPrice = depBar.Close.Value;
        _lastHedgePrice = hedgeBar.Close.Value;

        KalmanStep step = _kalman.Update(depBar.Close.Value, hedgeBar.Close.Value);
        double prevZ = _previousZ;
        bool hasPrevZ = _hasPreviousZ;
        _previousZ = step.ZScore;
        _hasPreviousZ = true;

        decimal equity = CurrentEquity();
        if (equity > _peakEquity)
        {
            _peakEquity = equity;
        }

        if (_peakEquity > 0m && equity > 0m)
        {
            decimal drawdown = (_peakEquity - equity) / _peakEquity;
            if (drawdown >= Config.MaxDrawdownPct && !_drawdownHalted)
            {
                _drawdownHalted = true;
                Log.LogWarning("Drawdown brake tripped at {Drawdown:P2}. Flattening and halting new entries.", drawdown);
                FlattenPair(applyCooldown: true);
                return;
            }
        }

        bool depFlat = Portfolio.IsFlat(Config.DependentMarket);
        bool hedgeFlat = Portfolio.IsFlat(Config.HedgeMarket);

        // Guard against orphan single-leg exposure.
        if (depFlat != hedgeFlat)
        {
            FlattenPair(applyCooldown: true);
            return;
        }

        if (depFlat && hedgeFlat)
        {
            _spreadDirection = 0;
            _barsHeld = 0;

            if (Cache.OrdersOpenCount(strategyId: StrategyId) > 0)
            {
                return;
            }

            if (_cooldownRemaining > 0)
            {
                _cooldownRemaining--;
                return;
            }

            if (_drawdownHalted || !hasPrevZ || _kalman.Observations < Config.WarmupBars)
            {
                return;
            }

            if (!double.IsFinite(step.PriorBeta) || !double.IsFinite(step.ZScore) || !double.IsFinite(step.InnovationStd))
            {
                return;
            }

            decimal beta = (decimal)step.PriorBeta;
            if (beta < Config.MinBeta || beta > Config.MaxBeta)
            {
                return;
            }

            // Turn confirmation: enter only after an extreme dislocation turns back toward equilibrium.
            bool longTurn = prevZ <= -Config.EntryZ && step.ZScore > prevZ && step.ZScore < -Config.MinTurnZ;
            bool shortTurn = prevZ >= Config.EntryZ && step.ZScore < prevZ && step.ZScore > Config.MinTurnZ;

            if (longTurn)
            {
                EnterSpread(+1, beta, step.InnovationStd, depBar.Close.Value, hedgeBar.Close.Value, equity);
            }
            else if (shortTurn)
            {
                EnterSpread(-1, beta, step.InnovationStd, depBar.Close.Value, hedgeBar.Close.Value, equity);
            }

            return;
        }

        if (_spreadDirection == 0 || _drawdownHalted)
        {
            FlattenPair(applyCooldown: _drawdownHalted);
            return;
        }

        _barsHeld++;

        decimal unrealized = CombinedUnrealizedPnl();
        bool hardStopHit = _entryEquity > 0m && unrealized <= -(_entryEquity * Config.HardTradeStopPct);
        bool zStopHit = (_spreadDirection > 0 && step.ZScore <= -Config.StopZ)
            || (_spreadDirection < 0 && step.ZScore >= Config.StopZ);
        bool reverted = (_spreadDirection > 0 && step.ZScore >= -Config.ExitZ)
            || (_spreadDirection < 0 && step.ZScore <= Config.ExitZ);
        bool timedOut = _barsHeld >= Config.MaxHoldBars;

        if (hardStopHit || zStopHit)
        {
            FlattenPair(applyCooldown: true);
        }
        else if (reverted || timedOut)
        {
            FlattenPair(applyCooldown: false);
        }
    }

    private void EnterSpread(
        int direction,
        decimal beta,
        double innovationStd,
        decimal depPrice,
        decimal hedgePrice,
        decimal equity)
    {
        if (_dependent is null || _hedge is null || equity <= 0m || depPrice <= 0m || hedgePrice <= 0m)
        {
            return;
        }

        decimal stopSpreadReturn = (decimal)(Math.Max(Config.StopZ - Config.EntryZ, 0.5) * Math.Max(innovationStd, 1e-4));
        decimal riskDollars = equity * Config.RiskPerTradePct;
        decimal uncappedDepNotional = riskDollars / stopSpreadReturn;

        // Enforce strict gross notional ceiling across both legs: notionalY * (1 + beta) <= equity * MaxGrossNotionalPct.
        decimal maxGrossNotional = equity * Config.MaxGrossNotionalPct;
        decimal maxDepNotional = maxGrossNotional / (1m + beta);
        decimal depNotional = Math.Min(uncappedDepNotional, maxDepNotional);
        decimal hedgeNotional = depNotional * beta;

        Quantity depQty = _dependent.MakeQuantity(depNotional / depPrice);
        Quantity hedgeQty = _hedge.MakeQuantity(hedgeNotional / hedgePrice);

        if (!MeetsMinimums(_dependent, depQty, depPrice) || !MeetsMinimums(_hedge, hedgeQty, hedgePrice))
        {
            return;
        }

        OrderSide depSide = direction > 0 ? OrderSide.Buy : OrderSide.Sell;
        OrderSide hedgeSide = direction > 0 ? OrderSide.Sell : OrderSide.Buy;

        Price depLimit = CollarPrice(_dependent, depPrice, depSide);
        Price hedgeLimit = CollarPrice(_hedge, hedgePrice, hedgeSide);

        _spreadDirection = direction;
        _barsHeld = 0;
        _entryEquity = equity;

        _submittingPair = true;
        try
        {
            SubmitOrder(OrderFactory.Limit(Config.DependentMarket, depSide, depQty, depLimit, TimeInForce.Ioc));
            SubmitOrder(OrderFactory.Limit(Config.HedgeMarket, hedgeSide, hedgeQty, hedgeLimit, TimeInForce.Ioc));
        }
        finally
        {
            _submittingPair = false;
        }

        GuardOrphanLeg();
    }

    private void FlattenPair(bool applyCooldown)
    {
        FlattenLeg(_dependent, Config.DependentMarket, _lastDepPrice);
        FlattenLeg(_hedge, Config.HedgeMarket, _lastHedgePrice);

        _spreadDirection = 0;
        _barsHeld = 0;
        _entryEquity = 0m;
        if (applyCooldown)
        {
            _cooldownRemaining = Config.CooldownBars;
        }
    }

    private void FlattenLeg(Instrument? instrument, MarketKey market, decimal referencePrice)
    {
        decimal net = Portfolio.NetPosition(market);
        if (net == 0m)
        {
            return;
        }

        if (instrument is null || referencePrice <= 0m)
        {
            CloseAllPositions(market, reduceOnly: true);
            return;
        }

        OrderSide exitSide = net > 0m ? OrderSide.Sell : OrderSide.Buy;
        Quantity exitQty = instrument.MakeQuantity(Math.Abs(net));
        if (exitQty.Value <= 0m)
        {
            CloseAllPositions(market, reduceOnly: true);
            return;
        }

        Price exitLimit = CollarPrice(instrument, referencePrice, exitSide);
        SubmitOrder(OrderFactory.Limit(market, exitSide, exitQty, exitLimit, TimeInForce.Ioc, reduceOnly: true));
    }

    private Price CollarPrice(Instrument instrument, decimal referencePrice, OrderSide side)
    {
        decimal factor = Config.OrderCollarBps / 10_000m;
        decimal raw = side == OrderSide.Buy
            ? referencePrice * (1m + factor)
            : referencePrice * (1m - factor);
        return instrument.MakePrice(raw);
    }

    private decimal CurrentEquity()
    {
        Account? account = Portfolio.Account(Config.DependentMarket.Venue);
        decimal balance = account?.BalanceTotal(Currencies.USDT)?.Amount ?? 0m;
        return balance + CombinedUnrealizedPnl();
    }

    private decimal CombinedUnrealizedPnl()
    {
        decimal depPnl = Portfolio.UnrealizedPnl(Config.DependentMarket)?.Amount ?? 0m;
        decimal hedgePnl = Portfolio.UnrealizedPnl(Config.HedgeMarket)?.Amount ?? 0m;
        return depPnl + hedgePnl;
    }

    private static bool MeetsMinimums(Instrument instrument, Quantity quantity, decimal price)
    {
        if (quantity.Value <= 0m)
        {
            return false;
        }

        if (instrument.MinQuantity is { } minQty && quantity.Value < minQty.Value)
        {
            return false;
        }

        if (instrument.MinNotional is { } minNotional && quantity.Value * price < minNotional.Amount)
        {
            return false;
        }

        return true;
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
    }

    protected override void OnOrderCanceled(OrderCanceled e)
    {
        GuardOrphanLeg();
    }

    protected override void OnOrderRejected(OrderRejected e)
    {
        GuardOrphanLeg();
    }

    private void GuardOrphanLeg()
    {
        if (_submittingPair || _dependent is null || _hedge is null)
        {
            return;
        }

        if (Cache.OrdersOpenCount(strategyId: StrategyId) > 0)
        {
            return;
        }

        bool depFlat = Portfolio.IsFlat(Config.DependentMarket);
        bool hedgeFlat = Portfolio.IsFlat(Config.HedgeMarket);
        if (depFlat != hedgeFlat)
        {
            FlattenPair(applyCooldown: true);
        }
    }

    protected override void OnStop()
    {
        if (_dependent is null || _hedge is null)
        {
            return;
        }

        CancelAllOrders(Config.DependentMarket);
        CancelAllOrders(Config.HedgeMarket);
        FlattenPair(applyCooldown: false);
        if (!Portfolio.IsFlat(Config.DependentMarket) || !Portfolio.IsFlat(Config.HedgeMarket))
        {
            CloseAllPositionsAllInstruments(reduceOnly: true);
        }
    }
}
