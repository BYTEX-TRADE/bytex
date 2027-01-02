namespace Sireadell.YoungTrends;

/// <summary>Which coins are held.</summary>
public enum Mode
{
    /// <summary>Coins whose uptrend is young. The rule.</summary>
    Rule,

    /// <summary>Coins whose uptrend is old. A control.</summary>
    Old,

    /// <summary>Coins in an uptrend of any age. A control.</summary>
    Any,

    /// <summary>All coins. A control.</summary>
    Everything,
}

/// <summary>An uptrend is a run of daily closes above the average of the last hundred. Its age is the length of that run.</summary>
public sealed class Rule(Mode mode, int seed)
{
    /// <summary>Closes in the average.</summary>
    public const int Average = 100;

    /// <summary>A trend is young up to this age, in days.</summary>
    public const int Young = 30;

    /// <summary>Candles needed to tell young from old.</summary>
    public const int Needed = Average + Young;

    private readonly int _week = seed % 7;

    /// <summary>The share of each coin, or null on a day without a decision.</summary>
    public double[]? Decide(History history)
    {
        ArgumentNullException.ThrowIfNull(history);
        return history.Count >= Needed && history.Today.DayNumber % 7 == _week ? Shares(history) : null;
    }

    public double[] Shares(History history)
    {
        ArgumentNullException.ThrowIfNull(history);

        // Each coin has its own part. What does not qualify stays in dollars.
        return [.. Enumerable.Range(0, history.Coins).Select(c => Hold(Age(history, c)) ? 1.0 / history.Coins : 0)];
    }

    private bool Hold(int age) => mode switch
    {
        Mode.Rule => age is > 0 and <= Young,
        Mode.Old => age > Young,
        Mode.Any => age > 0,
        _ => true,
    };

    /// <summary>Days in a row that closed above their own average. It stops counting one day after young ends.</summary>
    public static int Age(History history, int coin)
    {
        ArgumentNullException.ThrowIfNull(history);
        int age = 0;
        while (age <= Young && history.Count >= age + Average && history.Close(coin, age) > Enumerable.Range(age, Average).Average(ago => history.Close(coin, ago)))
        {
            age++;
        }

        return age;
    }
}
