namespace Sireadell.CheapByTheCoin;

/// <summary>Which coins are held.</summary>
public enum Mode
{
    /// <summary>Coins with the lowest price for one coin. The rule.</summary>
    Rule,

    /// <summary>Coins with the highest price for one coin. A control.</summary>
    Dear,

    /// <summary>The coins that were cheapest on the first day of the data, for good. A control.</summary>
    First,

    /// <summary>All coins in equal parts. A control.</summary>
    Everything,
}

/// <summary>Ranks coins by what one of them costs in dollars, a number that says nothing about value.</summary>
public sealed class Rule(Mode mode, int seed)
{
    /// <summary>Days between decisions.</summary>
    public const int Every = 28;

    private readonly int _turn = seed % Every;

    /// <summary>The share of each coin, or null on a day without a decision.</summary>
    public double[]? Decide(History history)
    {
        ArgumentNullException.ThrowIfNull(history);
        return history.Today.DayNumber % Every == _turn ? Shares(history) : null;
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
        int ago = mode == Mode.First ? history.Count - 1 : 0;
        double sign = mode == Mode.Dear ? -1 : 1;
        int[] held = [.. Enumerable.Range(0, n).OrderBy(c => sign * history.Close(c, ago)).ThenBy(c => c).Take(take)];
        return [.. Enumerable.Range(0, n).Select(c => held.Contains(c) ? 1.0 / take : 0)];
    }
}
