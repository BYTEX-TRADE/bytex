using System.Globalization;

namespace Bytex.Examples.Oracle;

public sealed class OracleRegimeDetector
{
    private readonly OracleRegimeThresholds _thresholds;
    private OracleRegime? _confirmed;
    private OracleRegime? _candidate;
    private int _candidateBars;

    public OracleRegimeDetector(OracleRegimeThresholds thresholds)
    {
        ArgumentNullException.ThrowIfNull(thresholds);
        thresholds.Validate();
        _thresholds = thresholds;
    }

    public OracleRegimeAnalysis Update(OracleMarketFeatures features)
    {
        OracleRegimeAnalysis next = Classify(features, _thresholds);
        if (next.Regime == OracleRegime.Uncertain)
        {
            _candidate = null;
            _candidateBars = 0;
            return next with { CandidateRegime = null };
        }

        if (_confirmed is null || _confirmed == next.Regime)
        {
            _confirmed = next.Regime;
            _candidate = null;
            _candidateBars = 0;
            return next with { CandidateRegime = null };
        }

        if (_candidate == next.Regime)
        {
            _candidateBars++;
        }
        else
        {
            _candidate = next.Regime;
            _candidateBars = 1;
        }

        if (_candidateBars >= _thresholds.RegimeConfirmationBars)
        {
            _confirmed = next.Regime;
            _candidate = null;
            _candidateBars = 0;
            return next with { CandidateRegime = null };
        }

        return next with
        {
            Regime = _confirmed.Value,
            Confidence = Math.Min(next.Confidence, 49m),
            CandidateRegime = next.Regime,
            Evidence = [.. next.Evidence, $"Transition pending confirmation ({_candidateBars}/{_thresholds.RegimeConfirmationBars} bars)."],
        };
    }

    public void Reset()
    {
        _confirmed = null;
        _candidate = null;
        _candidateBars = 0;
    }

    public static OracleRegimeAnalysis Classify(OracleMarketFeatures features, OracleRegimeThresholds thresholds)
    {
        ArgumentNullException.ThrowIfNull(features);
        ArgumentNullException.ThrowIfNull(thresholds);
        thresholds.Validate();

        if (!features.HasSufficientData || !features.HasValidPrices)
        {
            return new OracleRegimeAnalysis(
                OracleRegime.Uncertain, 0m, features.AtrPercent,
                ["Insufficient or invalid feature history; classification is withheld."]);
        }

        if (features.IsStale)
        {
            return new OracleRegimeAnalysis(
                OracleRegime.Uncertain, 0m, features.AtrPercent,
                ["Market data is stale; classification is withheld."]);
        }

        decimal atrPercent = features.AtrPercent;
        decimal separation = features.EmaSeparationPercent;
        if (atrPercent >= thresholds.HighVolatilityAtrPercent)
        {
            return new OracleRegimeAnalysis(
                OracleRegime.HighVolatility,
                Clamp(65m + (atrPercent - thresholds.HighVolatilityAtrPercent) * 5m),
                atrPercent,
                [$"ATR is {F(atrPercent)}% of price, at or above the {F(thresholds.HighVolatilityAtrPercent)}% high-volatility threshold."]);
        }

        if (features.Adx >= thresholds.TrendAdx && separation >= thresholds.MinimumTrendSeparationPercent)
        {
            OracleRegime regime = features.EmaFast > features.EmaSlow
                ? OracleRegime.StrongUptrend
                : OracleRegime.StrongDowntrend;
            decimal confidence = Clamp(60m + (features.Adx - thresholds.TrendAdx) * 1.5m +
                (separation - thresholds.MinimumTrendSeparationPercent) * 10m);
            return new OracleRegimeAnalysis(
                regime, confidence, atrPercent,
                [$"ADX {F(features.Adx)} meets the {F(thresholds.TrendAdx)} trend threshold.",
                 $"EMA separation is {F(separation)}% of price and points {(regime == OracleRegime.StrongUptrend ? "up" : "down")}."]);
        }

        if (atrPercent <= thresholds.LowVolatilityAtrPercent)
        {
            return new OracleRegimeAnalysis(
                OracleRegime.LowVolatility,
                Clamp(65m + (thresholds.LowVolatilityAtrPercent - atrPercent) * 20m),
                atrPercent,
                [$"ATR is {F(atrPercent)}% of price, at or below the {F(thresholds.LowVolatilityAtrPercent)}% low-volatility threshold."]);
        }

        if (features.Adx <= thresholds.RangeAdx &&
            features.BollingerWidthPercent <= thresholds.MaximumRangeBollingerWidthPercent)
        {
            return new OracleRegimeAnalysis(
                OracleRegime.Ranging,
                Clamp(60m + (thresholds.RangeAdx - features.Adx) +
                    (thresholds.MaximumRangeBollingerWidthPercent - features.BollingerWidthPercent) * 2m),
                atrPercent,
                [$"ADX {F(features.Adx)} is below the {F(thresholds.RangeAdx)} range ceiling.",
                 $"Bollinger width is {F(features.BollingerWidthPercent)}%, within the {F(thresholds.MaximumRangeBollingerWidthPercent)}% range threshold."]);
        }

        return new OracleRegimeAnalysis(
            OracleRegime.Uncertain, 25m, atrPercent,
            ["Trend, range, and volatility features do not agree strongly enough for a regime classification."]);
    }

