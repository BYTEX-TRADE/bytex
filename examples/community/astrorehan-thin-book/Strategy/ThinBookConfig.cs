using Bytex.Core.Trading;

namespace Astrorehan.ThinBook;

public sealed record ThinBookConfig : StrategyConfig
{
    /// <summary>Exchanges that list both contracts on the same coin.</summary>
    public IReadOnlyList<string> Venues { get; init; } = ["BINANCE", "BYBIT"];

    /// <summary>What the coin-margined contract is called after the coin, per exchange in <see cref="Venues"/>.</summary>
    public IReadOnlyList<string> CoinMarginedSuffixes { get; init; } = ["USD_PERP", "USD"];

    /// <summary>What the dollar-margined contract is called after the coin. The same on both exchanges.</summary>
    public string DollarMarginedSuffix { get; init; } = "USDT";

    /// <summary>A trade opens when the gap is this far from its normal value, as a logarithm: 0.015 is about 1.5%.</summary>
    public double Entry { get; init; } = 0.015;

    /// <summary>The normal gap is the median of this many minutes before the current one.</summary>
    public int MedianMinutes { get; init; } = 1_440;

    /// <summary>With fewer known minutes there is no normal gap.</summary>
    public int MedianNeeded { get; init; } = 1_200;

    /// <summary>The coin-margined contract must have traded this many dollars in the minute of the signal.</summary>
    public decimal MinimumTurnover { get; init; } = 20_000m;

    public int MaximumMinutes { get; init; } = 1_440;

    /// <summary>Dollars in each of the two legs. It does not grow with the account.</summary>
    public decimal Leg { get; init; } = 1_000m;

    /// <summary>Most trades open at one time, over all exchanges.</summary>
    public int MaximumTrades { get; init; } = 10;

    /// <summary>Days without new trades, such as "BINANCE 2021-05-19".</summary>
    public IReadOnlyList<string> SkipDays { get; init; } = [];
}
