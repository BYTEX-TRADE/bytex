using System.Globalization;

namespace Sireadell.ThereAndBack;

/// <summary>How the coin half of the account is divided among the coins.</summary>
public enum Split
{
    /// <summary>In proportion to the square root of each coin's price against its first price. The rule.</summary>
    SquareRoot,

    /// <summary>The same for every coin. A control.</summary>
    Equal,

    /// <summary>As the prices have left it: only dollars against coins is ever corrected. A control.</summary>
    Drift,
}

/// <summary>
/// The account of the rule, without an exchange: dollars, coins, prices, and what has been banked. All in decimal.
/// </summary>
/// <remarks>
/// Half the account is dollars after every rebalance. From one rebalance to any later moment the account grows by the
/// average of <c>(1 + x) / 2</c> over the coins' shares, <c>x</c> being each coin's price change, and the floor by the
/// average of <c>sqrt(x)</c> over the same shares. The first is never the smaller one. Their ratio is the harvest.
/// </remarks>
public sealed class Basket
{
    private readonly Split _split;
    private readonly decimal _cost;
    private readonly decimal[] _start;
    private readonly decimal[] _base;
    private decimal _baseValue;

    public Basket(int coins, decimal cash, Split split, decimal cost)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(coins);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(cash);
        _split = split;
        _cost = cost;
        _start = new decimal[coins];
        _base = new decimal[coins];
        Held = new decimal[coins];
        Price = new decimal[coins];
        Cash = cash;
        Opening = cash;
    }

    public int Coins => Held.Length;

    /// <summary>What the account began with.</summary>
    public decimal Opening { get; private set; }

    public decimal Cash { get; private set; }

    public decimal[] Held { get; }

    /// <summary>The last price seen of each coin. A coin that is no longer traded keeps its last one.</summary>
    public decimal[] Price { get; }

    /// <summary>True once the first purchase is in and every coin has the price it is measured against.</summary>
    public bool Started => _start[0] > 0m;

    public decimal Value => Worth(Price);

    /// <summary>The floor: the opening balance times the average of <c>sqrt(price / first price)</c>.</summary>
    public decimal Floor => Opening * Roots(Price).Sum() / Coins;

    public void Fill(int coin, decimal change, decimal price, decimal fee)
    {
        Held[coin] += change;
        Cash -= (change * price) + fee;
    }

    /// <summary>
    /// Starts a new count at these prices, the ones the orders were filled at. The first call also fixes the prices that
    /// every coin is measured against.
    /// </summary>
    public void Settle(IReadOnlyList<decimal> prices)
    {
        ArgumentNullException.ThrowIfNull(prices);
        for (int i = 0; i < Coins; i++)
        {
            _start[i] = _start[i] > 0m ? _start[i] : prices[i];
            _base[i] = prices[i];
        }

        _baseValue = Worth(prices);
    }

    /// <summary>
    /// The harvest since the last settlement, as a factor: how much more the account has grown than the floor of its split.
    /// </summary>
    public decimal Harvest()
    {
        decimal floor = _split switch
        {
            Split.SquareRoot => Roots(Price).Sum() / Roots(_base).Sum(),
            Split.Equal => Enumerable.Range(0, Coins).Aggregate(1m, (all, i) => all * Root(Price[i] / _base[i], 2 * Coins)),
            _ => Root((Value - Cash) / (Worth(_base) - Cash), 2),
        };
        return Value / _baseValue / floor;
    }

    /// <summary>
    /// The trade that brings the account back to its shares, in coins, and its cost as a share of the account. A coin that
    /// is <paramref name="gone"/> cannot be traded: at a price that no longer moves it does the work of dollars.
    /// </summary>
    /// <param name="gone">True for a coin that no longer trades.</param>
    /// <param name="size">Rounds an amount of a coin down to what can be ordered.</param>
    /// <param name="minOrder">Orders worth less than this are left out.</param>
    public (decimal[] Change, decimal Cost) Plan(IReadOnlyList<bool> gone, Func<int, decimal, decimal> size, decimal minOrder)
    {
        ArgumentNullException.ThrowIfNull(gone);
        ArgumentNullException.ThrowIfNull(size);
        decimal value = Value;
        decimal[] shares = Shares();
        decimal[] change = new decimal[Coins];
        decimal fee = 0m;

        // Twice, because the second time the cost of the trade itself is known and is taken from both halves.
        for (int pass = 0; pass < 2; pass++)
        {
            decimal half = (value - fee) / 2m;
            fee = 0m;
            for (int i = 0; i < Coins; i++)
            {
                decimal wanted = gone[i] ? 0m : (half * shares[i] / Price[i]) - Held[i];
                decimal amount = size(i, Math.Abs(wanted));
                change[i] = amount * Price[i] < minOrder ? 0m : Math.Sign(wanted) * amount;
                fee += _cost * Math.Abs(change[i]) * Price[i];
            }
        }

        return (change, fee / value);
    }

    /// <summary>Each coin's share of the coin half.</summary>
    private decimal[] Shares()
    {
        decimal[] parts = !Started || _split == Split.Equal
            ? [.. Enumerable.Repeat(1m, Coins)]
            : _split == Split.SquareRoot ? Roots(Price) : [.. Held.Zip(Price, (held, price) => held * price)];
        decimal all = parts.Sum();
        return [.. parts.Select(p => p / all)];
    }

    private decimal Worth(IReadOnlyList<decimal> prices)
    {
        decimal value = Cash;
        for (int i = 0; i < Coins; i++)
        {
            value += Held[i] * prices[i];
        }

        return value;
    }

    private decimal[] Roots(IReadOnlyList<decimal> prices) => [.. prices.Select((p, i) => Started ? Root(p / _start[i], 2) : 1m)];

    /// <summary>
    /// The root of a number above zero, by Newton's method in decimal, so that every machine finds the same digits. From
    /// above the root each step comes down, until the last digit stops it.
    /// </summary>
    public static decimal Root(decimal value, int degree)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
        ArgumentOutOfRangeException.ThrowIfLessThan(degree, 1);
        decimal root = Math.Max(1m, value);
        while (true)
        {
            // value / root^(degree - 1), divided one step at a time so that nothing overflows.
            decimal rest = value;
            for (int i = 1; i < degree; i++)
            {
                rest /= root;
            }

            decimal next = root + ((rest - root) / degree);
            if (next >= root)
            {
                return root;
            }

            root = next;
        }
    }

    public string Save() => string.Join('|', new[] { Opening, Cash, _baseValue }.Concat(Held).Concat(Price).Concat(_start).Concat(_base).Select(v => v.ToString(CultureInfo.InvariantCulture)));

    public void Load(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        decimal[] all = [.. text.Split('|').Select(v => decimal.Parse(v, NumberStyles.Float, CultureInfo.InvariantCulture))];
        (Opening, Cash, _baseValue) = (all[0], all[1], all[2]);
        decimal[][] parts = [Held, Price, _start, _base];
        for (int i = 0; i < parts.Length; i++)
        {
            Array.Copy(all, 3 + (i * Coins), parts[i], 0, Coins);
        }
    }
}
