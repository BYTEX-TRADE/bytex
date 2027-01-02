namespace Sireadell.StreakyOrChoppy;

/// <summary>How a coin's last week is read.</summary>
public enum Mode
{
    /// <summary>Follow the last week of a streaky coin, and bet against that of a choppy one. The rule.</summary>
    Rule,

    /// <summary>The other way round. A control.</summary>
    Swapped,

    /// <summary>Follow the last week of every coin. A control.</summary>
    Follow,

    /// <summary>Bet against the last week of every coin. A control.</summary>
    Against,

    /// <summary>All coins all the time. A control.</summary>
    Everything,
}

/// <summary>
/// The runs test of Wald and Wolfowitz: a coin with long streaks of rises and falls has fewer runs than chance gives,
/// and one that flips back and forth has more. It looks at signs only, never at sizes.
/// </summary>
public sealed class Rule(Mode mode, int seed)
{
    /// <summary>Daily changes in the test.</summary>
    public const int Window = 60;

    private readonly int _week = seed % 7;

    /// <summary>The share of each coin, or null on a day without a decision.</summary>
    public double[]? Decide(History history)
    {
        ArgumentNullException.ThrowIfNull(history);
        return history.Count > Window && history.Today.DayNumber % 7 == _week ? Shares(history) : null;
    }

    public double[] Shares(History history)
    {
        ArgumentNullException.ThrowIfNull(history);
        return [.. Enumerable.Range(0, history.Coins).Select(c => Hold(history, c) ? 1.0 / history.Coins : 0)];
    }

    private bool Hold(History history, int coin)
    {
        bool rose = history.Close(coin) > history.Close(coin, 7);
        bool streaky = Extra(Enumerable.Range(0, Window).Select(ago => history.Return(coin, ago))) < 0;
        return mode switch
        {
            Mode.Rule => rose == streaky,
            Mode.Swapped => rose != streaky,
            Mode.Follow => rose,
            Mode.Against => !rose,
            _ => true,
        };
    }

    /// <summary>
    /// Runs above what chance gives, in standard deviations. Below zero is streaky and above zero choppy. Days
    /// without a change are left out. A coin that only rose or only fell is as streaky as can be.
    /// </summary>
    public static double Extra(IEnumerable<double> changes)
    {
        bool[] up = [.. changes.Where(c => c != 0).Select(c => c > 0)];
        double rises = up.Count(u => u);
        double falls = up.Length - rises;
        if (rises == 0 || falls == 0)
        {
            return double.NegativeInfinity;
        }

        double runs = 1 + Enumerable.Range(1, up.Length - 1).Count(i => up[i] != up[i - 1]);
        double twice = 2 * rises * falls;
        double expected = (twice / up.Length) + 1;
        double variance = twice * (twice - up.Length) / ((double)up.Length * up.Length * (up.Length - 1));
        return variance > 0 ? (runs - expected) / Math.Sqrt(variance) : 0;
    }
}
