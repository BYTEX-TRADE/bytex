using Bytex.Core.Trading;

namespace Sireadell.SeoulPrice;

public sealed record SeoulPriceConfig : StrategyConfig
{
    /// <summary>Coins by their code, without BTC. Each needs 8 hour candles of <c>CODEUSDT-PERP</c> on BINANCE and daily candles of <c>KRW-CODE</c> on UPBIT, and so does BTC.</summary>
    public required IReadOnlyList<string> Coins { get; init; }

    public Mode Mode { get; init; } = Mode.Rule;

    /// <summary>First day whose close may lead to an order, as yyyy-MM-dd. Earlier days only fill the history.</summary>
    public string TradeFrom { get; init; } = "2021-01-01";

    /// <summary>Changes smaller than this share of the account are not traded, unless a position is closed.</summary>
    public decimal Band { get; init; } = 0.02m;
}
