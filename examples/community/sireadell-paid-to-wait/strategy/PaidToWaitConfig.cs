using Bytex.Core.Trading;

namespace Sireadell.PaidToWait;

/// <summary>Where the account sits while the trend rule is out. Everything but the first is a control.</summary>
public enum WaitingPlace
{
    /// <summary>The coin stays, and one dated future is sold for its dollar value.</summary>
    Quarterly,

    /// <summary>The coin stays, and the perpetual is sold for its dollar value. The rate floats.</summary>
    Perpetual,

    /// <summary>The coin is sold on the spot market. Needs a cash account.</summary>
    Usdt,

    /// <summary>Nothing is done: buy and hold.</summary>
    Coin,
}

public sealed record PaidToWaitConfig : StrategyConfig
{
    public string Venue { get; init; } = "BINANCE";

    /// <summary>Coins by their code. Each needs <c>CODEUSDT</c> on the venue, and its futures as <see cref="Wait"/> asks.</summary>
    public required IReadOnlyList<string> Coins { get; init; }

    public WaitingPlace Wait { get; init; } = WaitingPlace.Quarterly;

    /// <summary>First day on which orders may be sent. Candles before it only warm up the average.</summary>
    public DateOnly? TradeFrom { get; init; }

    /// <summary>
    /// Only for <see cref="WaitingPlace.Usdt"/>: coins to buy in the last hour before <see cref="TradeFrom"/>, one number per
    /// coin, so that this control begins with the same coins as the others. The Engine cuts a spot sale to what its own books
    /// say was bought, and coins that were in the account from the start are not in them.
    /// </summary>
    public IReadOnlyList<decimal> StartCoins { get; init; } = [];

    /// <summary>Days in the average that says in or out.</summary>
    public int TrendDays { get; init; } = 200;

    /// <summary>A future is sold only with at least this many days left, if there is one.</summary>
    public int MinDays { get; init; } = 30;

    /// <summary>
    /// Part of the coins left out of the sale. It pays the fee and covers a next open below the last close, so that the
    /// contracts sold are never worth more than the coins behind them.
    /// </summary>
    public decimal Cushion { get; init; } = 0.001m;

    /// <summary>The hedge is corrected when it is off by more than this part of the account and by at least one contract.</summary>
    public decimal Band { get; init; } = 0.0025m;

    /// <summary>Part of the USDT kept back when the <see cref="WaitingPlace.Usdt"/> control buys the coin again, for the fee.</summary>
    public decimal CashCushion { get; init; } = 0.002m;

    /// <summary>Control: act this many hours after the daily decision.</summary>
    public int DelayHours { get; init; }

    /// <summary>Control: use the answer the trend rule gave this many days ago.</summary>
    public int SignalLagDays { get; init; }
}
