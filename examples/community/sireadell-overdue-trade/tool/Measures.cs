using Bytex.Core.Model.Data;

namespace Sireadell.OverdueTrade.Tool;

/// <summary>A mean with its 95 % interval (normal approximation).</summary>
public sealed record Average(int Count, double Mean, double Low, double High)
{
    public static Average Of(IReadOnlyList<double> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count == 0)
        {
            return new Average(0, double.NaN, double.NaN, double.NaN);
        }

        double mean = values.Average();
        if (values.Count == 1)
        {
            return new Average(1, mean, double.NaN, double.NaN);
        }

        double variance = values.Sum(v => (v - mean) * (v - mean)) / (values.Count - 1);
        double half = 1.96 * Math.Sqrt(variance / values.Count);
        return new Average(values.Count, mean, mean - half, mean + half);
    }
}

/// <summary>What an equity series returned, and the most it fell from an earlier best, both in percent.</summary>
public sealed record Performance(decimal ReturnPercent, decimal DrawdownPercent)
{
    /// <summary>Return divided by maximum drawdown, the figure of marks 2 and 3. Null when there was no drawdown to divide by.</summary>
    public decimal? Ratio => DrawdownPercent > 0m ? ReturnPercent / DrawdownPercent : null;

    public static Performance Of(decimal start, IEnumerable<decimal> equity)
    {
        ArgumentNullException.ThrowIfNull(equity);
        decimal best = start;
        decimal last = start;
        decimal worst = 0m;
        foreach (decimal value in equity)
        {
            best = Math.Max(best, value);
            worst = Math.Max(worst, (best - value) / best);
            last = value;
        }

        return new Performance(100m * ((last / start) - 1m), 100m * worst);
    }
}

/// <summary>What a trade earned after the moment it became overdue, in units of the risk planned for it.</summary>
public sealed record AfterOverdue(long OverdueAt, decimal SalePrice, long ExitAt, decimal ExitPrice, string Reason, decimal Risks);

public static class Measures
{
    /// <summary>
    /// The movement a closed trade used, as a share of its budget: every close of its life, the first change measured
    /// from the entry price, plus the last leg from the last of those closes to the exit price. The strategy never
    /// sees that last leg; the arithmetic behind the budget includes it.
    /// </summary>
    public static decimal? MovementUsed(RoundTrip trip, IReadOnlyList<Bar> bars, decimal stop, decimal target)
    {
        ArgumentNullException.ThrowIfNull(trip);
        ArgumentNullException.ThrowIfNull(bars);
        if (trip.ExitAt is not { } exitAt || trip.ExitPrice is not { } exitPrice)
        {
            return null;
        }

        TradeClock clock = new(trip.EntryPrice);
        for (int i = IndexOf(bars, trip.EntryAt); bars[i].EventTime.Value < exitAt; i++)
        {
            clock.Add(bars[i].Close.Value);
        }

        clock.Add(exitPrice);
        return clock.Used / MovementRule.Budget(trip.EntryPrice, stop, target);
    }

    /// <summary>
    /// For a trade held to its stop or target: the first close at which it was overdue, what a sale at the next open
    /// would have fetched, and what waiting earned over that sale. The cost of a sale is paid either way, so it comes
    /// off the difference between the two prices. Null when the trade never became overdue, or is still open.
    /// </summary>
    public static AfterOverdue? After(RoundTrip trip, IReadOnlyList<Bar> bars, decimal stop, decimal target, decimal fee)
    {
        ArgumentNullException.ThrowIfNull(trip);
        ArgumentNullException.ThrowIfNull(bars);
        if (trip.ExitAt is not { } exitAt || trip.ExitPrice is not { } exitPrice || OverdueIndex(trip, bars, stop, target) is not { } at)
        {
            return null;
        }

        decimal sale = bars[at + 1].Open.Value;
        decimal risks = (exitPrice - sale) * (1m - fee) / (stop * trip.EntryPrice);
        return new AfterOverdue(bars[at].EventTime.Value, sale, exitAt, exitPrice, trip.Reason!, risks);
    }

    /// <summary>The candle at whose close the trade had used its budget while still open, or null.</summary>
    public static int? OverdueIndex(RoundTrip trip, IReadOnlyList<Bar> bars, decimal stop, decimal target)
    {
        ArgumentNullException.ThrowIfNull(trip);
        ArgumentNullException.ThrowIfNull(bars);
        TradeClock clock = new(trip.EntryPrice);
        long until = trip.ExitAt ?? bars[^1].EventTime.Value;
        for (int i = IndexOf(bars, trip.EntryAt); bars[i].EventTime.Value < until; i++)
        {
            clock.Add(bars[i].Close.Value);
            if (clock.IsOverdue(ExitClock.Movement, stop, target, 1m, 0))
            {
                return i;
            }
        }

        return null;
    }

    private static int IndexOf(IReadOnlyList<Bar> bars, long at)
    {
        int low = 0;
        int high = bars.Count - 1;
        while (low <= high)
        {
            int middle = (low + high) / 2;
            long time = bars[middle].EventTime.Value;
            if (time == at)
            {
                return middle;
            }

            if (time < at)
            {
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        throw new InvalidOperationException($"No candle carries the time of the fill at {at}.");
    }
}
