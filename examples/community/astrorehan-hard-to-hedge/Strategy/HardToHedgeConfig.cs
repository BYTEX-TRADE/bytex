using Bytex.Core.Trading;

namespace Astrorehan.HardToHedge;

public sealed record HardToHedgeConfig : StrategyConfig
{
    /// <summary>The exchange whose index contracts are traded: every instrument that also exists on <see cref="IndexVenue"/>.</summary>
    public string Venue { get; init; } = "BINANCE";

    /// <summary>Where the values of the indexes are found, under the names of the contracts. Nothing is traded there.</summary>
    public string IndexVenue { get; init; } = "INDEX";

    /// <summary>A trade opens when the gap is this far from its normal value, as a logarithm: 0.01 is about 1%.</summary>
    public double Entry { get; init; } = 0.01;

    /// <summary>The normal gap is the median of this many minutes before the current one.</summary>
    public int MedianMinutes { get; init; } = 1_440;

    /// <summary>With fewer known gaps in that time there is no normal gap.</summary>
    public int MedianNeeded { get; init; } = 700;

    /// <summary>The last trade may be this many minutes old. With an older one there is no gap.</summary>
    public int StaleMinutes { get; init; } = 5;

    public int MaximumMinutes { get; init; } = 240;

    /// <summary>Dollars in each position. It does not grow with the account.</summary>
    public decimal Position { get; init; } = 2_000m;

    /// <summary>The last days of contracts the exchange has announced to close, such as "DEFIUSDT 2025-08-11". Nothing opens on these days.</summary>
    public IReadOnlyList<string> LastDays { get; init; } = [];
}
