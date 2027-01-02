namespace Sireadell.BadShakes;

/// <summary>Which coins are held.</summary>
public enum Mode
{
    /// <summary>Coins whose swings were mostly falls. The rule.</summary>
    Rule,

    /// <summary>Coins whose swings were mostly rises. A control.</summary>
    Good,

    /// <summary>Coins that lost the most over the same days. A control.</summary>
    Losers,

    /// <summary>All coins in equal parts. A control.</summary>
    Everything,
}

/// <summary>Splits the swings of each coin into rises and falls, each day squared, and compares the two.</summary>
public sealed class Rule(Mode mode, int seed)
{
    /// <summary>Daily changes in the split, and days between decisions.</summary>
    public const int Window = 28;

    private readonly int _turn = seed % Window;

    /// <summary>The share of each coin, or null on a day without a decision.</summary>
    public double[]? Decide(History history)
    {
        ArgumentNullException.ThrowIfNull(history);
        return history.Count > Window && history.Today.DayNumber % Window == _turn ? Shares(history) : null;
    }

    public double[] Shares(History history)
    {
        ArgumentNullException.ThrowIfNull(history);
        int n = history.Coins;
        if (mode == Mode.Everything)
        {
            return [.. Enumerable.Repeat(1.0 / n, n)];
        }

        int take = n / 3;
        int[] held = [.. Enumerable.Range(0, n).OrderBy(Score).ThenBy(c => c).Take(take)];
        return [.. Enumerable.Range(0, n).Select(c => held.Contains(c) ? 1.0 / take : 0)];

        double Score(int c) => mode switch
        {
            Mode.Losers => history.Close(c) / history.Close(c, Window),
            Mode.Good => -Balance(history, c),
            _ => Balance(history, c),
        };
    }

    /// <summary>From -1, when every swing was a fall, to 1, when every swing was a rise. One large day outweighs many small ones.</summary>
    public static double Balance(History history, int coin)
    {
        ArgumentNullException.ThrowIfNull(history);
        double[] moves = [.. Enumerable.Range(0, Window).Select(ago => history.Return(coin, ago))];
        double rises = moves.Where(m => m > 0).Sum(m => m * m);
        double falls = moves.Where(m => m < 0).Sum(m => m * m);
        return rises + falls > 0 ? (rises - falls) / (rises + falls) : 0;
    }
}
