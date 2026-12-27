using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Trading;

namespace Kifahiwul531.FundingRateReversion;

/// <summary>
/// Configuration for <see cref="FundingRateReversion"/>.
/// All thresholds and risk sizing ratios are expressed in exact <see cref="decimal"/> units.
/// </summary>
public sealed record FundingRateReversionConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    /// <summary>Rolling count of 8-hour funding observations used to compute the funding z-score (default: 30 = 10 days).</summary>
    public int FundingWindow { get; init; } = 30;

    /// <summary>Minimum absolute funding z-score required to qualify a crowding extreme.</summary>
    public decimal FundingZEntry { get; init; } = 1.5m;

    /// <summary>Funding z-score level at which funding crowding is considered normalized for early exit.</summary>
    public decimal FundingZExit { get; init; } = 0.25m;

    /// <summary>Minimum absolute 8h funding rate (e.g. 0.00002 = 0.2 bps) so entries always earn positive carry.</summary>
    public decimal MinAbsFundingRate { get; init; } = 0.00002m;

    /// <summary>EMA period (in bars) defining local price equilibrium.</summary>
    public int EquilibriumEmaPeriod { get; init; } = 48;

    /// <summary>ATR period (in bars) for stretch measurement, stop distance, and position sizing.</summary>
    public int AtrPeriod { get; init; } = 14;

    /// <summary>RSI period (in bars) for momentum exhaustion confirmation.</summary>
    public int RsiPeriod { get; init; } = 14;

    /// <summary>ADX period (in bars) for the trend-regime gate.</summary>
    public int AdxPeriod { get; init; } = 14;

    /// <summary>Maximum ADX value allowed for mean-reversion entries; blocks fading runaway directional breakouts.</summary>
    public decimal MaxAdxForReversion { get; init; } = 28m;

    /// <summary>Minimum distance from the equilibrium EMA, in multiples of ATR, required to enter.</summary>
    public decimal StretchAtrMultiple { get; init; } = 1.0m;

    /// <summary>Minimum RSI required to short an overbought, high-funding stretch.</summary>
    public decimal ShortRsiThreshold { get; init; } = 60m;

    /// <summary>Maximum RSI required to buy an oversold, negative-funding stretch.</summary>
    public decimal LongRsiThreshold { get; init; } = 40m;

    /// <summary>Initial protective stop distance in multiples of entry ATR.</summary>
    public decimal StopAtrMultiple { get; init; } = 2.0m;

    /// <summary>Favorable move in multiples of entry ATR that moves the protective stop to breakeven.</summary>
    public decimal BreakevenAtrMultiple { get; init; } = 1.25m;

    /// <summary>Take-profit distance in multiples of entry ATR (in addition to EMA equilibrium touch).</summary>
    public decimal ProfitAtrMultiple { get; init; } = 2.5m;

    /// <summary>Minimum bars to hold before funding-normalization exit is eligible.</summary>
    public int MinHoldBars { get; init; } = 4;

    /// <summary>Maximum bars to hold a position before forcing a time-stop exit (default: 72 = 3 days).</summary>
    public int MaxHoldBars { get; init; } = 72;

    /// <summary>Fraction of account equity risked per trade across the initial ATR stop distance.</summary>
    public decimal RiskPerTrade { get; init; } = 0.01m;

    /// <summary>Maximum position notional as a fraction of account equity (leverage cap).</summary>
    public decimal MaxNotionalFraction { get; init; } = 1.0m;

    /// <summary>Bars to wait after a losing trade before opening a new position.</summary>
    public int CooldownBars { get; init; } = 6;

    /// <summary>Maximum peak-to-trough equity drawdown fraction before halting new entries.</summary>
    public decimal MaxDrawdownFraction { get; init; } = 0.15m;
}
