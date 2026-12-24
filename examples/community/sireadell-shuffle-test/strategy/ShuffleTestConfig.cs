using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Trading;

namespace Sireadell.ShuffleTest;

/// <summary>What decides whether a window that rose is bought. Everything after that decision is the same.</summary>
public enum EntryMode
{
    /// <summary>The strategy: buy only when few shuffled orders fell as little as the real one.</summary>
    Gate,

    /// <summary>Control: buy every window that rose.</summary>
    Off,

    /// <summary>Control: judge one more random order in place of the real one, so the pass says nothing about the real order.</summary>
    Placebo,
}

public sealed record ShuffleTestConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    /// <summary>Returns in the tested window. 42 four-hour candles are seven days.</summary>
    public int Window { get; init; } = 42;

    /// <summary>Random orders per test.</summary>
    public int Shuffles { get; init; } = 999;

    /// <summary>Largest p value that is bought.</summary>
    public decimal PassLevel { get; init; } = 0.05m;

    /// <summary>The share of shuffled orders whose worst fall must fit inside the stop distance.</summary>
    public decimal StopQuantile { get; init; } = 0.95m;

    /// <summary>The share of equity lost if the first stop fills at its price, measured from the signal close, before fees.</summary>
    public decimal RiskFraction { get; init; } = 0.01m;

    /// <summary>The largest share of equity in the position.</summary>
    public decimal MaxExposure { get; init; } = 0.50m;

    /// <summary>Closed bars after which the position is sold whatever it is worth.</summary>
    public int MaxBarsHeld { get; init; } = 42;

    /// <summary>Fixes every shuffle.</summary>
    public long Seed { get; init; } = 20260101L;

    public EntryMode Mode { get; init; } = EntryMode.Gate;
}
