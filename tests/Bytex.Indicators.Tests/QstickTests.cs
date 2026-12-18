using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Qstick = SMA(close - open, period): the average body of the last period bars.
// Every number below is worked out from that definition in the comment above it.
public class QstickTests
{
    private static void Feed(Qstick qstick, decimal open, decimal close) =>
        qstick.Update(Make.Bar(Math.Max(open, close), Math.Min(open, close), close, open: open));

    [Fact]
    public void It_averages_the_bodies_of_the_last_period_bars()
    {
        Qstick qstick = new(3);

        Feed(qstick, 10m, 12m);        // body +2
        Feed(qstick, 12m, 11m);        // body -1
        Assert.True(qstick.HasInputs);
        Assert.False(qstick.IsInitialized);
        Assert.Equal(0m, qstick.Value);

        Feed(qstick, 11m, 14m);        // body +3; mean of +2, -1, +3 is 4/3

        Assert.True(qstick.IsInitialized);
        Check.Close(4m / 3m, qstick.Value);

        // The window rolls: bodies -1, +3, -4, whose mean is -2/3.
        Feed(qstick, 14m, 10m);
        Check.Close(-2m / 3m, qstick.Value);
    }

    [Fact]
    public void A_period_of_one_is_the_body_of_the_bar_in_hand()
    {
        Qstick qstick = new(1);

        Feed(qstick, 10m, 10.5m);

        Assert.True(qstick.IsInitialized);
        Assert.Equal(0.5m, qstick.Value);
    }

    [Fact]
    public void The_default_period_is_fourteen_bars()
    {
        Qstick qstick = new();

        Assert.Equal(14, qstick.Period);
        Assert.Equal("QSTICK(14)", qstick.Name);

        for (int i = 0; i < 13; i++)
        {
            Feed(qstick, 10m, 11m);    // body +1 each
        }

        Assert.False(qstick.IsInitialized);

        Feed(qstick, 10m, 11m);

        Assert.True(qstick.IsInitialized);
        Assert.Equal(1m, qstick.Value);
    }

    [Fact]
    public void After_Reset_a_replay_reproduces_the_first_run()
    {
        Qstick qstick = new(3);
        Feed(qstick, 10m, 12m);
        Feed(qstick, 12m, 11m);
        Feed(qstick, 11m, 14m);
        decimal first = qstick.Value;

        qstick.Reset();

        Assert.False(qstick.HasInputs);
        Assert.False(qstick.IsInitialized);
        Assert.Equal(0m, qstick.Value);

        Feed(qstick, 10m, 12m);
        Feed(qstick, 12m, 11m);
        Assert.False(qstick.IsInitialized);
        Feed(qstick, 11m, 14m);

        Assert.True(qstick.IsInitialized);
        Assert.Equal(first, qstick.Value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_period_below_one_is_refused(int period) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new Qstick(period));

    [Fact]
    public void It_refuses_what_has_no_open_and_close()
    {
        // A single value, a quote and a trade carry no bar body, so measuring one would report a
        // number that means nothing.
        Qstick qstick = new(3);

        Assert.Throws<NotSupportedException>(() => qstick.UpdateRaw(10m));
        Assert.Throws<NotSupportedException>(() => qstick.Update(Make.Quote(10m, 11m)));
        Assert.Throws<NotSupportedException>(() => qstick.Update(Make.Trade(10m)));
        Assert.False(qstick.HasInputs);
    }
}
