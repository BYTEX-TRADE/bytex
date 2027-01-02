namespace Sireadell.FiveHundredManagers;

/// <summary>How the money is given to the managers.</summary>
public enum Mode
{
    /// <summary>Each manager's say grows with what its own mix has earned. The rule.</summary>
    Rule,

    /// <summary>All the money follows the manager with the most earned so far. A control.</summary>
    Winner,

    /// <summary>Every manager has the same say for ever. A control.</summary>
    Everything,
}

/// <summary>
/// Thomas Cover's universal portfolio, by sampling. Five hundred imaginary managers each draw one fixed mix of the coins
/// and never change it. The account holds the average of their mixes, weighted by the wealth each would have by now.
/// </summary>
public sealed class Rule(Mode mode, int seed)
{
    public const int Managers = 500;

    /// <summary>Days of history before the first decision.</summary>
    public const int Warmup = 90;

    private readonly int _seed = seed;
    private double[][]? _mixes;

    /// <summary>The share of each coin, or null on a day without a decision.</summary>
    public double[]? Decide(History history)
    {
        ArgumentNullException.ThrowIfNull(history);
        return history.Count > Warmup && history.Today.DayNumber % 7 == _seed % 7 ? Shares(history) : null;
    }

    public double[] Shares(History history)
    {
        ArgumentNullException.ThrowIfNull(history);
        _mixes ??= Draw(history.Coins, _seed);
        double[] wealth = [.. _mixes.Select(m => mode == Mode.Everything ? 0 : LogWealth(history, m))];
        double top = wealth.Max();
        if (mode == Mode.Winner)
        {
            return _mixes[Array.IndexOf(wealth, top)];
        }

        double[] say = [.. wealth.Select(w => Math.Exp(w - top))];
        double all = say.Sum();
        return [.. Enumerable.Range(0, history.Coins).Select(c => _mixes.Select((m, i) => m[c] * say[i]).Sum() / all)];
    }

    /// <summary>The log of what one dollar became under a mix that is reset every day, without costs.</summary>
    public static double LogWealth(History history, double[] mix)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(mix);
        double log = 0;
        for (int ago = history.Count - 2; ago >= 0; ago--)
        {
            double growth = 0;
            for (int c = 0; c < mix.Length; c++)
            {
                growth += mix[c] * (1 + history.Return(c, ago));
            }

            log += Math.Log(growth);
        }

        return log;
    }

    /// <summary>Mixes spread evenly over all ways to divide one dollar.</summary>
    public static double[][] Draw(int coins, int seed)
    {
        Random random = new(seed);
        double[][] mixes = new double[Managers][];
        for (int i = 0; i < Managers; i++)
        {
            double[] parts = [.. Enumerable.Range(0, coins).Select(_ => -Math.Log(1 - random.NextDouble()))];
            double sum = parts.Sum();
            mixes[i] = [.. parts.Select(p => p / sum)];
        }

        return mixes;
    }
}
