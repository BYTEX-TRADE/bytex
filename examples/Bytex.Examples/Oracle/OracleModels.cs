using Bytex.Core.Model;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;

namespace Bytex.Examples.Oracle;

public enum OracleRegime
{
    Uncertain,
    StrongUptrend,
    StrongDowntrend,
    Ranging,
    HighVolatility,
    LowVolatility,
}

public enum OracleDirection
{
    Neutral,
    Bullish,
    Bearish,
}

public enum OracleAction
{
    NoTrade,
    EnterLong,
    Hold,
    ExitLong,
}

public enum OracleRejectionReason
{
    InsufficientData,
    StaleMarketData,
    UncertainRegime,
    HighVolatility,
    LowVolatility,
    ConflictingSignals,
    LowConfidence,
    NoDirectionalSignal,
    UnsupportedDirection,
    PoorRiskReward,
    AccountUnavailable,
    InvalidPrice,
    ExposureLimit,
    PositionLimit,
    OpenOrderLimit,
    ExistingOrder,
    Cooldown,
    UnsupportedInstrument,
    InvalidCurrencyConfiguration,
    UnsupportedSettlementCurrency,
    QuantityBelowMinimum,
    IneligibleRegime,
    ProtectionFailure,
}

public sealed record OracleRegimeThresholds
{
    public decimal TrendAdx { get; init; } = 25m;

    public decimal RangeAdx { get; init; } = 20m;

    public decimal MinimumTrendSeparationPercent { get; init; } = 0.05m;

    public decimal HighVolatilityAtrPercent { get; init; } = 2m;

    public decimal LowVolatilityAtrPercent { get; init; } = 0.2m;

    public decimal MaximumRangeBollingerWidthPercent { get; init; } = 4m;

    public int RegimeConfirmationBars { get; init; } = 2;

    public void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfNegative(RangeAdx);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(TrendAdx, RangeAdx);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(TrendAdx, 100m);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MinimumTrendSeparationPercent);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(HighVolatilityAtrPercent);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(LowVolatilityAtrPercent);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(LowVolatilityAtrPercent, HighVolatilityAtrPercent);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaximumRangeBollingerWidthPercent);
        ArgumentOutOfRangeException.ThrowIfLessThan(RegimeConfirmationBars, 1);
    }
}

public sealed record OracleSignalWeights
{
    public decimal Trend { get; init; } = 45m;

    public decimal Momentum { get; init; } = 30m;

    public decimal RangePosition { get; init; } = 25m;

    public void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfNegative(Trend);
        ArgumentOutOfRangeException.ThrowIfNegative(Momentum);
        ArgumentOutOfRangeException.ThrowIfNegative(RangePosition);
        if (Trend + Momentum + RangePosition <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(Trend), "At least one signal weight must be positive.");
        }
    }
}

public sealed record OracleMarketFeatures(
    decimal Close,
    decimal EmaFast,
    decimal EmaSlow,
    decimal Adx,
    decimal Atr,
    decimal Rsi,
    decimal BollingerUpper,
    decimal BollingerMiddle,
    decimal BollingerLower,
    bool HasSufficientData = true,
    bool IsStale = false)
{
    public decimal AtrPercent => Close <= 0m ? 0m : Atr / Close * 100m;

    public decimal EmaSeparationPercent => Close <= 0m ? 0m : Math.Abs(EmaFast - EmaSlow) / Close * 100m;

    public decimal BollingerWidthPercent => BollingerMiddle <= 0m
        ? 0m
        : (BollingerUpper - BollingerLower) / BollingerMiddle * 100m;

    public bool HasValidPrices =>
        Close > 0m && EmaFast > 0m && EmaSlow > 0m && Atr > 0m && Adx is >= 0m and <= 100m &&
        BollingerUpper >= BollingerMiddle &&
        BollingerMiddle >= BollingerLower && BollingerLower > 0m &&
        Rsi is >= 0m and <= 100m;
}

