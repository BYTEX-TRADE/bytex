namespace Astrorehan.GoldSwitch;

public readonly record struct Pair(decimal A, decimal B);

public readonly record struct Vote(decimal? Score, bool Exit);

public readonly record struct Decision(Vote First, Vote Second)
{
    // The first market wins exact ties. A zero score can be eligible.
    public int? Winner => First.Score is null
        ? Second.Score is null ? null : 1
        : Second.Score is null || First.Score >= Second.Score ? 0 : 1;

    public bool Sell(int asset) => asset == 0 ? First.Exit : Second.Exit;
}

/// <summary>Use the last pair as today's close and the preceding observations as history.</summary>
public static class Signal
{
    public static Decision Evaluate(IReadOnlyList<Pair> days, bool control = false)
    {
        int w = days.Count - 1;
        if (w < 10)
        {
            throw new ArgumentException("Need at least ten changes.", nameof(days));
        }

        decimal a = days[w].A / days[0].A;
        decimal b = days[w].B / days[0].B;
        if (control)
        {
            return new(new(a > 1m && a > b ? a : null, a <= 1m || a < b),
                       new(b > 1m && b > a ? b : null, b <= 1m || b < a));
        }
        int below = 0;
        for (int j = 0; j < w; j++)
        {
            if (days[w].A * days[j].B > days[w].B * days[j].A)
            {
                below++;
            }
        }
        // One empirical CDF. Equal historical ratios belong to the complementary side.
        Vote Side(int n, decimal gross) =>
            new(4 * n >= 3 * w && gross > 1m ? n : null, 4 * n < w || gross <= 1m);
        return new(Side(below, a), Side(w - below, b));
    }
}
