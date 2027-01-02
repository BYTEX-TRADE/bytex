namespace Sireadell.SeenBefore;

/// <summary>Which earlier months are asked what comes next.</summary>
public enum Mode
{
    /// <summary>Those that look most like the last one. The rule.</summary>
    Rule,

    /// <summary>Those that look least like it. A control.</summary>
    Unlike,

    /// <summary>All of them, whatever they look like. A control.</summary>
    Any,

    /// <summary>None: all coins all the time. A control.</summary>
    Everything,
}

/// <summary>
/// Compares the shape of a coin's last four weeks with every earlier four weeks of every coin, and looks at what the
/// most similar ones did in the week that followed.
/// </summary>
public sealed class Rule(Mode mode, int seed)
{
    /// <summary>Weeks in a shape.</summary>
    public const int Weeks = 4;

    /// <summary>Earlier cases that are asked.</summary>
    public const int Cases = 20;

    private readonly int _week = seed % 7;

    /// <summary>The share of each coin, or null on a day without a decision.</summary>
    public double[]? Decide(History history)
    {
        ArgumentNullException.ThrowIfNull(history);
        return history.Today.DayNumber % 7 == _week && history.Count > 7 * (Weeks + 1 + Cases) ? Shares(history) : null;
    }

    public double[] Shares(History history)
    {
        ArgumentNullException.ThrowIfNull(history);
        List<(double[] Shape, double Next)> past = mode == Mode.Everything ? [] : Past(history);
        return [.. Enumerable.Range(0, history.Coins).Select(c => mode == Mode.Everything || Expected(past, Shape(history, c, 0).Shape) > 0 ? 1.0 / history.Coins : 0)];
    }

    private double Expected(List<(double[] Shape, double Next)> past, double[] now)
    {
        if (mode == Mode.Any)
        {
            return past.Average(p => p.Next);
        }

        double sign = mode == Mode.Unlike ? 1 : -1;
        return past.OrderBy(p => sign * Alike(p.Shape, now)).Take(Cases).Average(p => p.Next);
    }

    /// <summary>Every earlier shape whose next week is over, a whole number of weeks ago, of every coin.</summary>
    public static List<(double[] Shape, double Next)> Past(History history)
    {
        ArgumentNullException.ThrowIfNull(history);
        List<(double[] Shape, double Next)> past = [];
        for (int ago = 7; ago + (7 * Weeks) < history.Count; ago += 7)
        {
            for (int c = 0; c < history.Coins; c++)
            {
                (double[] shape, double size) = Shape(history, c, ago);
                if (size > 0)
                {
                    past.Add((shape, Change(history, c, ago - 7) / size));
                }
            }
        }

        return past;
    }

    /// <summary>The last weekly changes, newest first, divided by their typical size. Only the shape is left.</summary>
    public static (double[] Shape, double Size) Shape(History history, int coin, int ago)
    {
        ArgumentNullException.ThrowIfNull(history);
        double[] weeks = [.. Enumerable.Range(0, Weeks).Select(w => Change(history, coin, ago + (7 * w)))];
        double size = Math.Sqrt(weeks.Average(w => w * w));
        return ([.. weeks.Select(w => size > 0 ? w / size : 0)], size);
    }

    /// <summary>From 1 for the same shape to -1 for its mirror image.</summary>
    public static double Alike(double[] a, double[] b)
    {
        ArgumentNullException.ThrowIfNull(a);
        return a.Zip(b, (x, y) => x * y).Average();
    }

    private static double Change(History history, int coin, int ago) => (history.Close(coin, ago) / history.Close(coin, ago + 7)) - 1;
}
