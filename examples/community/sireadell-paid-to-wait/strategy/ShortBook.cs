namespace Sireadell.PaidToWait;

/// <summary>
/// A short position in one inverse contract, kept in coins. A contract is a fixed number of dollars, so at a price F it is
/// worth face / F coins, and a short sold at F0 has earned face x (1/F - 1/F0) coins.
/// </summary>
/// <remarks>
/// With coins x F0 = N dollars of contracts, coins + N x (1/F - 1/F0) is N/F coins, and N/F coins are N dollars at the
/// price F, whatever F is. That one line is the whole hedge.
/// </remarks>
public sealed class ShortBook(decimal face)
{
    /// <summary>Dollars of one contract.</summary>
    public decimal Face { get; } = face > 0m ? face : throw new ArgumentOutOfRangeException(nameof(face), "A contract is worth more than nothing.");

    /// <summary>Contracts sold and not bought back.</summary>
    public decimal Contracts { get; private set; }

    /// <summary>What these contracts were worth in coins when they were sold.</summary>
    public decimal SoldFor { get; private set; }

    /// <summary>Dollars written on the ticket.</summary>
    public decimal Dollars => Contracts * Face;

    public void Sell(decimal contracts, decimal price)
    {
        Contracts += contracts;
        SoldFor += contracts * Face / price;
    }

    public void BuyBack(decimal contracts)
    {
        SoldFor -= contracts == Contracts ? SoldFor : SoldFor * contracts / Contracts;
        Contracts -= contracts;
    }

    /// <summary>Coins earned so far and not yet paid, at this price.</summary>
    public decimal Open(decimal price) => Contracts == 0m ? 0m : (Dollars / price) - SoldFor;

    /// <summary>
    /// The contracts to add (above zero) or to buy back (below zero) so that these coins are worth the same number of
    /// dollars at any price. Nothing while the present number is off by no more than <paramref name="band"/>.
    /// </summary>
    /// <param name="coins">The account in coins, open profit included.</param>
    /// <param name="price">The contract's price.</param>
    /// <param name="cushion">Part of the coins left out.</param>
    /// <param name="band">Part of the account by which the hedge may be off.</param>
    public decimal Change(decimal coins, decimal price, decimal cushion, decimal band)
    {
        decimal most = Math.Max(0m, coins * price / Face);
        decimal wanted = most * (1m - cushion);
        decimal target = Math.Floor(wanted);
        bool under = target > Contracts && wanted - Contracts > band * most;
        bool over = Contracts > Math.Ceiling(most) || (Contracts > most && Contracts - most > band * most);
        return (under || over) && target != Contracts ? target - Contracts : 0m;
    }

    public void Load(decimal contracts, decimal soldFor) => (Contracts, SoldFor) = (contracts, soldFor);
}
