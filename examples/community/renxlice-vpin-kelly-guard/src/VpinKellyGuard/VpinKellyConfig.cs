using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Trading;

namespace Renxlice.VpinKellyGuard;

/// <summary>
/// Configuration for <see cref="VpinKellyGuardStrategy"/>, including explicit ablation switches
/// so every protective mechanism can be measured independently with the exact same compiled binary.
/// </summary>
public sealed record VpinKellyConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    // --- Signal & Trend Structure ---
    public int MeanPeriod { get; init; } = 32;

    public int AtrPeriod { get; init; } = 14;

    public int TrendEmaPeriod { get; init; } = 192;

    /// <summary>Standard deviations below rolling mean required to quote a passive mean-reversion bid.</summary>
    public decimal EntryZScore { get; init; } = 2.0m;

    /// <summary>Target exit in standard deviations relative to rolling mean (0 = exact mean reversion).</summary>
    public decimal ExitZScore { get; init; } = 0.0m;

    /// <summary>Allow pullback bids slightly below the macro trend EMA by this fractional tolerance (e.g. 0.03 = 3%).</summary>
    public decimal TrendTolerancePercent { get; init; } = 0.03m;

    // --- Passive Limit Execution ---
    /// <summary>If true, enter via passive resting Limit Buy and exit via resting Limit TP + protective StopMarket SL.</summary>
    public bool UsePassiveLimitExecution { get; init; } = true;

    /// <summary>ATR multiple below bar close where the passive Limit Buy rests to capture spread and avoid adverse bar-midpoint fills.</summary>
    public decimal PassiveBidAtrOffset { get; init; } = 0.25m;

    /// <summary>Maximum bars a resting passive Limit Buy may remain unfilled before cancellation.</summary>
    public int EntryOrderTtlBars { get; init; } = 4;

    /// <summary>Minimum ATR multiple for take-profit distance so reward-to-risk stays favorable after fees.</summary>
    public decimal TakeProfitAtrMultiple { get; init; } = 2.6m;

    // --- VPIN Volume-Clock Toxic-Flow Guard (Calibrated on 2024 In-Sample Quantiles) ---
    /// <summary>Base-asset volume per volume-clock bucket (locked from 2024 In-Sample median daily volume 29,716.60 / 24 = 1,238 BTC).</summary>
    public decimal VpinBucketVolume { get; init; } = 1_238m;

    public int VpinWindowBuckets { get; init; } = 40;

    public int VpinRecentBuckets { get; init; } = 5;

    public decimal VpinBvcSteepness { get; init; } = 4.0m;

    /// <summary>Block new bids AND cancel resting bids when VPIN reaches this threshold (2024 In-Sample P75 = 0.37).</summary>
    public decimal VpinEntryCeiling { get; init; } = 0.37m;

    /// <summary>Trigger immediate emergency flatten when VPIN reaches this panic level against an open position (2024 In-Sample P95 = 0.46).</summary>
    public decimal VpinPanicThreshold { get; init; } = 0.46m;

    /// <summary>Minimum adverse short-horizon signed order-flow magnitude required alongside panic VPIN to flatten.</summary>
    public decimal VpinAdverseFlowMin { get; init; } = 0.20m;

    // --- Microstructure Cost-to-Edge Gate ---
    /// <summary>Expected round-trip friction in basis points (e.g. 20 bps Binance spot fees + 2 bps slippage = 22 bps).</summary>
    public decimal RoundTripCostBps { get; init; } = 22m;

    /// <summary>Minimum ratio of expected reversion excursion (bps) to round-trip cost (bps).</summary>
    public decimal MinEdgeToCostRatio { get; init; } = 3.0m;

    // --- Exits & Risk Management ---
    public decimal StopAtrMultiple { get; init; } = 2.0m;

    public int MaxHoldingBars { get; init; } = 64;

    // --- Drawdown-Constrained Fractional Kelly Sizer ---
    public int KellyWindowTrades { get; init; } = 30;

    public decimal KellyFraction { get; init; } = 0.25m;

    public decimal MinRiskFraction { get; init; } = 0.0025m;

    public decimal MaxRiskFraction { get; init; } = 0.0150m;

    public decimal FixedRiskFraction { get; init; } = 0.0100m;

    public decimal PriorWinRate { get; init; } = 0.50m;

    public decimal PriorPayoffRatio { get; init; } = 1.25m;

    public decimal PriorWeight { get; init; } = 10m;

    public decimal MaxNotionalFraction { get; init; } = 0.45m;

    public decimal DrawdownThrottleCap { get; init; } = 0.08m;

    public decimal DrawdownMinScale { get; init; } = 0.25m;

    public decimal HardMaxDrawdown { get; init; } = 0.15m;

    public int MaxConsecutiveLosses { get; init; } = 3;

    public int CooldownBars { get; init; } = 16;

    // --- Explicit Ablation Switches (default = full system ON) ---
    public bool EnableVpinGate { get; init; } = true;

    public bool EnableVpinEmergencyExit { get; init; } = true;

    public bool EnableCostEdgeGate { get; init; } = true;

    public bool EnableKellySizing { get; init; } = true;

    public bool EnableDrawdownGovernor { get; init; } = true;

    public void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(MeanPeriod, 5);
        ArgumentOutOfRangeException.ThrowIfLessThan(AtrPeriod, 2);
        ArgumentOutOfRangeException.ThrowIfLessThan(TrendEmaPeriod, MeanPeriod);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(EntryZScore, 0m);
        ArgumentOutOfRangeException.ThrowIfNegative(PassiveBidAtrOffset);
        ArgumentOutOfRangeException.ThrowIfLessThan(EntryOrderTtlBars, 1);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(TakeProfitAtrMultiple, 0m);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(VpinBucketVolume, 0m);
        ArgumentOutOfRangeException.ThrowIfLessThan(VpinWindowBuckets, 2);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(VpinEntryCeiling, 0m);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(VpinEntryCeiling, 1m);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(VpinPanicThreshold, 0m);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(VpinPanicThreshold, 1m);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(StopAtrMultiple, 0m);
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxHoldingBars, 1);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(MaxNotionalFraction, 0m);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(MaxNotionalFraction, 1m);
    }
}
