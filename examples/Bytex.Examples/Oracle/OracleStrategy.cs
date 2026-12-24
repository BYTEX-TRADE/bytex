using Bytex.Core.Caching;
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

namespace Bytex.Examples.Oracle;

public sealed record OracleConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    public int FastEmaPeriod { get; init; } = 10;

    public int SlowEmaPeriod { get; init; } = 30;

    public int AdxPeriod { get; init; } = 14;

    public int AtrPeriod { get; init; } = 14;

    public int RsiPeriod { get; init; } = 14;

    public int BollingerPeriod { get; init; } = 20;

    public decimal BollingerWidth { get; init; } = 2m;

    public OracleRegimeThresholds RegimeThresholds { get; init; } = new();

    public OracleSignalWeights SignalWeights { get; init; } = new();

    public OracleOpportunityPolicy OpportunityPolicy { get; init; } = new();

    public OracleRiskParameters Risk { get; init; } = new();

    public decimal MinimumRiskReward { get; init; } = 1.5m;

    public TimeSpan MaximumDataAge { get; init; } = TimeSpan.FromMinutes(5);

    public int MaximumDecisionHistory { get; init; } = 2_000;

    public int MaximumClosedTradeHistory { get; init; } = 2_000;

    public void Validate()
    {
        if (MarketKey != CandleSeries.MarketKey)
        {
            throw new ArgumentException("The configured candle series must belong to the configured market.", nameof(CandleSeries));
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(FastEmaPeriod, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(SlowEmaPeriod, 2);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(FastEmaPeriod, SlowEmaPeriod);
        ArgumentOutOfRangeException.ThrowIfLessThan(AdxPeriod, 2);
        ArgumentOutOfRangeException.ThrowIfLessThan(AtrPeriod, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(RsiPeriod, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(BollingerPeriod, 2);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(BollingerWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MinimumRiskReward);
        if (MaximumDataAge <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(MaximumDataAge));
        }
        ArgumentOutOfRangeException.ThrowIfLessThan(MaximumDecisionHistory, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(MaximumClosedTradeHistory, 1);
        ArgumentNullException.ThrowIfNull(RegimeThresholds);
        ArgumentNullException.ThrowIfNull(SignalWeights);
        ArgumentNullException.ThrowIfNull(OpportunityPolicy);
        ArgumentNullException.ThrowIfNull(Risk);
        RegimeThresholds.Validate();
        SignalWeights.Validate();
        OpportunityPolicy.Validate();
        Risk.Validate();
    }
}

/// <summary>
/// Long-only adaptive example: follows confirmed trends, buys lower-band range reversion, and declines other conditions.
/// It is intended for backtest demonstrations; live execution has not been validated.
/// </summary>
public sealed class OracleStrategy : Strategy<OracleConfig>
{
    private readonly ExponentialMovingAverage _fast;
    private readonly ExponentialMovingAverage _slow;
    private readonly AverageDirectionalIndex _adx;
    private readonly AverageTrueRange _atr;
    private readonly RelativeStrengthIndex _rsi;
    private readonly BollingerBands _bands;
    private readonly OracleRegimeDetector _regimeDetector;
    private readonly List<OracleDecisionRecord> _decisions = [];
    private readonly List<OracleClosedTrade> _closedTrades = [];
    private readonly Dictionary<PositionId, OracleRegime> _entryRegimes = [];
    private Instrument? _instrument;
    private OracleRegime? _pendingEntryRegime;
    private int _consecutiveLosses;
    private int _barsSinceLoss;
    private bool _hasClosedAtLoss;
    private bool _protectionFaulted;
    private long _evaluationSequence;

    public OracleStrategy(OracleConfig config)
        : base(Validate(config))
    {
        _fast = new ExponentialMovingAverage(config.FastEmaPeriod);
        _slow = new ExponentialMovingAverage(config.SlowEmaPeriod);
        _adx = new AverageDirectionalIndex(config.AdxPeriod);
        _atr = new AverageTrueRange(config.AtrPeriod);
        _rsi = new RelativeStrengthIndex(config.RsiPeriod);
        _bands = new BollingerBands(config.BollingerPeriod, config.BollingerWidth);
        _regimeDetector = new OracleRegimeDetector(config.RegimeThresholds);
    }

    public IReadOnlyList<OracleDecisionRecord> Decisions => _decisions.AsReadOnly();

    public IReadOnlyList<OracleClosedTrade> ClosedTrades => _closedTrades.AsReadOnly();

    public IReadOnlyDictionary<OracleRegime, int> RejectionsByRegime => _decisions
        .Where(d => d.Action == OracleAction.NoTrade)
        .GroupBy(d => d.Regime)
        .OrderBy(g => g.Key)
        .ToDictionary(g => g.Key, g => g.Count());

    public IReadOnlyDictionary<OracleRejectionReason, int> RejectionsByReason => _decisions
        .Where(d => d.Action == OracleAction.NoTrade)
        .SelectMany(d => d.RejectionReasons.Distinct())
        .GroupBy(reason => reason)
        .OrderBy(g => g.Key)
        .ToDictionary(g => g.Key, g => g.Count());

    protected override void OnStart()
    {
        _instrument = Cache.Instrument(Config.MarketKey);
        if (_instrument is null)
        {
            Log.LogError("ORACLE instrument {MarketKey} is missing; strategy will remain idle.", Config.MarketKey);
            return;
        }

        RegisterIndicatorForBars(Config.CandleSeries, _fast);
        RegisterIndicatorForBars(Config.CandleSeries, _slow);
        RegisterIndicatorForBars(Config.CandleSeries, _adx);
        RegisterIndicatorForBars(Config.CandleSeries, _atr);
        RegisterIndicatorForBars(Config.CandleSeries, _rsi);
        RegisterIndicatorForBars(Config.CandleSeries, _bands);
        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        if (_instrument is null || bar.IsRevision)
        {
            return;
        }

        if (_hasClosedAtLoss)
        {
            _barsSinceLoss++;
        }

        bool sufficient = _fast.IsInitialized && _slow.IsInitialized && _adx.IsInitialized &&
            _atr.IsInitialized && _rsi.IsInitialized && _bands.IsInitialized;
        bool stale = bar.EventTime > Clock.Timestamp || Clock.Timestamp - bar.EventTime > Config.MaximumDataAge;
        OracleMarketFeatures features = new(
            bar.Close.Value,
            _fast.Value,
            _slow.Value,
            _adx.Value,
            _atr.Value,
            _rsi.Value,
            _bands.Upper,
            _bands.Middle,
            _bands.Lower,
            sufficient,
            stale);
        OracleRegimeAnalysis regime = _regimeDetector.Update(features);
        OracleSignalAnalysis signals = OracleSignalAnalyzer.Evaluate(features, regime, Config.SignalWeights);

        IReadOnlyList<Position> ownPositions = Cache.PositionsOpen(
            marketKey: Config.MarketKey, strategyId: StrategyId);
        decimal ownNetPosition = ownPositions.Sum(position => position.SignedQuantity);
        if (ownNetPosition > 0m)
        {
            ManageOpenPosition(bar, features, regime, signals);
            return;
        }

        TryEnter(bar, features, regime, signals);
    }

    private void TryEnter(Bar bar, OracleMarketFeatures features, OracleRegimeAnalysis regime, OracleSignalAnalysis signals)
    {
        bool entryRegime = regime.Regime is OracleRegime.StrongUptrend or OracleRegime.Ranging;
        bool candidate = entryRegime && signals.Direction == OracleDirection.Bullish;
        if (!candidate)
        {
            List<OracleRejectionReason> ineligibleReasons = [];
            if (!features.HasSufficientData)
            {
                ineligibleReasons.Add(OracleRejectionReason.InsufficientData);
            }

            if (features.IsStale)
            {
                ineligibleReasons.Add(OracleRejectionReason.StaleMarketData);
            }

            if (!features.HasValidPrices)
            {
                ineligibleReasons.Add(OracleRejectionReason.InvalidPrice);
            }

            if (regime.Regime == OracleRegime.Uncertain)
            {
                ineligibleReasons.Add(OracleRejectionReason.UncertainRegime);
            }
            else if (regime.Regime == OracleRegime.HighVolatility)
            {
                ineligibleReasons.Add(OracleRejectionReason.HighVolatility);
            }
            else if (regime.Regime == OracleRegime.LowVolatility)
            {
                ineligibleReasons.Add(OracleRejectionReason.LowVolatility);
            }
            else if (!entryRegime)
            {
                ineligibleReasons.Add(OracleRejectionReason.IneligibleRegime);
            }

            if (signals.Direction == OracleDirection.Neutral)
            {
                ineligibleReasons.Add(OracleRejectionReason.NoDirectionalSignal);
            }
            else if (signals.Direction == OracleDirection.Bearish)
            {
                ineligibleReasons.Add(OracleRejectionReason.UnsupportedDirection);
            }

            if (_protectionFaulted)
            {
                ineligibleReasons.Add(OracleRejectionReason.ProtectionFailure);
            }

            string rationale = regime.Regime switch
            {
                OracleRegime.Ranging => "Range entry conditions are not present; wait for a justified lower-band reversion.",
                OracleRegime.StrongDowntrend => "The initial strategy is long-only and will not enter a downtrend.",
                OracleRegime.HighVolatility => "Volatility is elevated; entries are disabled until conditions normalize.",
                OracleRegime.LowVolatility => "Volatility is compressed; entries are disabled pending a separately validated expansion rule.",
                _ => "Regime or signal evidence is insufficient; remain inactive.",
            };
            if (_protectionFaulted)
            {
                rationale = "Entry is disabled after a protective-order failure while exit recovery is monitored.";
            }

            Record(bar, features, regime, signals, OracleAction.NoTrade, ineligibleReasons.Distinct().ToArray(), rationale);
            return;
        }

        decimal target = regime.Regime == OracleRegime.Ranging
            ? features.BollingerMiddle
            : features.Close + features.Atr * Config.Risk.TakeProfitAtrMultiple;

        IReadOnlyList<Position> openPositions = Cache.PositionsOpen(strategyId: StrategyId);
        IReadOnlyList<Order> openOrders = Cache.OrdersOpen(strategyId: StrategyId);
        IReadOnlyList<Position> marketPositions = Cache.PositionsOpen(marketKey: Config.MarketKey);
        IReadOnlyList<Order> marketOrders = Cache.OrdersOpen(marketKey: Config.MarketKey);
        decimal grossPosition = marketPositions.Sum(p => Math.Abs(p.SignedQuantity));
        decimal exposure = grossPosition * features.Close * _instrument!.Multiplier.Value;
        var account = Portfolio.Account(Config.MarketKey.Venue);
        bool accountAvailable = account?.BalanceFree(_instrument.QuoteCurrency) is { Amount: > 0m };
        bool cooldown = _hasClosedAtLoss &&
            _consecutiveLosses >= Config.Risk.ConsecutiveLossesBeforeCooldown &&
            _barsSinceLoss <= Config.Risk.CooldownBars;
        bool positionCapacity = openPositions.Count < Config.Risk.MaximumSimultaneousPositions && marketPositions.Count == 0;
        bool orderCapacity = openOrders.Count < Config.Risk.MaximumOpenOrders && marketOrders.Count == 0;
        bool exposureAvailable = exposure < Config.Risk.MaximumExposure;
        OracleRiskAssessment risk = OracleRiskManager.Assess(
            _instrument!, account, features, target, grossPosition, exposure, Config.Risk);

        List<OracleRejectionReason> reasons = OracleOpportunityEvaluator.Evaluate(
            features, regime, signals, Config.OpportunityPolicy, risk.RiskReward,
            Config.MinimumRiskReward, accountAvailable, cooldown, exposureAvailable,
            positionCapacity, orderCapacity, marketPositions.Count > 0 || marketOrders.Count > 0).ToList();
        reasons.AddRange(risk.RejectionReasons);
        if (_protectionFaulted)
        {
            reasons.Add(OracleRejectionReason.ProtectionFailure);
        }

        if (!risk.IsAllowed && reasons.Count == 0)
        {
            reasons.Add(OracleRejectionReason.InvalidPrice);
        }

        reasons = reasons.Distinct().ToList();
        if (reasons.Count > 0 || !risk.IsAllowed)
        {
            Record(bar, features, regime, signals, OracleAction.NoTrade, reasons,
                $"Candidate opportunity rejected: {string.Join(", ", reasons)}.",
                stopPrice: risk.StopPrice?.Value,
                targetPrice: risk.TargetPrice?.Value,
                riskReward: risk.RiskReward,
                estimatedRisk: risk.EstimatedRisk,
                riskBudget: risk.RiskBudget);
            return;
        }

        OracleDecisionRecord decision = Record(
            bar, features, regime, signals, OracleAction.EnterLong, [],
            regime.Regime == OracleRegime.Ranging
                ? "Bullish range evidence supports a mean-reversion entry toward the range midpoint."
                : "Confirmed uptrend and bullish evidence support a volatility-sized long entry.",
            risk.Quantity.Value, risk.StopPrice?.Value, risk.TargetPrice?.Value,
            risk.RiskReward, risk.EstimatedRisk, risk.RiskBudget);
        _pendingEntryRegime = regime.Regime;

        OrderList bracket = OrderFactory.BracketOrder(
            Config.MarketKey,
            OrderSide.Buy,
            risk.Quantity,
            risk.StopPrice!.Value,
            risk.TargetPrice!.Value,
            entryType: OrderType.Market,
            stopLossType: OrderType.StopMarket,
            takeProfitType: OrderType.Limit,
            entryTags: [$"oracle:{decision.EvaluationId}", "oracle-entry"],
            stopLossTags: ["oracle-stop"],
            takeProfitTags: ["oracle-target"]);
        SubmitOrderList(bracket);
    }

    private void ManageOpenPosition(Bar bar, OracleMarketFeatures features, OracleRegimeAnalysis regime, OracleSignalAnalysis signals)
    {
        IReadOnlyList<Order> orders = Cache.OrdersOpen(marketKey: Config.MarketKey, strategyId: StrategyId);
        if (_protectionFaulted)
        {
            if (!Cache.Orders(marketKey: Config.MarketKey, strategyId: StrategyId)
                    .Any(o => !o.IsClosed && o.Tags.Contains("oracle-protection-failure", StringComparer.Ordinal)))
            {
                RequestProtectionFailureExit();
            }

            Record(bar, features, regime, signals, OracleAction.Hold,
                [OracleRejectionReason.ProtectionFailure],
                "A protective-order failure has disabled entries; a reduce-only recovery exit is outstanding or being retried.");
            return;
        }

        bool exitWorking = orders.Any(o => o.Tags.Contains("oracle-signal-exit", StringComparer.Ordinal));
        bool adverse = regime.Regime is OracleRegime.StrongDowntrend or OracleRegime.HighVolatility or OracleRegime.Uncertain ||
            (signals.Direction == OracleDirection.Bearish &&
             signals.Confidence >= Config.OpportunityPolicy.MinimumConfidence &&
             signals.Agreement >= Config.OpportunityPolicy.MinimumAgreement);

        if (!adverse || exitWorking)
        {
            Record(bar, features, regime, signals, OracleAction.Hold, [],
                exitWorking ? "An exit order is already working; no duplicate order is submitted." : "The open long remains within its current regime and signal rules.");
            return;
        }

        CancelAllOrders(Config.MarketKey);
        CloseAllPositions(Config.MarketKey, reduceOnly: true, tags: ["oracle-signal-exit"]);
        Record(bar, features, regime, signals, OracleAction.ExitLong, [],
            "The regime or confirmed directional evidence invalidated the long; working orders are cancelled and the position is closed reduce-only.");
    }

    private OracleDecisionRecord Record(
        Bar bar,
        OracleMarketFeatures features,
        OracleRegimeAnalysis regime,
        OracleSignalAnalysis signals,
        OracleAction action,
        IReadOnlyList<OracleRejectionReason> reasons,
        string rationale,
        decimal? quantity = null,
        decimal? stopPrice = null,
        decimal? targetPrice = null,
        decimal? riskReward = null,
        decimal? estimatedRisk = null,
        decimal? riskBudget = null)
    {
        string id = $"{StrategyId.Value}-{bar.EventTime.Value}-{++_evaluationSequence}";
        OracleDecisionRecord decision = new(
            id, bar.EventTime, Config.MarketKey, regime.Regime, regime.Confidence,
            signals.Direction, signals.BullishEvidence, signals.BearishEvidence,
            signals.Agreement, signals.Strength, signals.Confidence, signals.IsConflicting,
            regime.CandidateRegime, features.AtrPercent, action,
            reasons, [.. regime.Evidence, .. signals.Evidence], rationale,
            quantity, stopPrice, targetPrice, riskReward, estimatedRisk, riskBudget);
        _decisions.Add(decision);
        if (_decisions.Count > Config.MaximumDecisionHistory)
        {
            _decisions.RemoveAt(0);
        }

        return decision;
    }

    protected override void OnPositionOpened(PositionOpened e)
    {
        _entryRegimes[e.PositionId] = _pendingEntryRegime ?? OracleRegime.Uncertain;
        _pendingEntryRegime = null;
        Log.LogInformation("ORACLE opened {Side} {MarketKey} quantity {Quantity}", e.Side, e.MarketKey, e.Quantity);
    }

    protected override void OnPositionClosed(PositionClosed e)
    {
        OracleRegime entryRegime = _entryRegimes.Remove(e.PositionId, out OracleRegime stored)
            ? stored
            : OracleRegime.Uncertain;
        _closedTrades.Add(new OracleClosedTrade(e.PositionId, entryRegime, e.RealizedPnl.Amount, e.Duration));
        if (_closedTrades.Count > Config.MaximumClosedTradeHistory)
        {
            _closedTrades.RemoveAt(0);
        }

        if (e.RealizedPnl.Amount < 0m)
        {
            _consecutiveLosses++;
            _barsSinceLoss = 0;
            _hasClosedAtLoss = true;
        }
        else
        {
            _consecutiveLosses = 0;
            _barsSinceLoss = Config.Risk.CooldownBars;
            _hasClosedAtLoss = false;
        }
    }

    protected override void OnOrderRejected(OrderRejected e)
    {
        Order? order = Cache.Order(e.ClientOrderId);
        if (order is { IsReduceOnly: false })
        {
            _pendingEntryRegime = null;
        }

        if (IsProtectiveOrder(order))
        {
            RequestProtectionFailureExit(e.Reason);
        }

        Log.LogWarning("ORACLE order rejected for {MarketKey}: {Reason}", e.MarketKey, e.Reason);
    }

    protected override void OnOrderDenied(OrderDenied e)
    {
        Order? order = Cache.Order(e.ClientOrderId);
        if (order is { IsReduceOnly: false })
        {
            _pendingEntryRegime = null;
        }

        if (IsProtectiveOrder(order))
        {
            RequestProtectionFailureExit(e.Reason);
        }

        Log.LogWarning("ORACLE order denied for {MarketKey}: {Reason}", e.MarketKey, e.Reason);
    }

    protected override void OnOrderExpired(OrderExpired e)
    {
        if (IsProtectiveOrder(Cache.Order(e.ClientOrderId)))
        {
            RequestProtectionFailureExit("Protective order expired.");
        }
    }

    protected override void OnOrderCancelRejected(OrderCancelRejected e)
    {
        if (IsProtectiveOrder(Cache.Order(e.ClientOrderId)))
        {
            RequestProtectionFailureExit(e.Reason);
        }
    }

    protected override void OnOrderModifyRejected(OrderModifyRejected e)
    {
        if (IsProtectiveOrder(Cache.Order(e.ClientOrderId)))
        {
            RequestProtectionFailureExit(e.Reason);
        }
    }

    protected override void OnStop()
    {
        if (_instrument is null)
        {
            return;
        }

        CancelAllOrders(Config.MarketKey);
        CloseAllPositions(Config.MarketKey, reduceOnly: true, tags: ["oracle-shutdown"]);
    }

    protected override void OnReset()
    {
        base.OnReset();
        _regimeDetector.Reset();
        _decisions.Clear();
        _closedTrades.Clear();
        _entryRegimes.Clear();
        _pendingEntryRegime = null;
        _consecutiveLosses = 0;
        _barsSinceLoss = 0;
        _hasClosedAtLoss = false;
        _protectionFaulted = false;
        _evaluationSequence = 0;
    }

    private static bool IsProtectiveOrder(Order? order) =>
        order is not null &&
        (order.Tags.Contains("oracle-stop", StringComparer.Ordinal) ||
         order.Tags.Contains("oracle-target", StringComparer.Ordinal));

    private void RequestProtectionFailureExit(string? reason = null)
    {
        bool firstFailure = !_protectionFaulted;
        _protectionFaulted = true;
        if (firstFailure)
        {
            Log.LogCritical(
                "ORACLE protective order failure on {MarketKey}; requesting reduce-only recovery exit. Reason: {Reason}",
                Config.MarketKey, reason ?? "No reason supplied.");
            CancelAllOrders(Config.MarketKey);
        }

        if (!Cache.Orders(marketKey: Config.MarketKey, strategyId: StrategyId)
                .Any(o => !o.IsClosed && o.Tags.Contains("oracle-protection-failure", StringComparer.Ordinal)))
        {
            CloseAllPositions(Config.MarketKey, reduceOnly: true, tags: ["oracle-protection-failure"]);
        }
    }

    private static OracleConfig Validate(OracleConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        config.Validate();
        return config with { ManageContingentOrders = true };
    }
}
