namespace Astrorehan.EntryCohorts;

public readonly record struct Pair(decimal A, decimal B)
{
    public decimal this[int index] => index == 0 ? A : B;
}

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
            return new(new(a > 1m ? a : null, a <= 1m), new(b > 1m ? b : null, b <= 1m));
        }
        return new(Score(days, 0), Score(days, 1));
    }

    private static Vote Score(IReadOnlyList<Pair> days, int asset)
    {
        int w = days.Count - 1;
        decimal current = days[w][asset];
        decimal peer = days[w][1 - asset];
        int wins = 0;
        for (int j = 0; j < w; j++)
        {
            decimal past = days[j][asset];
            if (current > past && current * days[j][1 - asset] > peer * past)
            {
                wins++;
            }
        }
        return new(10 * wins >= 9 * w ? wins : null, 2 * wins < w);
    }
}
