using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Orders;
using Xunit;

namespace DepthWedge.Tests;

public sealed class ClockAndGapTests
{
    private const decimal Month = 30m * 86_400m;

    private static Func<decimal, int> At(decimal when, int side = 1) => s => s == when ? side : 0;

    public static TheoryData<int, decimal, bool> Flatten()
    {
        var data = new TheoryData<int, decimal, bool>();
        foreach (int side in new[] { 1, -1 })
        {
            data.Add(side, W.Clock(23, 49, 59.999999999m), false);
            data.Add(side, W.Clock(23, 50), true);
            data.Add(side, W.Clock(23, 59), true);
            data.Add(side, W.Clock(24, 0), true);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Flatten))]
    public void An_open_position_is_flattened_from_2350(int side, decimal at, bool flat)
    {
        // Entry at 23:29, then a book every 100 s at most up to the time under test.
        decimal start = W.Clock(23, 29);
        List<IData> data = [.. Enumerable.Range(0, 20).Select(k => start + 100 * k).Where(s => s < at - 1).Select(s => (IData)W.Book(s))];
        data.Add(W.Book(at));
        if (flat)
        {
            data.Add(W.Book(at + 5)); // delivers the exit
        }
        using Sim sim = Sim.Run(W.Config(c => c with { EntryMode = "market" }), At(start, side), data);
        Assert.Equal(flat ? 1 : 0, sim.S.Counters.ExitClock);
        Assert.Equal(flat ? 0 : side, Math.Sign(sim.S.NetPosition));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void A_pending_entry_is_cancelled_from_2350(int side)
    {
        decimal start = W.Clock(23, 30);
        using Sim sim = Sim.Run(W.Config(c => c with { EntryTtlMinutes = 60 }), At(start, side),
            [W.Book(start), .. Enumerable.Range(1, 39).Select(k => W.Book(start + 30 * k)), W.Book(W.Clock(23, 50)), W.Book(W.Clock(23, 50, 30))]);
        Order order = Assert.Single(sim.Orders);
        Assert.Equal(OrderStatus.Canceled, order.Status);
        Assert.Equal(0, sim.S.Counters.TtlCancels);
    }

    public static TheoryData<decimal, bool> Gaps => new()
    {
        { 30m, false }, { 119.999999999m, false }, { 120m, false }, { 120.000000001m, true }, { 121m, true }, { 600m, true }, { Month, true },
    };

    [Theory]
    [MemberData(nameof(Gaps))]
    public void A_gap_above_120_seconds_flattens_a_position_exactly_once(decimal gap, bool flattened)
    {
        using Sim sim = Sim.Run(W.Config(c => c with { EntryMode = "market" }), At(0),
            [W.Book(0), W.Book(30), W.Book(30 + gap), W.Book(60 + gap)]);
        Assert.Equal(flattened ? 1 : 0, sim.S.Counters.ExitGap);
        Assert.Equal(flattened ? 0 : 1, Math.Sign(sim.S.NetPosition));
        Assert.Equal(flattened ? 1 : 0, sim.Exits.Count);
    }

    [Theory]
    [MemberData(nameof(Gaps))]
    public void A_gap_above_120_seconds_cancels_a_pending_entry(decimal gap, bool cancelled)
    {
        using Sim sim = Sim.Run(W.Config(c => c with { EntryTtlMinutes = 100_000 }), At(0),
            [W.Book(0), W.Book(30), W.Book(30 + gap), W.Book(60 + gap)]);
        OrderStatus status = sim.Orders[0].Status;
        // After a month the clock rules do not matter: the watchdog fired first, at 30 s + 120 s.
        Assert.Equal(cancelled ? OrderStatus.Canceled : OrderStatus.Accepted, status);
    }

    [Fact]
    public void A_fill_on_prints_inside_a_book_gap_is_flattened_by_the_watchdog()
    {
        using Sim sim = Sim.Run(W.Config(), At(0), [W.Book(0), W.Print(60, 9999.9m, 50m), W.Book(600)]);
        Assert.Equal("B 0.9@10000.0 60", sim.Fills[0]);
        Assert.Equal("S 0.9@10000.0 121.000000001", sim.Fills[1]);
        Assert.Equal(1, sim.S.Counters.ExitGap);
    }

    [Fact]
    public void A_print_long_after_the_watchdog_cancel_does_not_fill()
    {
        using Sim sim = Sim.Run(W.Config(), At(0), [W.Book(0), W.Print(Month, 9999.9m, 50m), W.Book(Month + 30)]);
        Assert.Empty(sim.Fills);
        Assert.False(sim.S.HasPendingEntry);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void Data_ending_mid_day_leaves_the_position_and_does_not_fail(int side)
    {
        using Sim sim = Sim.Run(W.Config(c => c with { EntryMode = "market" }), At(0, side), [W.Book(0), W.Book(30)]);
        Assert.Equal(side, Math.Sign(sim.S.NetPosition));
        Assert.Empty(sim.Exits);
    }

    [Fact]
    public void Data_ending_with_a_working_entry_leaves_it_working()
    {
        using Sim sim = Sim.Run(W.Config(), At(0), [W.Book(0), W.Book(30)]);
        Assert.True(sim.S.HasPendingEntry);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void The_real_model_drives_entries_through_the_engine(int direction)
    {
        List<Ladder> books = [.. Enumerable.Range(0, 260).Select(k => direction > 0
            ? Ladder.Simple(W.Base + k * 30 * W.Second, 10_000m + 0.3m * k, 3m, 1m, 25)
            : Ladder.Simple(W.Base + k * 30 * W.Second, 10_000m - 0.3m * k, 1m, 3m, 25))];
        using Sim sim = Sim.Run(W.Config(), null, books.Select(b => W.Depth(new(b.Time),
            b.Bids.Select(l => (l.Price, l.Size)), b.Asks.Select(l => (l.Price, l.Size)))));
        Assert.Equal(239, sim.S.Signals.FindIndex(s => s != 0));
        Assert.Equal(direction, sim.S.Signals[239]);
        Order first = sim.Entries[0];
        Assert.Equal(direction > 0 ? OrderSide.Buy : OrderSide.Sell, first.Side);
        Assert.Equal(239 * 30, W.Secs(first.CreatedTime));
    }
}
