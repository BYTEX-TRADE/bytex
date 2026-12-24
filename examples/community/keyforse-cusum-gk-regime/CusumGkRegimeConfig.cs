using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Trading;

namespace Keyforse.CusumGkRegime;

/// <summary>
/// Configuration for <see cref="CusumGkRegimeStrategy"/>.
/// </summary>
public sealed record CusumGkRegimeConfig : StrategyConfig
{
    /// <summary>Instrument traded by the strategy.</summary>
    public required MarketKey MarketKey { get; init; }

    /// <summary>Bar series subscribed by the strategy.</summary>
    public required CandleSeries CandleSeries { get; init; }

    /// <summary>Short rolling window (bars) for Garman-Klass OHLC volatility.</summary>
    public int ShortVolPeriod { get; init; } = 20;

    /// <summary>Long rolling window (bars) for Garman-Klass OHLC volatility baseline.</summary>
    public int LongVolPeriod { get; init; } = 90;

    /// <summary>Page CUSUM allowance parameter k (in standardized sigma units).</summary>
    public double CusumDriftK { get; init; } = 0.35;

    /// <summary>Upward CUSUM decision threshold h required to trigger a long structural-break entry.</summary>
    public double EntryThresholdH { get; init; } = 3.2;

    /// <summary>Downward CUSUM decision threshold h required to trigger a structural-break exit.</summary>
    public double ExitThresholdH { get; init; } = 2.4;

    /// <summary>Maximum allowed opposite (negative) CUSUM value at long entry.</summary>
    public double MaxOppositeCusum { get; init; } = 0.75;

    /// <summary>Minimum Garman-Klass volatility ratio (short / long) at entry.</summary>
    public double MinVolRatio { get; init; } = 0.75;

    /// <summary>Maximum Garman-Klass volatility ratio (short / long) at entry to avoid chaotic spikes.</summary>
    public double MaxVolRatio { get; init; } = 2.25;

    /// <summary>Volatility ratio threshold defining a prior compressed regime.</summary>
    public double CompressionThreshold { get; init; } = 1.05;

    /// <summary>Lookback bars to check whether a compressed regime occurred before breakout (0 disables gate).</summary>
    public int CompressionLookback { get; init; } = 45;

    /// <summary>Minimum bar close location value (Close - Low) / (High - Low) in [0, 1] confirming buy pressure.</summary>
    public double MinCloseLocation { get; init; } = 0.55;

    /// <summary>Fraction of mark-to-market account equity risked per trade.</summary>
    public decimal RiskFraction { get; init; } = 0.01m;

    /// <summary>Initial stop-loss distance in multiples of close * long GK volatility.</summary>
    public decimal StopGkMult { get; init; } = 5.0m;

    /// <summary>Trailing stop distance in multiples of close * long GK volatility once breakeven is reached.</summary>
    public decimal TrailGkMult { get; init; } = 4.0m;

    /// <summary>Profit target in R-multiples of initial stop risk (0 disables fixed take-profit).</summary>
    public decimal TakeProfitR { get; init; } = 3.0m;

    /// <summary>R-multiple threshold after which stop moves to at least breakeven and trailing activates.</summary>
    public decimal BreakevenR { get; init; } = 1.25m;

    /// <summary>Minimum order quantity in base asset units.</summary>
    public decimal MinOrderQty { get; init; } = 0.05m;

    /// <summary>Maximum order quantity in base asset units.</summary>
    public decimal MaxOrderQty { get; init; } = 1.0m;

    /// <summary>Maximum number of bars to hold an open position before forcing a time-stop exit.</summary>
    public int MaxHoldBars { get; init; } = 360;

    /// <summary>Minimum number of bars to wait after any close before opening a new position.</summary>
    public int CooldownBars { get; init; } = 30;

    /// <summary>Intraday mark-to-market loss fraction that halts new entries until the next UTC day.</summary>
    public decimal MaxDailyLossFraction { get; init; } = 0.02m;

    /// <summary>
    /// Validates all parameters and returns a list of error messages (empty when valid).
    /// </summary>
    public IReadOnlyList<string> Validate()
    {
        List<string> errors = [];

        if (ShortVolPeriod < 2)
        {
            errors.Add("ShortVolPeriod must be >= 2.");
        }

        if (LongVolPeriod <= ShortVolPeriod)
        {
            errors.Add("LongVolPeriod must be strictly greater than ShortVolPeriod.");
        }

        if (!double.IsFinite(CusumDriftK) || CusumDriftK < 0.0)
        {
            errors.Add("CusumDriftK must be finite and >= 0.");
        }

        if (!double.IsFinite(EntryThresholdH) || EntryThresholdH <= 0.0)
        {
            errors.Add("EntryThresholdH must be finite and > 0.");
        }

        if (!double.IsFinite(ExitThresholdH) || ExitThresholdH <= 0.0)
        {
            errors.Add("ExitThresholdH must be finite and > 0.");
        }

        if (!double.IsFinite(MaxOppositeCusum) || MaxOppositeCusum < 0.0)
        {
            errors.Add("MaxOppositeCusum must be finite and >= 0.");
        }

        if (!double.IsFinite(MinVolRatio) || MinVolRatio <= 0.0)
        {
            errors.Add("MinVolRatio must be finite and > 0.");
        }

        if (!double.IsFinite(MaxVolRatio) || MaxVolRatio <= MinVolRatio)
        {
            errors.Add("MaxVolRatio must be finite and > MinVolRatio.");
        }

        if (!double.IsFinite(CompressionThreshold) || CompressionThreshold <= 0.0)
        {
            errors.Add("CompressionThreshold must be finite and > 0.");
        }

        if (CompressionLookback < 0)
        {
            errors.Add("CompressionLookback must be >= 0.");
        }

        if (!double.IsFinite(MinCloseLocation) || MinCloseLocation < 0.0 || MinCloseLocation > 1.0)
        {
            errors.Add("MinCloseLocation must be in [0, 1].");
        }

        if (RiskFraction <= 0m || RiskFraction > 0.25m)
        {
            errors.Add("RiskFraction must be in (0, 0.25].");
        }

        if (StopGkMult <= 0m)
        {
            errors.Add("StopGkMult must be > 0.");
        }

        if (TrailGkMult <= 0m)
        {
            errors.Add("TrailGkMult must be > 0.");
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
