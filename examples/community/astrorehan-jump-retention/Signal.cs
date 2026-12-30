namespace Astrorehan.JumpRetention;

public enum Variant
{
    Standard,
    ForgetFloor,
    Plain,
}

public readonly record struct Observation(decimal Close);
public readonly record struct Vote(decimal Score, bool Exit);

/// <summary>Prices are ordered from oldest to newest. The first instrument wins a positive tie.</summary>
public static class Signal
{
    public static int Winner(IReadOnlyList<Vote> votes)
    {
        int best = -1;
        for (int i = 0; i < votes.Count; i++)
        {
            if (votes[i].Score > 0m && (best < 0 || votes[i].Score > votes[best].Score))
            {
                best = i;
            }
        }
        return best;
    }

    public static Vote[] Evaluate(IReadOnlyList<Observation[]> days, Variant variant = Variant.Standard)
    {
        int n = days.Count - 1;
        if (n < 4)
        {
            throw new ArgumentException("The waiting period requires at least one day.", nameof(days));
        }
        var votes = new Vote[days[0].Length];
        for (int asset = 0; asset < votes.Length; asset++)
        {
            int jump = 0;
            decimal sum = 0m, best = 1m, trough = 0m;
            for (int i = 1; i <= n; i++)
            {
                decimal close = days[i][asset].Close;
                decimal factor = close / days[i - 1][asset].Close;
                sum += close;
                // A tie leaves the original anchor and the full history since that jump intact.
                if (factor > best)
                {
                    jump = i;
                    best = factor;
                    trough = close;
                }
                trough = Math.Min(trough, close);
            }

            decimal last = days[n][asset].Close;
            decimal gain = last / days[0][asset].Close - 1m;
            bool qualifies = variant == Variant.Plain;
            if (jump > 0 && n - jump >= n / 4 && last > days[jump][asset].Close)
            {
                decimal before = days[jump - 1][asset].Close;
                decimal after = days[jump][asset].Close;
                // Compare to the harmonic mean without rounding the price threshold.
                qualifies |= variant == Variant.ForgetFloor || trough * (before + after) >= 2m * before * after;
            }
            votes[asset] = new Vote(qualifies ? gain : 0m, last * n <= sum);
        }
        return votes;
    }
}