public sealed record OracleRegimeAnalysis(
    OracleRegime Regime,
    decimal Confidence,
    decimal AtrPercent,
    IReadOnlyList<string> Evidence,
    OracleRegime? CandidateRegime = null);

public sealed record OracleSignalAnalysis(
    OracleDirection Direction,
    decimal BullishEvidence,
    decimal BearishEvidence,
    decimal Agreement,
    decimal Strength,
    decimal Confidence,
    bool IsConflicting,
    IReadOnlyList<string> Evidence);

public sealed record OracleRiskAssessment(
    bool IsAllowed,
    Quantity Quantity,
    Price? StopPrice,
    Price? TargetPrice,
    decimal? RiskReward,
    decimal? EstimatedRisk,
    decimal? RiskBudget,
    IReadOnlyList<OracleRejectionReason> RejectionReasons);

public sealed record OracleDecisionRecord(
    string EvaluationId,
    UnixNanos Timestamp,
    MarketKey MarketKey,
    OracleRegime Regime,
    decimal RegimeConfidence,
    OracleDirection Direction,
    decimal BullishEvidence,
    decimal BearishEvidence,
    decimal SignalAgreement,
    decimal SignalStrength,
    decimal SignalConfidence,
    bool IsSignalConflicting,
    OracleRegime? CandidateRegime,
    decimal AtrPercent,
    OracleAction Action,
    IReadOnlyList<OracleRejectionReason> RejectionReasons,
    IReadOnlyList<string> Evidence,
    string Rationale,
    decimal? Quantity = null,
    decimal? StopPrice = null,
    decimal? TargetPrice = null,
    decimal? RiskReward = null,
    decimal? EstimatedRisk = null,
    decimal? RiskBudget = null);

public sealed record OracleClosedTrade(
    PositionId PositionId,
    OracleRegime EntryRegime,
    decimal RealizedPnl,
    TimeSpan? Duration);

public sealed record OraclePerformanceSummary(
    int Trades,
    int Winners,
    int Losers,
    decimal WinRatePercent,
    decimal RealizedPnl,
    decimal? ProfitFactor,
    TimeSpan AverageHoldingPeriod);

public static class OracleAnalytics
{
    public static OraclePerformanceSummary Summarize(IReadOnlyList<OracleClosedTrade> trades)
    {
        ArgumentNullException.ThrowIfNull(trades);
        if (trades.Count == 0)
        {
            return new OraclePerformanceSummary(0, 0, 0, 0m, 0m, null, TimeSpan.Zero);
        }

        decimal wins = trades.Where(t => t.RealizedPnl > 0m).Sum(t => t.RealizedPnl);
        decimal losses = trades.Where(t => t.RealizedPnl < 0m).Sum(t => Math.Abs(t.RealizedPnl));
        long[] durations = trades.Where(t => t.Duration.HasValue).Select(t => t.Duration!.Value.Ticks).ToArray();
        TimeSpan averageDuration = TimeSpan.FromTicks(durations.Length == 0 ? 0 : durations.Sum() / durations.Length);

        return new OraclePerformanceSummary(
            trades.Count,
            trades.Count(t => t.RealizedPnl > 0m),
            trades.Count(t => t.RealizedPnl < 0m),
            (decimal)trades.Count(t => t.RealizedPnl > 0m) / trades.Count * 100m,
            trades.Sum(t => t.RealizedPnl),
            losses == 0m ? null : wins / losses,
            averageDuration);
    }

    public static IReadOnlyDictionary<OracleRegime, OraclePerformanceSummary> ByRegime(IReadOnlyList<OracleClosedTrade> trades)
    {
        ArgumentNullException.ThrowIfNull(trades);
        return trades
            .GroupBy(t => t.EntryRegime)
            .OrderBy(g => g.Key)
            .ToDictionary(g => g.Key, g => Summarize(g.ToList()));
    }
}
