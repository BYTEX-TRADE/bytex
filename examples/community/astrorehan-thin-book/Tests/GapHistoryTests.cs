using Xunit;

namespace Astrorehan.ThinBook.Tests;

public sealed class GapHistoryTests
{
    [Fact]
    public void The_median_is_that_of_the_last_minutes()
    {
        const int Length = 50;
        GapHistory history = new(Length, needed: 1);
        Random random = new(7);
        List<double> all = [];
        for (int minute = 0; minute < 400; minute++)
        {
            if (minute > 0)
            {
                double[] last = [.. all.TakeLast(Length).Order()];
                Assert.Equal((last[(last.Length - 1) / 2] + last[last.Length / 2]) / 2d, history.Median(minute));
            }

            // Rounded, so that equal gaps occur.
            double gap = Math.Round(random.NextDouble(), 1);
            all.Add(gap);
            history.Add(minute, gap);
        }
    }

    [Fact]
    public void Too_few_minutes_have_no_median()
    {
        GapHistory history = new(length: 10, needed: 5);
        for (int minute = 0; minute < 5; minute++)
        {
            Assert.Null(history.Median(minute));
            history.Add(minute, 1d);
        }

        Assert.Equal(1d, history.Median(5));
    }

    [Fact]
    public void Old_minutes_have_no_median()
    {
        GapHistory history = new(length: 10, needed: 5);
        for (int minute = 0; minute < 10; minute++)
        {
            history.Add(minute, 1d);
        }

        Assert.NotNull(history.Median(15));
        Assert.Null(history.Median(16));
    }
}
