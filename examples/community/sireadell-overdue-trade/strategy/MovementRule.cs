namespace Sireadell.OverdueTrade;

/// <summary>
/// The ruler this strategy measures with. Movement is a running total of squared changes between closes. The budget is
/// stop distance x target distance, which is the movement a price with no trend uses, on average, before it touches
/// one of the two. Both are in price units squared, so no volatility estimate is needed anywhere.
/// </summary>
public static class MovementRule
{
    /// <summary>The furthest back, in candles, the look-back may go. A market too quiet to fill a budget by then gives no signal.</summary>
    public const int SearchCap = 5_000;

    /// <summary>The movement a trendless price uses on average before it is <paramref name="stopFraction"/> below or <paramref name="targetFraction"/> above <paramref name="price"/>.</summary>
    public static decimal Budget(decimal price, decimal stopFraction, decimal targetFraction) =>
        stopFraction * price * (targetFraction * price);

    /// <summary>
    /// How many changes between closes, counted back from the last close, it takes for their squares to add up to
    /// <paramref name="budget"/>. Null when the closes run out, or the cap is reached, before they do.
    /// </summary>
    public static int? ChangesIn(IReadOnlyList<decimal> closes, decimal budget, int cap = SearchCap)
    {
        ArgumentNullException.ThrowIfNull(closes);
        decimal total = 0m;
        for (int k = 1; k <= cap && k < closes.Count; k++)
        {
            decimal change = closes[^k] - closes[^(k + 1)];
            total += change * change;
            if (total >= budget)
            {
                return k;
            }
        }

        return null;
    }

    /// <summary>
    /// True when the last close is a fresh high over the last budget of movement: above every earlier close of the
    /// window, while the close before it was not already above the ones before that.
    /// </summary>
    /// <remarks>
    /// The window runs back to the close the oldest counted change started from. When one candle used the whole budget
    /// the window is that one starting close, so a crash cannot pass as a high because there was nothing to compare
    /// it with.
    /// </remarks>
    public static bool IsEntry(IReadOnlyList<decimal> closes, decimal stopFraction, decimal targetFraction)
    {
        ArgumentNullException.ThrowIfNull(closes);
        if (closes.Count < 2 || ChangesIn(closes, Budget(closes[^1], stopFraction, targetFraction)) is not { } changes)
        {
            return false;
        }

        decimal last = closes[^1];
        decimal previous = closes[^2];
        if (last <= previous)
        {
            return false;
        }

        bool previousWasHigh = changes > 1;
        for (int back = 2; back <= changes; back++)
        {
            decimal earlier = closes[^(back + 1)];
            if (earlier >= last)
            {
                return false;
            }

            if (earlier >= previous)
            {
                previousWasHigh = false;
            }
        }

        return !previousWasHigh;
    }

    /// <summary>The share of equity to buy: what loses <paramref name="riskFraction"/> at the stop, capped.</summary>
    public static decimal Share(decimal riskFraction, decimal stopFraction, decimal maxExposure) =>
        Math.Min(riskFraction / stopFraction, maxExposure);
}
