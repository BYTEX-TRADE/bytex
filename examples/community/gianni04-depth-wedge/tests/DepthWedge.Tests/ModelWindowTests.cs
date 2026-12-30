using Xunit;

namespace DepthWedge.Tests;

public sealed class ModelWindowTests
{
    private static DepthWedgeModel Model(Func<DepthWedgeConfig, DepthWedgeConfig>? change = null) => new(W.Config(change));

    // A rising book with a heavy bid: wedge and OFI both positive. Step 0.3 per 30 s is about 36 bps per hour.
    private static Ladder Rising(long k, decimal step = 0.3m, long? time = null) =>
        Ladder.Simple(time ?? W.Base + k * 30 * W.Second, 10_000m + step * k, 3m, 1m);

    private static List<int> Feed(DepthWedgeModel model, IEnumerable<Ladder> books) =>
        [.. books.Select(b => model.OnBook(b.ToBook()))];

    private static int FirstSignal(List<int> signals) => signals.FindIndex(s => s != 0) + 1;

    [Theory]
    [InlineData(1, 0.3)]
    [InlineData(1, -0.3)]
    public void The_locked_window_needs_exactly_240_books(int direction, double step)
    {
        // A falling price with a heavy ask is the sell case.
        List<Ladder> books = [.. Enumerable.Range(0, 250).Select(k => direction > 0 && step > 0 ? Rising(k)
            : Ladder.Simple(W.Base + k * 30 * W.Second, 10_000m - 0.3m * k, 1m, 3m))];
        List<int> signals = Feed(Model(), books);
        Assert.Equal(240, FirstSignal(signals));
        Assert.Equal(0, signals[238]);
        Assert.Equal(step > 0 ? 1 : -1, signals[239]);
    }

    [Theory]
    [InlineData(1, 15, 60)]
    [InlineData(5, 15, 60)]
    [InlineData(20, 15, 60)]
    [InlineData(1, 60, 150)]
    [InlineData(1, 90, 210)]
    [InlineData(60, 60, 150)]
    [InlineData(100, 60, 200)]
    [InlineData(120, 60, 240)]
    public void First_signal_is_the_later_of_the_window_and_the_thirtieth_move(int window, int horizon, int first)
    {
        List<int> signals = Feed(Model(c => c with { WindowMinutes = window, HorizonMinutes = horizon, GateBps = 0m }),
            Enumerable.Range(0, first + 3).Select(k => Rising(k)));
        Assert.Equal(first, FirstSignal(signals));
    }

    [Fact]
    public void Twenty_nine_moves_give_no_signal_and_thirty_do()
    {
        List<int> signals = Feed(Model(c => c with { WindowMinutes = 1, GateBps = 0m }), Enumerable.Range(0, 150).Select(k => Rising(k)));
        Assert.Equal(0, signals[148]);
        Assert.Equal(1, signals[149]);
    }

    // Mids held at `low` for 30 books then 10000: the 30 moves of books 31..60 are all 10000 - low.
    [Theory]
    [InlineData(9972.0, 28, 1)]
    [InlineData(9972.1, 28, 0)]
    [InlineData(9971.9, 28, 1)]
    [InlineData(9960.0, 40, 1)]
    [InlineData(9960.1, 40, 0)]
    public void The_gate_opens_at_exactly_its_threshold(double low, int gate, int expected)
    {
        DepthWedgeModel model = Model(c => c with { WindowMinutes = 1, HorizonMinutes = 15, GateBps = gate });
        int last = 0;
        // Book 60 holds the 30th move; its larger bid gives the flow a sign.
        for (int k = 0; k < 60; k++)
        {
            decimal mid = k < 30 ? (decimal)low : 10_000m;
            last = model.OnBook(Ladder.Simple(W.Base + k * 30 * W.Second, mid, k == 59 ? 5m : 3m, 1m).ToBook());
        }

        Assert.Equal(expected, last);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(28, 0)]
    public void A_dead_flat_market_never_signals_because_flow_is_zero(int gate, int expected)
    {
        List<int> signals = Feed(Model(c => c with { WindowMinutes = 1, HorizonMinutes = 15, GateBps = gate }),
            Enumerable.Range(0, 100).Select(k => Ladder.Simple(W.Base + k * 30 * W.Second, 10_000m, 3m, 1m)));
        Assert.All(signals, s => Assert.Equal(expected, s));
    }

    [Fact]
    public void Balanced_books_have_zero_wedge_and_never_signal()
    {
        List<int> signals = Feed(Model(c => c with { WindowMinutes = 1, HorizonMinutes = 15, GateBps = 0m }),
            Enumerable.Range(0, 100).Select(k => Ladder.Simple(W.Base + k * 30 * W.Second, 10_000m + k, 2m, 2m)));
        Assert.All(signals, s => Assert.Equal(0, s));
    }

    [Fact]
    public void Wedge_and_flow_that_disagree_give_no_signal()
    {
        // Rising price (positive flow) under a heavy ask (negative wedge).
        List<int> signals = Feed(Model(c => c with { GateBps = 0m, WindowMinutes = 5, HorizonMinutes = 15 }),
            Enumerable.Range(0, 100).Select(k => Ladder.Simple(W.Base + k * 30 * W.Second, 10_000m + k, 1m, 3m)));
        Assert.All(signals, s => Assert.Equal(0, s));
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, -1)]
    public void Invert_signal_negates(bool invert, int expected)
    {
        List<int> signals = Feed(Model(c => c with { InvertSignal = invert }), Enumerable.Range(0, 245).Select(k => Rising(k)));
        Assert.Equal(expected, signals[^1]);
        Assert.Equal(0, signals[238]);
    }

    [Theory]
    [InlineData(120_000_000_000L, 240)]
    [InlineData(120_000_000_001L, 340)]
    [InlineData(30_000_000_000L, 240)]
    [InlineData(2_592_000_000_000_000L, 340)]
    public void A_gap_above_120_seconds_restarts_the_warm_up(long gap, int first)
    {
        long time = W.Base;
        List<Ladder> books = [];
        for (int k = 0; k < 345; k++)
        {
            time += k == 100 ? gap : 30 * W.Second;
            books.Add(Rising(k, time: time));
        }

        Assert.Equal(first, FirstSignal(Feed(Model(c => c with { GateBps = 0m }), books)));
    }

    [Theory]
    [InlineData(0L, 1)]
    [InlineData(1L, 0)]
    public void The_midnight_stamp_closes_its_day(long nanosAfterMidnight, int expected)
    {
        // Books 30 s apart ending at 00:00:00 (+ n ns) of 2023-01-02.
        long midnight = 1_672_617_600L * W.Second;
        List<Ladder> books = [.. Enumerable.Range(0, 250).Select(k => Rising(k, time: midnight - (249 - k) * 30 * W.Second + nanosAfterMidnight))];
        Assert.Equal(expected, Feed(Model(c => c with { GateBps = 0m }), books)[^1]);
    }

    [Fact]
    public void Reset_forgets_everything()
    {
        DepthWedgeModel model = Model();
        Feed(model, Enumerable.Range(0, 240).Select(k => Rising(k)));
        model.Reset();
        Assert.Equal(0, model.OnBook(Rising(240).ToBook()));
    }
}
