namespace Astrorehan.WeeklyStress;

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
        return new(Score(days, 0, a), Score(days, 1, b));
    }

    private static Vote Score(IReadOnlyList<Pair> days, int asset, decimal gross)
    {
        int w = days.Count - 1;
        var weeks = new decimal[w - 6];
        for (int j = 7; j <= w; j++)
        {
            weeks[j - 7] = days[j][asset] / days[j - 7][asset] - 1m;
        }
        Array.Sort(weeks);
        decimal score = gross - 1m + weeks.Take(w / 10).Average();
        return new(score > 0m ? score : null, gross <= 1m);
    }
}
