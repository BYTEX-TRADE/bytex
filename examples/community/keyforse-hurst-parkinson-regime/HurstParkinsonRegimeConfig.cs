using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Trading;

namespace Keyforse.HurstParkinsonRegime;

/// <summary>
/// Configuration for <see cref="HurstParkinsonRegimeStrategy"/>.
/// </summary>
public sealed record HurstParkinsonRegimeConfig : StrategyConfig
{
    /// <summary>Instrument traded by the strategy.</summary>
    public required MarketKey MarketKey { get; init; }

    /// <summary>Bar series subscribed by the strategy.</summary>
    public required CandleSeries CandleSeries { get; init; }

    /// <summary>Rolling window (bars) for Lo-MacKinlay Variance-Ratio and rolling mean estimation.</summary>
    public int VarianceWindow { get; init; } = 96;

    /// <summary>Multi-period lag q used for Variance Ratio VR(q) = Var(r_q) / (q * Var(r_1)).</summary>
    public int VarianceLagQ { get; init; } = 8;

    /// <summary>Rolling window (bars) for Parkinson High-Low range volatility.</summary>
    public int ParkinsonPeriod { get; init; } = 48;

    /// <summary>Variance-Ratio threshold at or above which the market is classified as persistent (Trending).</summary>
    public double TrendVrThreshold { get; init; } = 1.18;

    /// <summary>Variance-Ratio threshold at or below which the market is classified as anti-persistent (MeanReverting).</summary>
    public double RevertVrThreshold { get; init; } = 0.82;

    /// <summary>Minimum q-bar log-return in multiples of Parkinson sigma * sqrt(q) for Trending long entry.</summary>
    public double TrendMomentumMult { get; init; } = 1.6;

    /// <summary>Minimum downward stretch below rolling mean in multiples of Parkinson sigma * sqrt(q) for MeanReverting long entry.</summary>
    public double RevertStretchMult { get; init; } = 1.8;

    /// <summary>Minimum bar close location value (Close - Low) / (High - Low) in [0, 1] for entry confirmation.</summary>
    public double MinCloseLocation { get; init; } = 0.50;

    /// <summary>Fraction of mark-to-market account equity risked per trade.</summary>
    public decimal RiskFraction { get; init; } = 0.01m;

    /// <summary>Initial stop-loss distance in multiples of close * Parkinson sigma.</summary>
    public decimal StopParkinsonMult { get; init; } = 6.5m;

    /// <summary>Trailing stop distance in multiples of close * Parkinson sigma (used in Trending mode after breakeven).</summary>
    public decimal TrailParkinsonMult { get; init; } = 5.0m;

    /// <summary>Fixed take-profit target in R-multiples of initial stop risk (0 disables fixed take-profit).</summary>
    public decimal TakeProfitR { get; init; } = 3.0m;

    /// <summary>R-multiple threshold after which stop moves to breakeven and trailing activates.</summary>
    public decimal BreakevenR { get; init; } = 1.25m;

    /// <summary>Minimum order quantity in base asset units.</summary>
    public decimal MinOrderQty { get; init; } = 0.05m;

    /// <summary>Maximum order quantity in base asset units.</summary>
    public decimal MaxOrderQty { get; init; } = 0.5m;

    /// <summary>Maximum number of bars to hold an open position before forcing a time-stop exit.</summary>
    public int MaxHoldBars { get; init; } = 360;

    /// <summary>Minimum number of bars to wait after any close before opening a new position.</summary>
    public int CooldownBars { get; init; } = 45;

    /// <summary>Intraday mark-to-market loss fraction that halts new entries until the next UTC day.</summary>
    public decimal MaxDailyLossFraction { get; init; } = 0.03m;

    /// <summary>
    /// Validates all parameters and returns a list of error messages (empty when valid).
    /// </summary>
    public IReadOnlyList<string> Validate()
    {
        List<string> errors = [];

        if (VarianceLagQ < 2)
        {
            errors.Add("VarianceLagQ must be >= 2.");
        }

        if (VarianceWindow < VarianceLagQ * 4)
        {
            errors.Add("VarianceWindow must be >= 4 * VarianceLagQ for stable variance-ratio estimation.");
        }

        if (ParkinsonPeriod < 2)
        {
            errors.Add("ParkinsonPeriod must be >= 2.");
        }

        if (!double.IsFinite(RevertVrThreshold) || RevertVrThreshold <= 0.0 || RevertVrThreshold >= 1.0)
        {
            errors.Add("RevertVrThreshold must be finite and in (0, 1).");
        }

        if (!double.IsFinite(TrendVrThreshold) || TrendVrThreshold <= 1.0)
        {
            errors.Add("TrendVrThreshold must be finite and > 1.0.");
        }

        if (double.IsFinite(RevertVrThreshold) && double.IsFinite(TrendVrThreshold) && TrendVrThreshold <= RevertVrThreshold)
        {
            errors.Add("TrendVrThreshold must be strictly greater than RevertVrThreshold.");
        }

        if (!double.IsFinite(TrendMomentumMult) || TrendMomentumMult <= 0.0)
        {
            errors.Add("TrendMomentumMult must be finite and > 0.");
        }

        if (!double.IsFinite(RevertStretchMult) || RevertStretchMult <= 0.0)
        {
            errors.Add("RevertStretchMult must be finite and > 0.");
        }

        if (!double.IsFinite(MinCloseLocation) || MinCloseLocation < 0.0 || MinCloseLocation > 1.0)
        {
            errors.Add("MinCloseLocation must be in [0, 1].");
        }

        if (RiskFraction <= 0m || RiskFraction > 0.25m)
        {
            errors.Add("RiskFraction must be in (0, 0.25].");
        }

        if (StopParkinsonMult <= 0m)
        {
            errors.Add("StopParkinsonMult must be > 0.");
        }

        if (TrailParkinsonMult <= 0m)
        {
            errors.Add("TrailParkinsonMult must be > 0.");
        }

        if (TakeProfitR < 0m)
        {
            errors.Add("TakeProfitR must be >= 0.");
        }

        if (BreakevenR < 0m)
        {
            errors.Add("BreakevenR must be >= 0.");
        }

        if (MinOrderQty <= 0m)
        {
            errors.Add("MinOrderQty must be > 0.");
        }

        if (MaxOrderQty < MinOrderQty)
        {
            errors.Add("MaxOrderQty must be >= MinOrderQty.");
        }

        if (MaxHoldBars < 1)
        {
            errors.Add("MaxHoldBars must be >= 1.");
        }

        if (CooldownBars < 0)
        {
            errors.Add("CooldownBars must be >= 0.");
        }

        if (MaxDailyLossFraction <= 0m || MaxDailyLossFraction > 0.5m)
        {
            errors.Add("MaxDailyLossFraction must be in (0, 0.5].");
        }

        return errors;
    }
}
