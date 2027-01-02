using Bytex.Core.Model.Data;
using Bytex.Core.Trading;

namespace Sireadell.FastKnock;

/// <summary>What makes the ladder pull its lower orders.</summary>
public enum PullMode
{
    /// <summary>The submitted rule: a step reached too soon.</summary>
    FastKnock,

    /// <summary>Control: never. Steps are still timed and written down.</summary>
    NeverPull,

    /// <summary>Control: the mirror. A step that was not reached too soon.</summary>
    PullSlow,

    /// <summary>Control: chance, <see cref="FastKnockConfig.PullChance"/> at each step.</summary>
    PullRandom,
}

public sealed record FastKnockConfig : StrategyConfig
{
    /// <summary>One candle series per coin. All coins share one account.</summary>
    public required IReadOnlyList<CandleSeries> CandleSeries { get; init; }

    /// <summary>Distance of each step under the start, in normal weekly moves, nearest first.</summary>
    public IReadOnlyList<decimal> Rungs { get; init; } = [0.5m, 1.0m, 1.5m, 2.0m];

    public decimal StopAt { get; init; } = 2.5m;

    /// <summary>1.96 squared: the 1 in 20 point of the first passage formula.</summary>
    public decimal Critical { get; init; } = 3.8415m;

    public int LadderHours { get; init; } = 96;

    public int HoldHours { get; init; } = 72;

    public int SigmaHours { get; init; } = 672;

    /// <summary>The fewest usable hourly changes that still make a measurement.</summary>
    public int SigmaNeeded { get; init; } = 640;

    public decimal RiskFraction { get; init; } = 0.01m;

    public decimal MaxExposure { get; init; } = 0.20m;

    /// <summary>A fall from the best equity, seen on a Monday, that stops new ladders.</summary>
    public decimal AccountBrake { get; init; } = 0.10m;

    public int BrakeWeeks { get; init; } = 4;

    public PullMode Mode { get; init; } = PullMode.FastKnock;

    public decimal PullChance { get; init; }

    public int Seed { get; init; }
}
