using Bytex.Core.Model.Identifiers;
using Bytex.Core.Trading;

namespace Babyhex7.LiquidityGatedBookPressure;

/// <summary>How a parent order reaches the venue.</summary>
public enum ExecutionMode
{
    /// <summary>Child orders sized to the visible book, gated on book pressure, with an exit-liquidity check before entry.</summary>
    LiquidityGated,

    /// <summary>Control: one market order for the whole parent and no liquidity checks. Same signals, same risk rules.</summary>
    Naive,
}

public sealed record LiquidityGatedBookPressureConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    /// <summary>The quote currency equity is measured in (USDT for BTCUSDT).</summary>
    public string QuoteCurrency { get; init; } = "USDT";

    /// <summary>The base currency held while long on spot (BTC for BTCUSDT); a perpetual holds none.</summary>
    public string BaseCurrency { get; init; } = "BTC";

    public ExecutionMode Execution { get; init; } = ExecutionMode.LiquidityGated;

    /// <summary>Trade downside breakouts short as well. Needs a margin account (a perpetual); leave false on spot.</summary>
    public bool AllowShort { get; init; }

    // ----- Book reading -----

    /// <summary>Levels a side read from the book (the free Tardis data publishes 25).</summary>
    public int BookLevels { get; init; } = 25;

    /// <summary>How often the strategy samples the book, in seconds.</summary>
    public int SampleSeconds { get; init; } = 1;

    /// <summary>Smoothing of book imbalance, in samples (an EMA with alpha = 2 / (n + 1)).</summary>
    public int PressureSmoothing { get; init; } = 60;

    /// <summary>A silence longer than this between two books starts a new session: every rolling window resets.</summary>
    public int SessionGapSeconds { get; init; } = 120;

    // ----- Signal -----

    /// <summary>Minutes of history a session needs before the first entry.</summary>
    public int WarmupMinutes { get; init; } = 60;

    /// <summary>The breakout reference: the highest one-minute mid close of this many previous minutes.</summary>
    public int BreakoutMinutes { get; init; } = 30;

    /// <summary>Smoothed imbalance at or above this confirms bid-side pressure (range -1..1).</summary>
    public decimal PressureThreshold { get; init; } = 0.2m;

    /// <summary>Optional trend filter: the mid must be above the EMA of one-minute closes of this many minutes. 0 (the default) disables it.</summary>
    public int TrendMinutes { get; init; }

    /// <summary>
    /// Depth-quality gate: the visible ask notional must be at least this share of its median over the last
    /// <see cref="DepthWindowMinutes"/> (sampled at each minute's end). 0 disables it.
    /// </summary>
    public decimal DepthQualityRatio { get; init; } = 0.5m;

    public int DepthWindowMinutes { get; init; } = 60;

    // ----- Risk -----

    /// <summary>Equity risked per trade, from entry to stop (0.005 = 0.5%).</summary>
    public decimal RiskFraction { get; init; } = 0.005m;

    /// <summary>Largest position as a share of equity.</summary>
    public decimal MaxNotionalFraction { get; init; } = 0.5m;

    /// <summary>Stop distance in multiples of one-minute realized volatility, scaled to the holding horizon.</summary>
    public decimal StopVolMultiple { get; init; } = 2.0m;

    /// <summary>Volatility window, minutes.</summary>
    public int VolMinutes { get; init; } = 60;

    /// <summary>Horizon the stop is scaled to: sigma_1m * sqrt(StopHorizonMinutes).</summary>
    public int StopHorizonMinutes { get; init; } = 30;

    /// <summary>The stop is never tighter than this, in basis points (round-trip taker fees are 20 bps).</summary>
    public decimal MinStopBps { get; init; } = 40m;

    /// <summary>Take profit, in multiples of the stop distance.</summary>
    public decimal TargetR { get; init; } = 2.0m;

    /// <summary>Once the trade is this many R in profit, the stop moves to the entry price plus fees.</summary>
    public decimal BreakevenAtR { get; init; } = 1.0m;

    /// <summary>A position is closed after this many minutes regardless.</summary>
    public int MaxHoldMinutes { get; init; } = 120;

    /// <summary>No new entries once the session has lost this share of its starting equity.</summary>
    public decimal SessionLossLimit { get; init; } = 0.015m;

    /// <summary>Losing trades in a row that start a cooldown.</summary>
    public int LossStreakForCooldown { get; init; } = 2;

    public int CooldownMinutes { get; init; } = 60;

    /// <summary>No entries at or after this UTC time of day; the free data ends each day at 23:59:59.</summary>
    public TimeSpan NoEntryAfterUtc { get; init; } = new(22, 0, 0);

    /// <summary>Positions are closed from this UTC time of day, so nothing is carried across a gap in the data.</summary>
    public TimeSpan FlattenAtUtc { get; init; } = new(23, 30, 0);

    // ----- Liquidity gate (ignored in Naive mode) -----

    /// <summary>A child order may not move its average price further than this from the mid, in basis points.</summary>
    public decimal MaxChildSlippageBps { get; init; } = 1.0m;

    /// <summary>A child order takes at most this share of the visible size on its side.</summary>
    public decimal MaxChildShareOfVisible { get; init; } = 0.25m;

    /// <summary>Entry children are only sent while smoothed pressure, signed in the trade's direction, is at or above this.</summary>
    public decimal ChildPressureFloor { get; init; } = 0.0m;

    /// <summary>An entry that has not filled within this many seconds is abandoned rather than chased.</summary>
    public int EntryDeadlineSeconds { get; init; } = 120;

    /// <summary>
    /// Exit liquidity check: an entry is refused unless the visible exit side (bids for a long, asks for a short) could take the whole intended position
    /// within <see cref="ExitCheckSlippageBps"/>. Entering a position the book cannot take back is the risk this avoids.
    /// </summary>
    public decimal ExitCheckSlippageBps { get; init; } = 5.0m;

    /// <summary>Slippage allowed per child when a stop must be honoured.</summary>
    public decimal UrgentChildSlippageBps { get; init; } = 5.0m;
}
