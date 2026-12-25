using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Trading;

namespace Newgodev.Strategies.CrossVenueFundingArb;

/// <summary>
/// Cross-exchange perpetual pair specification linking Venue A (e.g., BINANCE USD-M)
/// and Venue B (e.g., OKX Perpetual Swap) for the same underlying base asset.
/// </summary>
public sealed record CrossVenuePairConfig
{
    public required string Name { get; init; }

    public required MarketKey VenueAMarketKey { get; init; }

    public required CandleSeries VenueACandleSeries { get; init; }

    public required MarketKey VenueBMarketKey { get; init; }

    public required CandleSeries VenueBCandleSeries { get; init; }
}

/// <summary>
/// Configuration for the pure-decimal Dual-Venue Perpetual Funding-Spread &amp; Basis-Convergence Arbitrage Strategy.
/// </summary>
public sealed record CrossVenueFundingArbConfig : StrategyConfig
{
    public required Venue VenueA { get; init; }

    public required Venue VenueB { get; init; }

    public required IReadOnlyList<CrossVenuePairConfig> Pairs { get; init; }

    public string SettlementCurrency { get; init; } = "USDT";

    /// <summary>Fast EWMA period (in 8-hour funding buckets) for spread decay and inversion detection.</summary>
    public int FastSpreadEmaPeriod { get; init; } = 12;

    /// <summary>Slow EWMA period (in 8-hour funding buckets) requiring structural cross-venue spread persistence.</summary>
    public int SlowSpreadEmaPeriod { get; init; } = 27;

    /// <summary>Minimum synchronized 8-hour funding buckets required before a pair may open.</summary>
    public int MinFundingBuckets { get; init; } = 12;

    /// <summary>Rolling 4h bar window for cross-venue basis diagnostics.</summary>
    public int BasisWindowBars { get; init; } = 90;

    /// <summary>Minimum |fastSpreadEma| per 8h to consider entering a funding-spread arbitrage.</summary>
    public decimal EntryMinFastSpread8h { get; init; } = 0.00016m;

    /// <summary>Minimum |slowSpreadEma| per 8h (must agree in sign with fast EMA) to filter single-print spikes.</summary>
    public decimal EntryMinSlowSpread8h { get; init; } = 0.00011m;

    /// <summary>Expected holding horizon in days used to amortize entry+exit round-trip commissions.</summary>
    public decimal ExpectedHoldDays { get; init; } = 14m;

    /// <summary>Round-trip 4-leg fee rate used in the expected net edge hurdle (0.0020 = 4 x 5bps non-VIP taker; 0.0008 = 4 x 2bps maker).</summary>
    public decimal RoundTripFeeRate { get; init; } = 0.0020m;

    /// <summary>Minimum net edge above round-trip fees required to open a new cross-venue pair.</summary>
    public decimal MinNetEdgeOverFees { get; init; } = 0.0010m;

    /// <summary>Maximum adverse cross-venue price basis allowed at entry (e.g., 0.0015 = 15 bps against the trade).</summary>
    public decimal MaxAdverseEntryBasis { get; init; } = 0.0015m;

    /// <summary>Aligned fast spread threshold at or below which normal hysteretic exit begins.</summary>
    public decimal ExitSpreadRate8h { get; init; } = 0.00000m;

    /// <summary>Consecutive 4h bars below ExitSpreadRate8h required before normal exit.</summary>
    public int ExitConfirmBars { get; init; } = 4;

    /// <summary>Immediate emergency exit threshold when aligned fast spread flips strongly adverse.</summary>
    public decimal EmergencyAdverseSpread8h { get; init; } = -0.00012m;

    /// <summary>Immediate stop if cross-venue basis widens adversely by more than this fraction from entry.</summary>
    public decimal MaxAdverseBasisWiden { get; init; } = 0.0150m;

    /// <summary>Minimum 4h bars to hold before normal spread-decay exit (emergency stops override immediately).</summary>
    public int MinHoldBars { get; init; } = 24;

    /// <summary>Cooldown 4h bars after closing a pair before re-entering the same pair.</summary>
    public int CooldownBarsAfterExit { get; init; } = 6;

    /// <summary>Maximum concurrent open cross-venue pairs (capital slot rotation across active dislocations).</summary>
    public int MaxOpenPairs { get; init; } = 4;

    /// <summary>Maximum single-leg notional weight per pair as a fraction of combined dual-venue equity.</summary>
    public decimal MaxSinglePairSingleLegWeight { get; init; } = 0.35m;

    /// <summary>Maximum total single-leg notional weight across all open pairs as a fraction of combined dual-venue equity.</summary>
    public decimal MaxPortfolioSingleLegWeight { get; init; } = 1.30m;

    /// <summary>Maximum single-leg notional ratio relative to min(VenueAEquity, VenueBEquity) * Leverage.</summary>
    public decimal MaxVenueNotionalRatio { get; init; } = 0.70m;

    /// <summary>Minimum per-venue equity/notional health ratio before preemptive stressed-venue pair trim (0.38 =&gt; &lt;= 2.63x effective venue leverage).</summary>
    public decimal MinVenueMarginHealth { get; init; } = 0.38m;

    /// <summary>Minimum per-venue free margin ratio relative to that venue's equity before preemptive trim.</summary>
    public decimal MinVenueFreeMarginRatio { get; init; } = 0.18m;

    /// <summary>Maximum fraction of bottleneck free margin usable for new entries.</summary>
    public decimal MaxMarginUtilization { get; init; } = 0.80m;

    /// <summary>Configured venue margin leverage used in conservative sizing bounds.</summary>
    public decimal Leverage { get; init; } = 2.0m;

    /// <summary>Cadence in 4h bars between routine weight rebalances for already-open pairs.</summary>
    public int RebalanceIntervalBars { get; init; } = 18;

    /// <summary>Minimum single-leg weight drift before trimming/adding an already-open pair.</summary>
    public decimal RebalanceDeadband { get; init; } = 0.08m;

    /// <summary>False (default): synchronous paired crossing LimitOrder at bar close (full 0.05% taker, zero legging risk and zero OHLC bar-range market slippage). True: passive PostOnly maker limits on bar T + 1-bar crossing-limit atomic delta-repair on bar T+1 (maker ablation mode).</summary>
    public bool UsePassiveMaker { get; init; } = false;

    /// <summary>Passive maker limit offset in bps behind bar close (0.0m = strictly 1 price tick behind close for unbiased maker execution).</summary>
    public decimal PassiveOffsetBps { get; init; } = 0.0m;

    /// <summary>Smooth drawdown hysteresis brake thresholds on combined dual-venue equity.</summary>
    public decimal SoftDrawdownLimit { get; init; } = 0.03m;

    public decimal HardDrawdownLimit { get; init; } = 0.06m;

    public decimal RecoveryDrawdownLimit { get; init; } = 0.015m;

    public decimal DefensiveFloorScale { get; init; } = 0.50m;

    public decimal MinOrderNotionalQuote { get; init; } = 25m;

    public decimal FeeReserveRatio { get; init; } = 0.0020m;
}
