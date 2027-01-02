using Bytex.Core.Trading;

namespace Sireadell.NewMoney;

public sealed record NewMoneyConfig : StrategyConfig
{
    /// <summary>Coins by their code. Each needs 8 hour candles of <c>CODEUSDT-PERP</c> on BINANCE and, for every Sunday, a daily candle of <c>CODE-OPEN</c> on CONTRACTS whose close is the number of coins in open contracts.</summary>
    public required IReadOnlyList<string> Coins { get; init; }

    public Mode Mode { get; init; } = Mode.Rule;

    /// <summary>First day whose close may lead to an order, as yyyy-MM-dd. Earlier days only fill the history.</summary>
    public string TradeFrom { get; init; } = "2022-01-01";

    /// <summary>Changes smaller than this share of the account are not traded, unless a position is closed.</summary>
    public decimal Band { get; init; } = 0.02m;
}
