namespace Sireadell.QuietFollowers;

/// <summary>Which coins are held.</summary>
public enum Mode
{
    /// <summary>Coins that answer least when the whole market moves. The rule.</summary>
    Rule,

    /// <summary>Coins that answer most. A control.</summary>
    Loud,

    /// <summary>Coins that swing least on their own account or any other. A control.</summary>
    Calm,

    /// <summary>All coins in equal parts. A control.</summary>
    Everything,
}

/// <summary>Ranks coins by their beta: how much a coin moves, on average, when all coins together move by one.</summary>
public sealed class Rule(Mode mode, int seed)
{
    /// <summary>Daily changes behind each beta.</summary>
    public const int Window = 120;

    /// <summary>Days between decisions.</summary>
    public const int Every = 28;

    private readonly int _turn = seed % Every;

    /// <summary>The share of each coin, or null on a day without a decision.</summary>
    public double[]? Decide(History history)
    {
        ArgumentNullException.ThrowIfNull(history);
        return history.Count > Window && history.Today.DayNumber % Every == _turn ? Shares(history) : null;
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
            Mode.Calm => Spread(Moves(history, c)),
            Mode.Loud => -Beta(history, c),
            _ => Beta(history, c),
        };
    }

    /// <summary>The slope of a coin's daily changes on those of all coins in equal parts.</summary>
    public static double Beta(History history, int coin)
    {
        ArgumentNullException.ThrowIfNull(history);
        double[] own = Moves(history, coin);
        double[] all = [.. Enumerable.Range(0, Window).Select(ago => Enumerable.Range(0, history.Coins).Average(c => history.Return(c, ago)))];
        double ownMean = own.Average();
        double allMean = all.Average();
        double together = own.Zip(all, (o, a) => (o - ownMean) * (a - allMean)).Sum();
        double alone = all.Sum(a => (a - allMean) * (a - allMean));
        return alone > 0 ? together / alone : 0;
    }

    private static double[] Moves(History history, int coin) => [.. Enumerable.Range(0, Window).Select(ago => history.Return(coin, ago))];

    private static double Spread(double[] x)
    {
        double mean = x.Average();
        return x.Sum(v => (v - mean) * (v - mean));
    }
}
