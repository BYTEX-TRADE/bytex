namespace Sireadell.PokerRegret;

/// <summary>
/// The signal. Three moves are open every day: hold cash, hold BTC, hold ETH. Each has a counter of how much better it
/// would have done than what was held. The next day's shares are the counters in proportion, and a counter that would go
/// below zero is set back to zero. There is nothing to tune.
/// </summary>
/// <remarks>
/// Shares in proportion to the counters make the counters and the day's regrets orthogonal, and clipping can only
/// shorten the counters. So the squared length of the counters never grows by more than the day's squared regrets,
/// whatever the prices do. <c>promise</c> in the tool checks what follows from that.
/// </remarks>
public sealed class RegretBook
{
    /// <summary>Cash, BTC and ETH, in that order.</summary>
    public const int Moves = 3;

    private readonly bool _clip;
    private decimal[] _regret = new decimal[Moves];
    private decimal[] _shares = [1m, 0m, 0m];

    public RegretBook(bool clip = true)
    {
        _clip = clip;
    }

    /// <summary>The shares of cash, BTC and ETH for the coming day. They add up to 1.</summary>
    public IReadOnlyList<decimal> Shares => _shares;

    public IReadOnlyList<decimal> Regret => _regret;

    public decimal SumSquares { get; private set; }

    /// <summary>Scores the day that has just ended and chooses the shares for the next one.</summary>
    public LedgerRow Learn(long day, decimal btcReturn, decimal ethReturn)
    {
        decimal[] moves = [0m, btcReturn, ethReturn];
        decimal[] played = _shares;
        decimal book = 0m;
        for (int i = 0; i < Moves; i++)
        {
            book += played[i] * moves[i];
        }

        decimal[] regret = new decimal[Moves];
        decimal total = 0m;
        for (int i = 0; i < Moves; i++)
        {
            decimal today = moves[i] - book;
            SumSquares += today * today;
            regret[i] = _regret[i] + today;
            if (_clip)
            {
                regret[i] = Math.Max(0m, regret[i]);
            }

            total += Math.Max(0m, regret[i]);
        }

        _regret = regret;
        _shares = total == 0m ? [1m, 0m, 0m] : [.. regret.Select(q => Math.Max(0m, q) / total)];
        return new LedgerRow(day, moves, played, book, _regret, _shares, SumSquares);
    }

    public string Save() => string.Join('|', Text.Of(_regret), Text.Of(_shares), Text.Of(SumSquares));

    public void Load(string state)
    {
        ArgumentNullException.ThrowIfNull(state);
        string[] f = state.Split('|');
        _regret = Text.Decimals(f[0]);
        _shares = Text.Decimals(f[1]);
        SumSquares = Text.Decimal(f[2]);
    }
}
