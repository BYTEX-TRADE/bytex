namespace Sireadell.PokerRegret;

/// <summary>
/// One day of the regret book, written to the log and read back by the checker. The three moves are always in the order
/// cash, BTC, ETH.
/// </summary>
/// <param name="Day">Days since 1 January 1970, UTC.</param>
/// <param name="Moves">What each move made that day. Cash makes 0.</param>
/// <param name="Played">The shares held that day, chosen the day before.</param>
/// <param name="Book">What those shares made.</param>
/// <param name="Regret">The regret counters after the day.</param>
/// <param name="Next">The shares for the next day.</param>
/// <param name="SumSquares">All squared daily regrets so far.</param>
public sealed record LedgerRow(
    long Day, IReadOnlyList<decimal> Moves, IReadOnlyList<decimal> Played, decimal Book, IReadOnlyList<decimal> Regret,
    IReadOnlyList<decimal> Next, decimal SumSquares)
{
    /// <summary>What a log line carries in front of a row.</summary>
    public const string Marker = "ledger ";

    public string Format() => string.Join('|',
        Text.Of(Day), Text.Of(Moves), Text.Of(Played), Text.Of(Book), Text.Of(Regret), Text.Of(Next), Text.Of(SumSquares));

    /// <summary>Reads the row out of a log line, or null when the line carries none.</summary>
    public static LedgerRow? Find(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        int at = line.IndexOf(Marker, StringComparison.Ordinal);
        return at < 0 ? null : Parse(line[(at + Marker.Length)..].Trim());
    }

    public static LedgerRow Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        string[] f = text.Split('|');
        if (f.Length != 7)
        {
            throw new FormatException($"A ledger row has 7 fields, this one has {f.Length}: {text}");
        }

        return new LedgerRow(Text.Long(f[0]), Text.Decimals(f[1]), Text.Decimals(f[2]), Text.Decimal(f[3]), Text.Decimals(f[4]), Text.Decimals(f[5]), Text.Decimal(f[6]));
    }
}
