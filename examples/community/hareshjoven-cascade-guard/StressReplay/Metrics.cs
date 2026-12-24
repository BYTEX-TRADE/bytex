using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;

namespace StressReplay;

public sealed record CrashWindow(string Day, decimal DayReturnPercent, DateTimeOffset Start, DateTimeOffset End);

/// <param name="ReturnPercent">Equity change over the slice.</param>
/// <param name="MaxDrawdownPercent">Largest fall from a peak reached inside the slice.</param>
/// <param name="UnderwaterPercent">Share of the slice's time spent below that peak.</param>
/// <param name="LongestUnderwaterHours">The longest unbroken stretch below a peak.</param>
public sealed record SliceMetrics(decimal ReturnPercent, decimal MaxDrawdownPercent, decimal UnderwaterPercent, decimal LongestUnderwaterHours);

public static class Metrics
{
    private const decimal NanosPerHour = 3_600_000_000_000m;

    /// <summary>
    /// The days with the largest close-to-close falls, worst first, each with the day before it and the three after.
    /// A day whose window would overlap one already chosen is skipped. Uses prices only, never a strategy's result.
    /// </summary>
    public static IReadOnlyList<CrashWindow> CrashWindows(IReadOnlyList<Bar> bars, int count, DateTimeOffset notBefore)
    {
        ArgumentNullException.ThrowIfNull(bars);
        List<(DateOnly Day, decimal Close)> closes = [];
        foreach (Bar bar in bars)
        {
            DateOnly day = DateOnly.FromDateTime(bar.EventTime.AddNanos(-1).ToDateTimeUtc());
            if (closes.Count > 0 && closes[^1].Day == day)
            {
                closes[^1] = (day, bar.Close.Value);
            }
            else
            {
                closes.Add((day, bar.Close.Value));
            }
        }

        DateTimeOffset last = bars[^1].EventTime.ToDateTimeOffset();
        List<CrashWindow> chosen = [];
        foreach ((DateOnly day, decimal change) in Enumerable.Range(1, closes.Count - 1)
            .Select(i => (closes[i].Day, 100m * ((closes[i].Close / closes[i - 1].Close) - 1m)))
            .OrderBy(d => d.Item2))
        {
            DateTimeOffset start = new(day.AddDays(-1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            DateTimeOffset end = start.AddDays(5);
            if (chosen.Count == count)
            {
                break;
            }

            if (start < notBefore || end > last || chosen.Any(w => start < w.End && w.Start < end))
            {
                continue;
            }

            chosen.Add(new CrashWindow(day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), change, start, end));
        }

        return chosen;
    }

    public static SliceMetrics Slice(IReadOnlyList<EquityPoint> curve, DateTimeOffset start, DateTimeOffset end)
    {
        ArgumentNullException.ThrowIfNull(curve);
        long from = UnixNanos.FromDateTimeOffset(start).Value;
        long to = UnixNanos.FromDateTimeOffset(end).Value;
        List<EquityPoint> points = [.. curve.Where(p => p.Timestamp.Value >= from && p.Timestamp.Value <= to)];
        if (points.Count < 2 || points[0].Equity <= 0m)
        {
            throw new InvalidOperationException($"The equity curve has {points.Count} points between {start:u} and {end:u}; a slice needs two.");
        }

        decimal peak = points[0].Equity;
        decimal worst = 0m;
        long under = 0;
        long stretch = 0;
        long longest = 0;
        for (int i = 1; i < points.Count; i++)
        {
            decimal equity = points[i].Equity;
            long elapsed = points[i].Timestamp.Value - points[i - 1].Timestamp.Value;
            if (equity >= peak)
            {
                peak = equity;
                stretch = 0;
                continue;
            }

            worst = Math.Max(worst, 100m * (peak - equity) / peak);
            under += elapsed;
            stretch += elapsed;
            longest = Math.Max(longest, stretch);
        }

        long total = points[^1].Timestamp.Value - points[0].Timestamp.Value;
        return new SliceMetrics(
            100m * ((points[^1].Equity / points[0].Equity) - 1m),
            worst,
            total == 0 ? 0m : 100m * under / total,
            longest / NanosPerHour);
    }
}
