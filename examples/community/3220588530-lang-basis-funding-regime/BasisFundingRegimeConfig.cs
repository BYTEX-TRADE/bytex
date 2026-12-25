using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Trading;

namespace Bytex.Community.BasisFundingRegime;

/// <summary>
/// Pairs one traded USD-margined perpetual contract with its spot reference feed on the same venue.
/// </summary>
public sealed record AssetPairConfig
{
    public required MarketKey PerpMarketKey { get; init; }

    public required CandleSeries PerpCandleSeries { get; init; }

    public required MarketKey SpotMarketKey { get; init; }

    public required CandleSeries SpotCandleSeries { get; init; }
}

/// <summary>
/// Configuration for <see cref="BasisFundingRegimeStrategy"/>.
/// All monetary thresholds and risk fractions are fixed-point decimals.
/// </summary>
public sealed record BasisFundingRegimeConfig : StrategyConfig
{
    public string Venue { get; init; } = "BINANCE";

    public string SettlementCurrency { get; init; } = "USDT";

    public decimal FallbackEquity { get; init; } = 100_000m;

    public IReadOnlyList<AssetPairConfig> Assets { get; init; } = [];

    // Multi-day trend and volatility horizons (1h bars + aggregated 24h daily ATR).
    public int FastEmaPeriod { get; init; } = 72;

    public int SlowEmaPeriod { get; init; } = 336;

    public int DailyAtrPeriod { get; init; } = 14;

    public int LongBreakoutPeriod { get; init; } = 168;

    public int ShortBreakoutPeriod { get; init; } = 240;

    public int ExitChannelPeriod { get; init; } = 120;

    // Cross-market spot-perpetual basis and realized 8h funding horizons.
    public int BasisLookbackBars { get; init; } = 168;

    public int BasisSmoothBars { get; init; } = 12;

    public int FundingLookbackSettlements { get; init; } = 90;

    public int FundingFastSettlements { get; init; } = 3;

    public int MinFundingSettlements { get; init; } = 21;

    public int MaxSpotStaleMinutes { get; init; } = 65;

    // Funding and basis regime gates (basis points per 8h settlement / spot-perp bps).
    public bool EnableFundingBasisGates { get; init; } = true;

    public decimal MaxLongFundingBps { get; init; } = 3.5m;

    public decimal MinShortFundingBps { get; init; } = 0.5m;

    public decimal MaxLongBasisZScore { get; init; } = 2.5m;

    public decimal MinShortBasisZScore { get; init; } = -1.5m;

    public decimal MinNormalizedTrend { get; init; } = 0.25m;

    // Carry-aligned capitulation rebound engine (buys negative-funding spot-discount washouts on EMA reclaim).
    public bool EnableCapitulationLong { get; init; } = true;

    public decimal CapitulationFundingZScore { get; init; } = -1.5m;

    public decimal CapitulationFundingMaxBps { get; init; } = -0.50m;

    public decimal CapitulationBasisMaxBps { get; init; } = -1.5m;

    public int CapitulationMaxHoldBars { get; init; } = 168;

    // Stop, trailing, and funding-exhaustion parameters (in true 24h Daily ATR units).
    public decimal InitialStopDailyAtrMultiple { get; init; } = 2.0m;

    public decimal TrailingActivationDailyAtrMultiple { get; init; } = 2.0m;

    public decimal TrailingStopDailyAtrMultiple { get; init; } = 2.2m;

    public decimal TrailingRatchetStepDailyAtr { get; init; } = 0.25m;

    public decimal FundingExitPanicLongBps { get; init; } = 5.0m;

    public decimal FundingExitPanicShortBps { get; init; } = -2.0m;

    // Portfolio risk governor limits.
    public decimal RiskPerTradeFraction { get; init; } = 0.015m;

    public decimal CapitulationRiskScale { get; init; } = 0.75m;

    public decimal MaxAssetExposureFraction { get; init; } = 0.35m;

    public decimal MaxPortfolioGrossExposureFraction { get; init; } = 0.90m;

    public int MaxConcurrentPositions { get; init; } = 3;

    public decimal SoftDrawdownFraction { get; init; } = 0.08m;

    public decimal DeepDrawdownFraction { get; init; } = 0.16m;

    public decimal DailyLossLimitFraction { get; init; } = 0.04m;

    public int StopOutCooldownHours { get; init; } = 24;

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Venue))
        {
            throw new ArgumentException("Venue must be specified.", nameof(Venue));
        }

        if (Assets.Count == 0)
        {
            throw new ArgumentException("At least one asset pair must be configured.", nameof(Assets));
        }

        if (FastEmaPeriod < 2 || SlowEmaPeriod <= FastEmaPeriod)
        {
            throw new ArgumentOutOfRangeException(nameof(SlowEmaPeriod), "SlowEmaPeriod must exceed FastEmaPeriod (>= 2).");
        }

        if (DailyAtrPeriod < 2 || LongBreakoutPeriod < 2 || ShortBreakoutPeriod < 2 || ExitChannelPeriod < 2)
        {
            throw new ArgumentOutOfRangeException(nameof(LongBreakoutPeriod), "Indicator periods must be at least 2.");
        }

        if (BasisLookbackBars < 12 || BasisSmoothBars < 1 || FundingLookbackSettlements < 6 || FundingFastSettlements < 1 || MinFundingSettlements < 3)
        {
            throw new ArgumentOutOfRangeException(nameof(BasisLookbackBars), "Basis and funding windows must be positive and well-ordered.");
        }

        if (InitialStopDailyAtrMultiple <= 0m || TrailingActivationDailyAtrMultiple <= 0m || TrailingStopDailyAtrMultiple <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(InitialStopDailyAtrMultiple), "Daily ATR multiples must be positive.");
        }

        if (RiskPerTradeFraction <= 0m || RiskPerTradeFraction > 0.05m)
        {
            throw new ArgumentOutOfRangeException(nameof(RiskPerTradeFraction), "RiskPerTradeFraction must be in (0, 0.05].");
        }

        if (MaxAssetExposureFraction <= 0m || MaxPortfolioGrossExposureFraction <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxAssetExposureFraction), "Exposure caps must be positive.");
        }

        if (SoftDrawdownFraction <= 0m || DeepDrawdownFraction <= SoftDrawdownFraction || DailyLossLimitFraction <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(DeepDrawdownFraction), "Drawdown and daily loss thresholds must be positive and ordered.");
        }
    }
}
