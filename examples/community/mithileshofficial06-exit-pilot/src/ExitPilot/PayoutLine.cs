namespace ExitPilot;

/// <summary>The validator an owner should take out, and the moment at which its payout is expected.</summary>
public sealed record Pick(int Validator, long Unlock, long Expected);

/// <summary>
/// The payout line. Ethereum pays its validators in the order of their numbers, starts again after the last one and never stops.
/// The laps so far tell when the line will come past a number again. Only readings up to one moment are used, so the answer
/// can't contain anything that was still unknown then.
/// </summary>
public sealed class PayoutLine
{
    /// <summary>A payout is only expected this long after the unlock, in seconds. An earlier turn may just be missed.</summary>
    public const long Reserve = 6 * 3600;

    private const long ShortWait = 20 * 86_400;

    /// <summary>A new lap begins when the number falls by more than this.</summary>
    private const int LapDrop = 300_000;

    /// <summary>How many laps the longer average covers.</summary>
    private const int AverageLaps = 6;

    /// <summary>The next lap changes by the difference between the last lap and the average, divided by this.</summary>
    private const double TrendDivisor = 2.5;

    private const int TopWindow = 3;
    private const double Day = 86_400;
    private const double Horizon = 12 * Day;

    private readonly List<List<(int Number, long Time)>> _laps = [[]];
    private readonly int _highest;

    /// <summary>Days by which the payout may miss the expected day: one, or three when the ETH unlocks more than 20 days ahead.</summary>
    public static int Margin(long asked, long unlock) => unlock - asked <= ShortWait ? 1 : 3;

    /// <param name="readings">Readings in the order of their blocks.</param>
    /// <param name="now">Later readings are ignored.</param>
    public PayoutLine(IEnumerable<LineReading> readings, long now)
    {
        ArgumentNullException.ThrowIfNull(readings);
        int? previous = null;
        foreach (LineReading reading in readings.TakeWhile(r => r.Time <= now))
        {
            if (reading.Last < previous - LapDrop)
            {
                _laps.Add([]);
            }
            else if (reading.Last <= previous)
            {
                continue;
            }

            _laps[^1].Add((reading.Last, reading.Time));
            previous = reading.Last;
            _highest = Math.Max(_highest, reading.Last);
        }

        if (previous is null)
        {
            throw new ArgumentException("There is no reading of the payout line before this moment.", nameof(readings));
        }
    }

    /// <summary>Picks the validator that should be paid first. The first one wins when two are equal.</summary>
    public Pick Choose(IReadOnlyList<(int Validator, long Unlock)> validators)
    {
        ArgumentNullException.ThrowIfNull(validators);
        if (validators.Count == 0)
        {
            throw new ArgumentException("At least one validator is needed.", nameof(validators));
        }

        (int Validator, long Unlock) best = default;
        double earliest = double.PositiveInfinity;
        foreach ((int Validator, long Unlock) candidate in validators)
        {
            double turn = Turn(candidate.Validator, candidate.Unlock + Reserve);
            if (turn < earliest)
            {
                earliest = turn;
                best = candidate;
            }
        }

        return new Pick(best.Validator, best.Unlock, Expected(best.Validator, best.Unlock));
    }

    /// <summary>The first time the line should reach this validator after its ETH has unlocked.</summary>
    public long Expected(int validator, long unlock) => (long)Math.Round(Turn(validator, unlock), MidpointRounding.ToEven);

    /// <summary>Every time the line has passed this number so far. Between two readings it is taken to move evenly.</summary>
    public IReadOnlyList<double> Passes(int number)
    {
        List<double> passes = [];
        for (int k = 0; k < _laps.Count; k++)
        {
            List<(int Number, long Time)> lap = _laps[k];
            int next = FirstAtOrAbove(lap, number);
            if (next == 0)
            {
                if (k > 0)
                {
                    // The line passed this number between the last reading of the lap before and the first one of this lap.
                    (int from, long start) = _laps[k - 1][^1];
                    int top = Top(k - TopWindow, k + TopWindow);
                    int span = top - from + lap[0].Number;
                    passes.Add(start + ((lap[0].Time - start) * (span > 0 ? (double)(top - from + number) / span : 0.5)));
                }
            }
            else if (next < lap.Count)
            {
                (int from, long start) = lap[next - 1];
                passes.Add(start + ((double)(lap[next].Time - start) * (number - from) / Math.Max(1, lap[next].Number - from)));
            }
            else if (k + 1 < _laps.Count)
            {
                // Above the last reading of this lap: passed before the line started again.
                (int from, long start) = lap[^1];
                (int to, long end) = _laps[k + 1][0];
                int top = Math.Max(number, Top(k - 2, k + 4));
                passes.Add(start + ((double)(end - start) * (number - from) / Math.Max(1, top - from + to)));
            }
        }

        return passes;
    }

    private double Turn(int validator, double notBefore)
    {
        IReadOnlyList<double> known = Passes(validator);
        if (known.Count == 0)
        {
            // A validator that was never paid comes right after the highest number reached so far.
            known = Passes(Math.Min(validator, _highest));
        }

        IReadOnlyList<double> measured = Measured();
        if (known.Count == 0 || measured.Count < 2)
        {
            throw new InvalidOperationException("The payout line has not finished a lap yet, so nothing can be expected.");
        }

        double lap = measured[^1] - measured[^2];
        double change = measured.Count > AverageLaps ? (lap - ((measured[^1] - measured[^(AverageLaps + 1)]) / AverageLaps)) / TrendDivisor : 0;
        double turn = known[^1];
        double end = notBefore + Horizon;
        do
        {
            lap += change;
            turn += lap;
        }
        while (turn < notBefore && turn < end && lap > 0);
        return turn >= notBefore ? turn : throw new InvalidOperationException("The laps of the payout line shrink to nothing.");
    }

    // The passes of the newest reading that the line had reached one lap earlier too. The line may stand at brand-new validators.
    private IReadOnlyList<double> Measured()
    {
        for (int k = _laps.Count - 1; k >= 0; k--)
        {
            for (int j = _laps[k].Count - 1; j >= 0; j--)
            {
                double read = _laps[k][j].Time;
                IReadOnlyList<double> passes = [.. Passes(_laps[k][j].Number).Where(p => p <= read + 1)];
                if (passes.Count > 1)
                {
                    return passes;
                }
            }
        }

        return [];
    }

    private int Top(int from, int to) => _laps.Skip(Math.Max(0, from)).Take(to - Math.Max(0, from)).Max(lap => lap[^1].Number);

    private static int FirstAtOrAbove(List<(int Number, long Time)> lap, int number)
    {
        int low = 0;
        int high = lap.Count;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (lap[middle].Number < number)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }
}