    private static decimal Clamp(decimal value) => Math.Clamp(value, 0m, 100m);

    private static string F(decimal value) => value.ToString("0.##", CultureInfo.InvariantCulture);
}

public static class OracleSignalAnalyzer
{
    public static OracleSignalAnalysis Evaluate(
        OracleMarketFeatures features,
        OracleRegimeAnalysis regime,
        OracleSignalWeights weights)
    {
        ArgumentNullException.ThrowIfNull(features);
        ArgumentNullException.ThrowIfNull(regime);
        ArgumentNullException.ThrowIfNull(weights);
        weights.Validate();

        decimal bullish = 0m;
        decimal bearish = 0m;
        decimal activeWeight = 0m;
        List<string> evidence = [];

        bool trendRegime = regime.Regime is OracleRegime.StrongUptrend or OracleRegime.StrongDowntrend;
        if (trendRegime && weights.Trend > 0m)
        {
            activeWeight += weights.Trend;
            if (features.EmaFast > features.EmaSlow)
            {
                bullish += weights.Trend;
                evidence.Add("Fast EMA is above slow EMA.");
            }
            else if (features.EmaFast < features.EmaSlow)
            {
                bearish += weights.Trend;
                evidence.Add("Fast EMA is below slow EMA.");
            }
        }

        if (weights.Momentum > 0m)
        {
            bool bullishMomentum = trendRegime
                ? features.Rsi > 50m
                : regime.Regime == OracleRegime.Ranging && features.Rsi <= 35m;
            bool bearishMomentum = trendRegime
                ? features.Rsi < 50m
                : regime.Regime == OracleRegime.Ranging && features.Rsi >= 65m;
            if (bullishMomentum || bearishMomentum)
            {
                activeWeight += weights.Momentum;
                if (bullishMomentum)
                {
                    bullish += weights.Momentum;
                    evidence.Add(trendRegime ? "RSI momentum is above its neutral level." : "RSI is oversold in a range.");
                }
                else
                {
                    bearish += weights.Momentum;
                    evidence.Add(trendRegime ? "RSI momentum is below its neutral level." : "RSI is overbought in a range.");
                }
            }
        }

        if (regime.Regime == OracleRegime.Ranging && weights.RangePosition > 0m)
        {
            activeWeight += weights.RangePosition;
            if (features.Close <= features.BollingerLower)
            {
                bullish += weights.RangePosition;
                evidence.Add("Close is at or below the lower Bollinger band.");
            }
            else if (features.Close >= features.BollingerUpper)
            {
                bearish += weights.RangePosition;
                evidence.Add("Close is at or above the upper Bollinger band.");
            }
        }

        decimal totalEvidence = bullish + bearish;
        decimal strength = activeWeight == 0m ? 0m : Math.Abs(bullish - bearish) / activeWeight * 100m;
        decimal agreement = totalEvidence == 0m ? 0m : Math.Max(bullish, bearish) / totalEvidence * 100m;
        bool conflicting = bullish > 0m && bearish > 0m;
        OracleDirection direction = bullish > bearish
            ? OracleDirection.Bullish
            : bearish > bullish ? OracleDirection.Bearish : OracleDirection.Neutral;
        decimal confidence = Math.Clamp(strength * 0.6m + regime.Confidence * 0.4m, 0m, 100m);
        if (conflicting)
        {
            evidence.Add("Bullish and bearish evidence conflict.");
        }

        return new OracleSignalAnalysis(direction, bullish, bearish, agreement, strength, confidence, conflicting, evidence);
    }
}

