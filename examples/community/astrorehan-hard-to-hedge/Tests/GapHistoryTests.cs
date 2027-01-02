using Xunit;

namespace Astrorehan.HardToHedge.Tests;

public sealed class GapHistoryTests
{
    [Fact]
    public void Equals_a_median_sorted_from_scratch()
    {
        Random random = new(7);
        GapHistory history = new(minutes: 50, needed: 20);
        List<(long Minute, double Gap)> all = [];
        for (long minute = 1; minute < 2_000; minute++)
        {
            double[] window = [.. all.Where(x => x.Minute >= minute - 50).Select(x => x.Gap).Order()];
            double? expected = window.Length < 20 ? null : (window[(window.Length - 1) / 2] + window[window.Length / 2]) / 2d;
            Assert.Equal(expected, history.MedianBefore(minute));

            // Some minutes are missing, and some gaps come twice.
            if (random.Next(3) > 0)
            {
                all.Add((minute, Math.Round(random.NextDouble(), 1)));
                history.Add(minute, all[^1].Gap);
            }
        }
    }

    [Fact]
    public void Forgets_old_minutes_after_a_pause()
    {
        GapHistory history = new(minutes: 10, needed: 3);
        for (long minute = 1; minute <= 10; minute++)
        {
            history.Add(minute, 1d);
        }

        Assert.Equal(1d, history.MedianBefore(11));
        Assert.Null(history.MedianBefore(19));
    }
}
