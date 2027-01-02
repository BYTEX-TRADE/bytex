namespace Sireadell.SlotMachines;

/// <summary>How the coins of a week are picked.</summary>
public enum Mode
{
    /// <summary>One random draw from what is believed about each coin, and the best draws win. The rule.</summary>
    Rule,

    /// <summary>The coins with the best belief, no draw. A control.</summary>
    Greedy,

    /// <summary>Coins picked by lot. A control.</summary>
    Lot,

    /// <summary>All coins in equal parts. A control.</summary>
    Everything,
}

/// <summary>
/// Treats each coin as a slot machine with an unknown payout and plays by Thompson sampling: draw a guess for each from
/// what has been seen so far, then play the best guesses. Little known coins get a try now and then, poor ones fade out.
/// </summary>
public sealed class Rule(Mode mode, int seed)
{
    public const int Play = 3;

    /// <summary>Weeks that must be seen before the first play.</summary>
    public const int Warmup = 12;

    /// <summary>What a week still counts one week later. Half is left after about 26 weeks.</summary>
    public const double Memory = 0.974;

    /// <summary>The belief before any data: as if four weeks with a payout of zero had been seen.</summary>
    public const double PriorWeeks = 4;

    private readonly int _seed = seed;

    /// <summary>The share of each coin, or null on a day without a decision.</summary>
    public double[]? Decide(History history)
    {
        ArgumentNullException.ThrowIfNull(history);
        return history.Count > Warmup * 7 && history.Today.DayNumber % 7 == 1 ? Shares(history) : null;
    }

    public double[] Shares(History history)
    {
        ArgumentNullException.ThrowIfNull(history);
        int n = history.Coins;
        if (mode == Mode.Everything)
        {
            return [.. Enumerable.Repeat(1.0 / n, n)];
        }

        // The draw depends on the seed and the date alone, so a restart draws the same.
        Random random = new((_seed * 100_003) + history.Today.DayNumber);
        double[] guess = [.. Enumerable.Range(0, n).Select(c =>
        {
            (double mean, double spread) = Belief(history, c);
            double draw = Gauss(random);
            return mode switch { Mode.Greedy => mean, Mode.Lot => draw, _ => mean + (spread * draw) };
        })];
        double[] shares = new double[n];
        foreach (int coin in Enumerable.Range(0, n).OrderByDescending(c => guess[c]).ThenBy(c => c).Take(Math.Min(Play, n)))
        {
            shares[coin] = 1.0 / Math.Min(Play, n);
        }

        return shares;
    }

    /// <summary>The believed weekly payout of a coin and how unsure that belief is.</summary>
    public static (double Mean, double Spread) Belief(History history, int coin)
    {
        ArgumentNullException.ThrowIfNull(history);
        double weight = 0, sum = 0, squares = 0;
        double w = 1;
        for (int ago = 0; ago + 7 < history.Count; ago += 7)
        {
            double r = Math.Log(history.Close(coin, ago) / history.Close(coin, ago + 7));
            weight += w;
            sum += w * r;
            squares += w * r * r;
            w *= Memory;
        }

        double all = weight + PriorWeeks;
        double mean = sum / all;
        double variance = Math.Max((squares / all) - (mean * mean), 1e-8);
        return (mean, Math.Sqrt(variance / all));
    }

    private static double Gauss(Random random) =>
        Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble());
}
