namespace Sireadell.SeoulPrice;

/// <summary>What the coins are ranked by, and which end is sold.</summary>
public enum Mode
{
    /// <summary>Sells the coins Seoul pays most for, buys the ones it pays least for. The rule.</summary>
    Rule,

    /// <summary>The same coins the other way round. A control.</summary>
    Follow,

    /// <summary>The same sum on Binance's own prices, without Seoul. A control.</summary>
    Price,
}

/// <summary>The closes of both exchanges at the end of one day. Bitcoin comes first in each list, then the coins.</summary>
public sealed record Closes(double[] Seoul, double[] Binance);

/// <summary>
/// Measures how much more than usual Korean buyers pay for a coin.
/// </summary>
/// <remarks>
/// A price in won says nothing until the won is taken out. Each price is therefore divided by bitcoin's price on the same
/// exchange. What is left is "how many bitcoin does this coin cost in Seoul, and how many on Binance", and the exchange
/// rate, along with any premium that bitcoin has too, is gone.
/// </remarks>
public static class Crowd
{
    /// <summary>Days that say what is normal for a coin.</summary>
    public const int Usual = 60;

    /// <summary>Days that say what it is now.</summary>
    public const int Now = 7;

    /// <summary>The extra a coin costs in Seoul on one day, as a logarithm. 0.01 is about one percent.</summary>
    public static double Extra(Closes day, int coin)
    {
        ArgumentNullException.ThrowIfNull(day);
        return Math.Log(day.Seoul[coin] / day.Seoul[0]) - Math.Log(day.Binance[coin] / day.Binance[0]);
    }

    /// <summary>The average of the last 7 days less the average of the last 60, for each coin after bitcoin.</summary>
    public static double[] Scores(IReadOnlyList<Closes> days, Mode mode)
    {
        ArgumentNullException.ThrowIfNull(days);
        ArgumentOutOfRangeException.ThrowIfLessThan(days.Count, Usual);
        return [.. Enumerable.Range(1, days[^1].Seoul.Length - 1).Select(coin => Average(coin, Now) - Average(coin, Usual))];

        double Average(int coin, int length) => Enumerable.Range(days.Count - length, length).Average(d => mode == Mode.Price
            ? Math.Log(days[d].Binance[coin] / days[d].Binance[0])
            : Extra(days[d], coin));
    }

    /// <summary>
    /// The share of the account in each coin after bitcoin, below zero for a short. The highest third is sold and the
    /// lowest third bought, half of the account on each side.
    /// </summary>
    public static decimal[] Shares(IReadOnlyList<Closes> days, Mode mode)
    {
        double[] scores = Scores(days, mode);
        int third = scores.Length / 3;
        int[] order = [.. Enumerable.Range(0, scores.Length).OrderByDescending(c => scores[c]).ThenBy(c => c)];
        decimal each = (mode == Mode.Follow ? 0.5m : -0.5m) / third;
        decimal[] shares = new decimal[scores.Length];
        for (int i = 0; i < third; i++)
        {
            shares[order[i]] = each;
            shares[order[^(i + 1)]] = -each;
        }

        return shares;
    }
}
