namespace Slx202.PerpBasisRegime;

internal enum BasisMode
{
    Flat,
    Fade,
    Trend,
}

internal readonly record struct BasisSignal(
    decimal GapBps, decimal Z, decimal HourlyRms, decimal VolatilityRatio, decimal Drift)
{
    public (BasisMode Mode, int Direction) Entry(BasisSettings settings)
    {
        if (Math.Abs(Z) < settings.EntryZ || Math.Abs(GapBps) < settings.MinGapBps || HourlyRms > 0.02m)
        {
            return (BasisMode.Flat, 0);
        }

        int shock = Math.Sign(Z);
        if (VolatilityRatio <= 1m && Math.Abs(Drift) <= 2m * HourlyRms)
        {
            return (BasisMode.Fade, -shock);
        }

        if (VolatilityRatio >= settings.ExpansionRatio && shock * Drift >= HourlyRms)
        {
            return (BasisMode.Trend, shock);
        }

        return (BasisMode.Flat, 0);
    }
}

/// <summary>One spot price and the synchronized perpetual premium in basis points.</summary>
internal readonly record struct Sample(decimal Spot, decimal Premium);

/// <summary>All normalization statistics end at t-1. Only the shock and six-hour drift use t.</summary>
internal sealed class BasisWindow
{
    private const int SlowHours = 168;
    private const int FastHours = 24;
    private const int BasisHours = 72;
    private readonly Queue<Sample> _history = new(SlowHours + 1);

    public void Clear() => _history.Clear();

    public BasisSignal? Observe(decimal spot, decimal perpetual)
    {
        Sample current = new(spot, 10_000m * (perpetual / spot - 1m));
        BasisSignal? signal = null;
        if (_history.Count == SlowHours + 1)
        {
            signal = Measure(_history.ToArray(), current);
            _history.Dequeue();
        }

        _history.Enqueue(current);
        return signal;
    }

    private static BasisSignal? Measure(Sample[] previous, Sample current)
    {
        decimal mean = 0m;
        for (int i = previous.Length - BasisHours; i < previous.Length; i++)
        {
            mean += previous[i].Premium;
        }

        mean /= BasisHours;
        decimal deviations = 0m;
        decimal fast = 0m;
        decimal slow = 0m;
        for (int i = 1; i < previous.Length; i++)
        {
            decimal change = previous[i].Spot / previous[i - 1].Spot - 1m;
            slow += change * change;
            if (i >= previous.Length - FastHours)
            {
                fast += change * change;
            }

            if (i >= previous.Length - BasisHours)
            {
                decimal deviation = previous[i].Premium - mean;
                deviations += deviation * deviation;
            }
        }

        if (deviations / BasisHours == 0m || fast / FastHours == 0m || slow / SlowHours == 0m)
        {
            return null;
        }

        decimal gap = current.Premium - mean;
        decimal rms = Root(fast / FastHours);
        return new BasisSignal(gap, gap / Root(deviations / BasisHours), rms,
            rms / Root(slow / SlowHours), current.Spot / previous[^6].Spot - 1m);
    }

    // Decimal Newton iteration keeps the volatility input to order sizing in decimal too.
    private static decimal Root(decimal value)
    {
        decimal estimate = value >= 1m ? value : 1m;
        for (int i = 0; i < 64; i++)
        {
            decimal next = (estimate + value / estimate) / 2m;
            if (next == estimate)
            {
                return next;
            }

            estimate = next;
        }

        return estimate;
    }
}
