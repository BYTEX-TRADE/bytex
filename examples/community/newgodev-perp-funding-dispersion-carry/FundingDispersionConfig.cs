using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Trading;

namespace Newgodev.Strategies.FundingDispersionCarry;

public static class ExecutionModes
{
    public const string PassiveLimitWithFallback = "passiveLimitWithFallback";
    public const string MarketTaker = "marketTaker";
}

public sealed record PerpAssetConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }
}

public sealed record FundingDispersionConfig : StrategyConfig
{
    public required Venue Venue { get; init; }

    public required IReadOnlyList<PerpAssetConfig> Assets { get; init; }

    public string SettlementCurrency { get; init; } = "USDT";

    public int FastFundingEmaPeriods { get; init; } = 9;

    public int SlowFundingEmaPeriods { get; init; } = 27;

    public decimal FastFundingWeight { get; init; } = 0.60m;

    public int MinFundingSamples { get; init; } = 6;

    public bool UseFundingSignal { get; init; } = true;

    public int VolWindowBars { get; init; } = 42;

    public int AtrPeriod { get; init; } = 14;

    public bool EnableWickVeto { get; init; } = true;

    public decimal WickRangeAtrMult { get; init; } = 2.50m;

    public decimal WickDominanceRatio { get; init; } = 0.50m;

    public decimal ClimaxBodyRatio { get; init; } = 0.60m;

    public int VetoCooldownBars { get; init; } = 6;

    public int LegsPerSide { get; init; } = 4;

    public int MinActiveLegsPerSide { get; init; } = 2;

    public decimal MinFundingSpread8h { get; init; } = 0.00008m;

    public decimal CarryHysteresis8h { get; init; } = 0.00003m;

    public decimal TargetGrossExposure { get; init; } = 1.60m;

    public decimal MaxSingleAssetWeight { get; init; } = 0.28m;

    public decimal MinRealizedVolFloor { get; init; } = 0.005m;

    public decimal Leverage { get; init; } = 2.0m;

    public decimal MaxMarginUtilization { get; init; } = 0.80m;

    public int RebalanceIntervalBars { get; init; } = 18;

    public int RebalancePhaseOffsetBars { get; init; } = 0;

    public decimal RebalanceDeadband { get; init; } = 0.03m;

    public string ExecutionMode { get; init; } = ExecutionModes.PassiveLimitWithFallback;

    public decimal PassiveOffsetBps { get; init; } = 8.0m;

    public decimal SoftDrawdownLimit { get; init; } = 0.08m;

    public decimal HardDrawdownLimit { get; init; } = 0.16m;

    public decimal RecoveryDrawdownLimit { get; init; } = 0.04m;

    public decimal DefensiveFloorScale { get; init; } = 0.35m;

    public decimal MinOrderNotionalQuote { get; init; } = 25.0m;

    public decimal FeeReserveRatio { get; init; } = 0.0010m;

    public int? PermutationSeed { get; init; }
}