public sealed record OracleOpportunityPolicy
{
    public decimal MinimumConfidence { get; init; } = 55m;

    public decimal MinimumAgreement { get; init; } = 60m;

    public void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfNegative(MinimumConfidence);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(MinimumConfidence, 100m);
        ArgumentOutOfRangeException.ThrowIfNegative(MinimumAgreement);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(MinimumAgreement, 100m);
    }
}

public static class OracleOpportunityEvaluator
{
    public static IReadOnlyList<OracleRejectionReason> Evaluate(
        OracleMarketFeatures features,
        OracleRegimeAnalysis regime,
        OracleSignalAnalysis signals,
        OracleOpportunityPolicy policy,
        decimal? riskReward,
        decimal minimumRiskReward,
        bool accountAvailable,
        bool cooldownActive,
        bool exposureAvailable,
        bool positionCapacityAvailable,
        bool orderCapacityAvailable,
        bool hasConflictingPositionOrOrder = false)
    {
        ArgumentNullException.ThrowIfNull(features);
        ArgumentNullException.ThrowIfNull(regime);
        ArgumentNullException.ThrowIfNull(signals);
        ArgumentNullException.ThrowIfNull(policy);
        policy.Validate();
        ArgumentOutOfRangeException.ThrowIfNegative(minimumRiskReward);

        List<OracleRejectionReason> reasons = [];
        if (!features.HasSufficientData)
        {
            reasons.Add(OracleRejectionReason.InsufficientData);
        }
        else if (!features.HasValidPrices)
        {
            reasons.Add(OracleRejectionReason.InvalidPrice);
        }

        if (features.IsStale)
        {
            reasons.Add(OracleRejectionReason.StaleMarketData);
        }

        if (regime.Regime == OracleRegime.Uncertain)
        {
            reasons.Add(OracleRejectionReason.UncertainRegime);
        }
        else if (regime.Regime == OracleRegime.HighVolatility)
        {
            reasons.Add(OracleRejectionReason.HighVolatility);
        }
        else if (regime.Regime == OracleRegime.LowVolatility)
        {
            reasons.Add(OracleRejectionReason.LowVolatility);
        }

        if (signals.IsConflicting || (signals.Direction != OracleDirection.Neutral && signals.Agreement < policy.MinimumAgreement))
        {
            reasons.Add(OracleRejectionReason.ConflictingSignals);
        }

        if (signals.Direction == OracleDirection.Neutral)
        {
            reasons.Add(OracleRejectionReason.NoDirectionalSignal);
        }

        if (signals.Confidence < policy.MinimumConfidence)
        {
            reasons.Add(OracleRejectionReason.LowConfidence);
        }

        if (riskReward is { } assessedRiskReward && assessedRiskReward < minimumRiskReward)
        {
            reasons.Add(OracleRejectionReason.PoorRiskReward);
        }

        if (!accountAvailable)
        {
            reasons.Add(OracleRejectionReason.AccountUnavailable);
        }

        if (cooldownActive)
        {
            reasons.Add(OracleRejectionReason.Cooldown);
        }

        if (!exposureAvailable)
        {
            reasons.Add(OracleRejectionReason.ExposureLimit);
        }

        if (!positionCapacityAvailable)
        {
            reasons.Add(OracleRejectionReason.PositionLimit);
        }

        if (!orderCapacityAvailable)
        {
            reasons.Add(OracleRejectionReason.OpenOrderLimit);
        }

        if (hasConflictingPositionOrOrder)
        {
            reasons.Add(OracleRejectionReason.ExistingOrder);
        }

        return reasons;
    }
}
