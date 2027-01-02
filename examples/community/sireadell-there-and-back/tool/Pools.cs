namespace Sireadell.ThereAndBack.Tool;

/// <summary>
/// One liquidity pool per coin, without fees: it holds coins and dollars and accepts any trade that keeps their product
/// the same (Uniswap version 2 works so). Each opens with an equal part of the balance, half in dollars. Once a day someone
/// trades with each pool until its price is the market's, and keeps the difference.
/// </summary>
public sealed class Pools
{
    private readonly decimal[] _coins;
    private readonly decimal[] _dollars;

    public Pools(decimal balance, IReadOnlyList<decimal> prices)
    {
        ArgumentNullException.ThrowIfNull(prices);
        decimal half = balance / prices.Count / 2m;
        _dollars = [.. prices.Select(_ => half)];
        _coins = [.. prices.Select(p => half / p)];
    }

    /// <summary>What the traders have earned from the pools so far, by selling at the market what they bought from a pool or the reverse.</summary>
    public decimal Lost { get; private set; }

    /// <summary>Moves every pool to the market's price and returns what all of them are worth together.</summary>
    public decimal Move(IReadOnlyList<decimal> prices)
    {
        ArgumentNullException.ThrowIfNull(prices);
        decimal worth = 0m;
        for (int i = 0; i < _coins.Length; i++)
        {
            // The pool's price is dollars / coins. The trade that brings it to the market's multiplies the dollars by the
            // root of the price change and divides the coins by it.
            decimal change = Replica.Root(prices[i] * _coins[i] / _dollars[i], 2);
            decimal paid = (_dollars[i] * change) - _dollars[i];
            decimal received = _coins[i] - (_coins[i] / change);
            Lost += (received * prices[i]) - paid;
            _dollars[i] += paid;
            _coins[i] -= received;
            worth += _dollars[i] + (_coins[i] * prices[i]);
        }

        return worth;
    }
}
