namespace Astrorehan.RegimeBalance;

public enum Variant
{
    Standard,
    Unsplit,
    Lagged,
}

public readonly record struct Observation(decimal Close);
public readonly record struct Vote(decimal Score, bool Exit, decimal Limit);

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

    // The first seven closes provide context for the lagged control. The first return ends at index 8.
    public static Vote[] Evaluate(IReadOnlyList<Observation[]> days, Variant variant = Variant.Standard)
    {
        int n = days.Count - 8;
        if (n <= 0)
        {
            throw new ArgumentException("Supply the analysis window plus eight daily closes.", nameof(days));
        }
        var votes = new Vote[days[0].Length];
        int offset = variant == Variant.Lagged ? 1 : 0;
        for (int asset = 0; asset < votes.Length; asset++)
        {
            decimal rising = 1m, falling = 1m, motion = 0m;
            for (int i = 8; i < days.Count; i++)
            {
                decimal factor = days[i][asset].Close / days[i - 1][asset].Close;
                motion += Math.Abs(factor - 1m);
                // A flat BTC week belongs to the non-rising group.
                if (days[i - offset][0].Close > days[i - offset - 7][0].Close)
                {
                    rising *= factor;
                }
                else
                {
                    falling *= factor;
                }
            }

            decimal gain = days[^1][asset].Close / days[7][asset].Close - 1m;
            decimal score = variant == Variant.Unsplit ? gain : Math.Min(rising, falling) - 1m;
            decimal limit = motion == 0m ? .5m : Math.Min(.5m, .005m * n / motion);
            votes[asset] = new Vote(score, gain <= 0m, limit);
        }
        return votes;
    }
}
