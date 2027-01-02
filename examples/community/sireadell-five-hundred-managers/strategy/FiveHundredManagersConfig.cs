using Bytex.Core.Trading;

namespace Sireadell.FiveHundredManagers;

public sealed record FiveHundredManagersConfig : StrategyConfig
{
    public string Venue { get; init; } = "BINANCE";

    /// <summary>Coins by their code. Each needs daily candles of <c>CODEUSDT</c> on the venue.</summary>
    public required IReadOnlyList<string> Coins { get; init; }

    /// <summary>The rule, or one of its controls.</summary>
    public Mode Mode { get; init; } = Mode.Rule;

    /// <summary>First day whose candle may lead to an order, as yyyy-MM-dd. Earlier candles only fill the history.</summary>
    public string TradeFrom { get; init; } = "2021-01-01";

    /// <summary>Changes smaller than this share of the account are not traded, unless a coin is left entirely.</summary>
    public double Band { get; init; } = 0.02;

    /// <summary>For the random control only.</summary>
    public int Seed { get; init; } = 1;
}
