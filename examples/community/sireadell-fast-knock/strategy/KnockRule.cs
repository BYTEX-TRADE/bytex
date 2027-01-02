namespace Sireadell.FastKnock;

/// <summary>The arithmetic of the ladder, with no orders in it. Everything is decimal, so every machine gets the same numbers.</summary>
public static class KnockRule
{
    public const long HourNanos = 3_600_000_000_000L;
    public const long WeekNanos = 168L * HourNanos;

    /// <summary>
    /// The longest time that still counts as too fast for a step <paramref name="gap"/> weekly moves away. A price with
    /// no trend and steady movement gets there this soon in 1 case out of 20: twice the chance that it ends the time
    /// more than the step lower is 5 % when the step is 1.96 standard deviations, and 1.96 squared is 3.8415. The size
    /// of the weekly move cancels out.
    /// </summary>
    public static long LimitNanos(decimal gap, decimal critical) => (long)(WeekNanos * gap * gap / critical);

    public static bool IsFast(long elapsedNanos, decimal gap, decimal critical) => elapsedNanos <= LimitNanos(gap, critical);

    /// <summary>
    /// The normal move of one week as a share of price: the root of 168 times the mean squared hourly change. Only
    /// changes between closes exactly one hour apart count. Null with fewer than <paramref name="needed"/> of them.
    /// </summary>
    public static decimal? WeeklyMove(IReadOnlyList<(long At, decimal Close)> hours, long now, int window, int needed)
    {
        ArgumentNullException.ThrowIfNull(hours);
        decimal sum = 0m;
        int count = 0;
        for (int i = hours.Count - 1; i > 0; i--)
        {
            (long at, decimal close) = hours[i];
            (long before, decimal previous) = hours[i - 1];
            if (before < now - (window * HourNanos))
            {
                break;
            }

            if (at - before == HourNanos)
            {
                decimal change = (close / previous) - 1m;
                sum += change * change;
                count++;
            }
        }

        return count < needed || sum <= 0m ? null : Root(168m * sum / count);
    }

    /// <summary>Square root by Newton's method, stopped when two steps agree to 12 places.</summary>
    public static decimal Root(decimal value)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(value);
        if (value == 0m)
        {
            return 0m;
        }

        decimal x = Math.Max(value, 1m);
        while (true)
        {
            decimal next = (x + (value / x)) / 2m;
            if (Math.Abs(next - x) < 0.000000000001m)
            {
                return next;
            }

            x = next;
        }
    }

    public static decimal Down(decimal value, decimal step) => Math.Floor(value / step) * step;

    /// <summary>
    /// A draw in [0, 1) for one rung of one ladder, by SplitMix64. It depends only on the seed, the coin, the ladder's
    /// start and the rung, so a restart or another coin cannot shift it.
    /// </summary>
    public static decimal Draw(int seed, string coin, long ladder, int rung)
    {
        ArgumentNullException.ThrowIfNull(coin);
        ulong state = Mix((ulong)(uint)seed);
        foreach (char c in coin)
        {
            state = Mix(state ^ c);
        }

        state = Mix(state ^ (ulong)ladder);
        state = Mix(state ^ (ulong)(uint)rung);
        return (state >> 11) / 9007199254740992m;
    }

    private static ulong Mix(ulong state)
    {
        unchecked
        {
            ulong z = state + 0x9E3779B97F4A7C15UL;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }
    }
}
