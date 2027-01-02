namespace Sireadell.NewMoney;

/// <summary>Which price moves are followed.</summary>
public enum Mode
{
    /// <summary>Only those during which the number of open contracts grew. The rule.</summary>
    Rule,

    /// <summary>Only those during which it did not. A control.</summary>
    Tired,

    /// <summary>All of them. A control.</summary>
    Any,
}

/// <summary>What was known at the end of one Sunday: each coin's price and the coins in its open contracts. Null where the reading is missing.</summary>
public sealed record Week(decimal?[] Price, decimal?[] Open);

/// <summary>
/// Tells a price move that brought new contracts from one that only closed old ones.
/// </summary>
/// <remarks>
/// Open contracts are counted in coins, not in dollars. In dollars the count would rise with the price by itself.
/// </remarks>
public static class Money
{
    /// <summary>Weeks between the two Sundays that are compared.</summary>
    public const int Back = 4;

    /// <summary>
    /// 1 for a coin to be bought, -1 for one to be sold short, 0 for none. A coin with a missing reading keeps what it had.
    /// </summary>
    /// <param name="then">The Sunday four weeks before.</param>
    /// <param name="now">This Sunday.</param>
    /// <param name="before">The directions of last week.</param>
    /// <param name="mode">Which moves are followed.</param>
    public static int[] Directions(Week then, Week now, IReadOnlyList<int> before, Mode mode)
    {
        ArgumentNullException.ThrowIfNull(then);
        ArgumentNullException.ThrowIfNull(now);
        ArgumentNullException.ThrowIfNull(before);
        return [.. before.Select((old, i) =>
            then.Price[i] is { } p0 && now.Price[i] is { } p1 && then.Open[i] is { } n0 && now.Open[i] is { } n1
                ? mode == Mode.Any || (mode == Mode.Rule) == (n1 > n0) ? Math.Sign(p1 - p0) : 0
                : old)];
    }
}
