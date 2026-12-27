using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Trading;

namespace Ngrey9.KeltnerEfficiencyBreakout;

/// <summary>
/// Typed configuration for <see cref="KeltnerEfficiencyBreakoutStrategy"/>.
/// All monetary, volatility, and sizing thresholds use exact <see cref="decimal"/> arithmetic.
/// </summary>
public sealed record KeltnerEfficiencyConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    public int KeltnerPeriod { get; init; } = 20;

    public decimal KeltnerBandMultiple { get; init; } = 1.6m;

    public int AtrPeriod { get; init; } = 14;

    public int TrendEmaPeriod { get; init; } = 50;

    public int EfficiencyPeriod { get; init; } = 12;

    public decimal MinEfficiencyRatio { get; init; } = 0.32m;

    public decimal RiskPercentPerTrade { get; init; } = 1.25m;

    public decimal MaxAllocationPercent { get; init; } = 25m;

    public decimal InitialStopAtrMultiple { get; init; } = 2.2m;

    public decimal TrailAtrMultiple { get; init; } = 1.8m;

    public decimal TakeProfitAtrMultiple { get; init; } = 4.2m;

    public int MinHoldBars { get; init; } = 3;

    public int LossCooldownBars { get; init; } = 8;

    public decimal DailyLossLimitPercent { get; init; } = 3.0m;

    public IReadOnlyList<string> Validate()
    {
        List<string> errors = [];
        if (KeltnerPeriod < 2)
        {
            errors.Add("KeltnerPeriod must be at least 2.");
        }

        if (KeltnerBandMultiple <= 0m)
        {
            errors.Add("KeltnerBandMultiple must be strictly positive.");
        }

        if (AtrPeriod < 2)
        {
            errors.Add("AtrPeriod must be at least 2.");
        }

        if (TrendEmaPeriod < 2)
        {
            errors.Add("TrendEmaPeriod must be at least 2.");
        }

        if (EfficiencyPeriod < 2)
        {
            errors.Add("EfficiencyPeriod must be at least 2.");
        }

        if (MinEfficiencyRatio <= 0m || MinEfficiencyRatio >= 1m)
        {
            errors.Add("MinEfficiencyRatio must be strictly between 0 and 1.");
        }

        if (RiskPercentPerTrade <= 0m || RiskPercentPerTrade > 100m)
        {
            errors.Add("RiskPercentPerTrade must be in (0, 100].");
        }

        if (MaxAllocationPercent <= 0m || MaxAllocationPercent > 100m)
        {
            errors.Add("MaxAllocationPercent must be in (0, 100].");
        }

        if (InitialStopAtrMultiple <= 0m || TrailAtrMultiple <= 0m || TakeProfitAtrMultiple <= 0m)
        {
            errors.Add("ATR stop, trail, and take-profit multiples must be strictly positive.");
        }

        if (MinHoldBars < 0 || LossCooldownBars < 0)
        {
            errors.Add("MinHoldBars and LossCooldownBars must be non-negative.");
        }

        if (DailyLossLimitPercent <= 0m || DailyLossLimitPercent > 100m)
        {
            errors.Add("DailyLossLimitPercent must be in (0, 100].");
        }

        return errors;
    }
}
