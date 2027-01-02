namespace Sireadell.Underwater;

/// <summary>Which coins are held.</summary>
public enum Mode
{
    /// <summary>Coins above the price their holders paid on average. The rule.</summary>
    Rule,

    /// <summary>Coins above an average of the same length that ignores volume. A control.</summary>
    Clock,

    /// <summary>Coins below the price their holders paid. A control.</summary>
    Losing,

    /// <summary>All coins in equal parts. A control.</summary>
    Everything,
}

/// <summary>
/// Estimates what the holders of a coin paid, from how many changed hands at which price, and holds a coin only while
/// that crowd is in profit. People in profit are slow to sell; people who lose wait to get out even.
/// </summary>
public sealed class Rule(Mode mode, int seed)
{
    /// <summary>The coins that trade in this many usual days replace all holders once.</summary>
    public const int Turnover = 100;

    private readonly int _week = seed % 7;

    /// <summary>The share of each coin, or null on a day without a decision.</summary>
    public double[]? Decide(History history)
    {
        ArgumentNullException.ThrowIfNull(history);
        return history.Count > 2 * Turnover && history.Today.DayNumber % 7 == _week ? Shares(history) : null;
    }

    public double[] Shares(History history)
    {
        ArgumentNullException.ThrowIfNull(history);
        int n = history.Coins;
        return [.. Enumerable.Range(0, n).Select(c =>
        {
            bool profit = history.Close(c) > Paid(history, c, byVolume: mode != Mode.Clock);
            return mode == Mode.Everything || profit == (mode != Mode.Losing) ? 1.0 / n : 0;
        })];
    }

    /// <summary>
    /// The average price paid. Each day some holders sell to new ones at that day's typical price. The part that changes
    /// hands is the day's coins over the coins of the last <see cref="Turnover"/> days, or the same part every day.
    /// </summary>
    public static double Paid(History history, int coin, bool byVolume = true)
    {
        ArgumentNullException.ThrowIfNull(history);
        int oldest = history.Count - 1;
        double paid = history.Close(coin, oldest);
        double window = 0;
        for (int ago = oldest; ago >= 0; ago--)
        {
            Candle day = history.At(coin, ago);
            window += Coins(day);
            if (ago + Turnover <= oldest)
            {
                window -= Coins(history.At(coin, ago + Turnover));
            }

            double usual = window / Math.Min(Turnover, oldest - ago + 1);
            double part = byVolume ? (usual > 0 ? Math.Min(1, Coins(day) / (usual * Turnover)) : 0) : 1.0 / Turnover;
            paid += part * (((day.High + day.Low + day.Close) / 3) - paid);
        }

        return paid;
    }

    private static double Coins(Candle day) => day.Volume / day.Close;
}
