using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Orders;
using Xunit;

namespace DepthWedge.Tests;

public sealed class QueueShieldTests
{
    private static Func<decimal, int> Once(int side = 1) => s => s == 0 ? side : 0;

    // Level size 10 everywhere: our buy at 10000.0 (or sell at 10000.2) joins behind 10.
    private static OrderBookDepth Book(decimal s, int side = 1, decimal best = 10m, decimal fifth = 10m, decimal sixth = 10m)
    {
        Func<int, decimal> sizes = i => i == 0 ? best : i == 4 ? fifth : i == 5 ? sixth : 10m;
        return W.Book(s, size: 10m, bidSize: side > 0 ? sizes : null, askSize: side < 0 ? sizes : null);
    }

    // A print that takes from our queue.
    private static TradeTick Ours(decimal s, decimal size, int side) =>
        W.Print(s, side > 0 ? 10000.0m : 10000.2m, size, side > 0 ? AggressorSide.Seller : AggressorSide.Buyer);

    // A print the other way, one tick inside the spread: it counts in the imbalance and consumes nothing of ours.
    private static TradeTick Theirs(decimal s, decimal size, int side) =>
        W.Print(s, 10000.1m, size, side > 0 ? AggressorSide.Buyer : AggressorSide.Seller);

    [Theory]
    [InlineData(0.0001)]
    [InlineData(5)]
    [InlineData(9.9999)]
    [InlineData(10)]
    public void A_maker_fills_only_after_the_queue_ahead(double through)
    {
        // Exactly the queue ahead (or less) fills nothing.
        using Sim sim = Sim.Run(W.Config(), Once(), [Book(0), Ours(15, (decimal)through, 1), Book(30), Book(60)]);
        Assert.Empty(sim.Fills);
        Assert.True(sim.S.HasPendingEntry);
    }

    [Theory]
    [InlineData(1, 10.0001, 0.0001)]
    [InlineData(1, 10.5, 0.5)]
    [InlineData(1, 10.9, 0.9)]
    [InlineData(1, 50, 0.9)]
    [InlineData(-1, 10.5, 0.5)]
    [InlineData(-1, 50, 0.8999)]
    public void A_print_larger_than_the_queue_gives_us_the_rest(int side, double print, double filled)
    {
        using Sim sim = Sim.Run(W.Config(), Once(side), [Book(0, side), Ours(15, (decimal)print, side), Book(30, side)]);
        Assert.Equal((decimal)filled, Math.Abs(sim.S.NetPosition));
        Assert.Equal(side, Math.Sign(sim.S.NetPosition));
    }

    [Fact]
    public void Two_prints_add_up_through_the_queue()
    {
        using Sim sim = Sim.Run(W.Config(), Once(), [Book(0), Ours(10, 6m, 1), Ours(20, 4.25m, 1), Book(30), Book(60)]);
        Assert.Equal(0.25m, sim.S.NetPosition);
    }

    [Fact]
    public void A_shrunken_level_moves_us_forward()
    {
        using Sim sim = Sim.Run(W.Config(), Once(), [Book(0), Book(30, best: 1m), Ours(40, 1.5m, 1), Book(60, best: 1m)]);
        Assert.Equal(0.5m, sim.S.NetPosition);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void A_partial_fill_cancels_the_remainder_and_is_then_managed(int side)
    {
        using Sim sim = Sim.Run(W.Config(c => c with { MaxHoldMinutes = 2 }), Once(side),
            [Book(0, side), Ours(15, 10.4m, side), Book(30, side), Book(60, side), Book(90, side), Book(120, side), Book(150, side)]);
        Order entry = Assert.Single(sim.Entries);
        Assert.Equal((OrderStatus.Canceled, 0.4m), (entry.Status, entry.FilledQuantity.Value));
        Assert.Equal(0.4m, Assert.Single(sim.Exits).Quantity.Value);
        Assert.Equal(0m, sim.S.NetPosition);
        Assert.Equal(1, sim.S.Counters.EntriesFilled);
    }

    [Fact]
    public void A_print_filling_the_remainder_before_the_cancel_arrives_is_exited_too()
    {
        // Partial at 15; the cancel sent at 30 arrives at 31; the rest trades at 30.5.
        using Sim sim = Sim.Run(W.Config(c => c with { MaxHoldMinutes = 2 }), Once(),
            [Book(0), Ours(15, 10.4m, 1), Book(30), W.Print(30.5m, 9999.9m, 50m), .. W.Flat(60, 210)]);
        Assert.Equal(["B 0.4@10000.0 15", "B 0.5@10000.0 30.5"], sim.Fills.Take(2));
        Assert.Equal(0m, sim.S.NetPosition);
        Assert.Equal(1, sim.S.Counters.EntriesFilled);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void An_exit_and_a_remainder_cancel_in_flight_together_survive_a_late_fill(int side)
    {
        // Partial at 15. At 30 the signal reverses: exit and remainder cancel leave together, due at 31; the rest trades at 30.5.
        TradeTick late = W.Print(30.5m, side > 0 ? 9999.9m : 10000.3m, 50m, side > 0 ? AggressorSide.Seller : AggressorSide.Buyer);
        using Sim sim = Sim.Run(W.Config(), s => s == 0 ? side : s == 30 ? -side : 0,
            [Book(0, side), Ours(15, 10.4m, side), Book(30, side), late, Book(60, side), Book(90, side), Book(120, side)]);
        Assert.Equal(3, sim.Fills.Count(f => f.EndsWith(" 15", StringComparison.Ordinal) || f.EndsWith(" 30.5", StringComparison.Ordinal)
            || f.EndsWith(" 31", StringComparison.Ordinal)));
        Assert.Equal(0.4m, sim.Exits[0].Quantity.Value);
        Assert.True(sim.Exits.Count >= 2, sim.Describe());
        Assert.Equal(0m, sim.S.NetPosition);
        Assert.Equal(1, sim.S.Counters.EntriesFilled);
        Assert.Single(sim.Entries);
    }

    // side, sold against us, traded with us, level size at index 4, expected toxic cancel.
    private static readonly (double Against, double With, double Fifth, bool Toxic)[] ShieldCases =
    
    [
        (6, 0, 9, true),
        (6, 0, 10, false), // depth unchanged, no flow with us
        (6, 4, 10, false), // depth unchanged
        (6, 0, 9.9999, true),
        (5, 0, 9, false), // ahead exactly half of join
        (5.0001, 0, 9, true),
        (4, 0, 9, false), // ahead 6 of 10
        (6, 4, 9, true), // imbalance exactly 0.2
        (6, 4.0001, 9, false),
        (6, 3.9999, 9, true),
        (6, 6, 9, false), // balanced
        (6, 20, 9, false), // flow with us
        (6, 0, 10.5, false), // depth above join
    ];

    public static TheoryData<int, double, double, double, bool> ShieldBothSides()
    {
        var data = new TheoryData<int, double, double, double, bool>();
        foreach (var row in ShieldCases)
        {
            foreach (int side in new[] { 1, -1 })
            {
                data.Add(side, row.Against, row.With, row.Fifth, row.Toxic);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(ShieldBothSides))]
    public void QueueShield_needs_all_three_conditions(int side, double against, double with, double fifth, bool toxic)
    {
        List<Bytex.Core.Model.Data.IData> data = [Book(0, side), Ours(10, (decimal)against, side)];
        if (with > 0)
        {
            data.Add(Theirs(20, (decimal)with, side));
        }

        data.AddRange([Book(30, side, fifth: (decimal)fifth), Book(60, side, fifth: (decimal)fifth)]);
        using Sim sim = Sim.Run(W.Config(c => c with { QueueShield = true }), Once(side), data);
        Assert.Equal(toxic ? 1 : 0, sim.S.Counters.ToxicCancels);
        Assert.Equal(toxic ? OrderStatus.Canceled : OrderStatus.Accepted, Assert.Single(sim.Orders).Status);
    }

    [Theory]
    [InlineData(true, 0, 0.0)] // queue gone by level shrink, no prints: no imbalance
    [InlineData(true, 1, 1.0)]
    [InlineData(false, 0, 6.0)]
    public void Without_prints_or_with_the_shield_off_nothing_is_cancelled(bool shield, int toxic, double print)
    {
        List<IData> data = [Book(0)];
        if (print > 0)
        {
            data.Add(Ours(10, (decimal)print, 1));
        }

        data.AddRange([Book(30, best: 2m, fifth: 9m), Book(60, best: 2m, fifth: 9m)]);
        using Sim sim = Sim.Run(W.Config(c => c with { QueueShield = shield }), Once(), data);
        Assert.Equal(toxic, sim.S.Counters.ToxicCancels);
    }

    [Fact]
    public void Depth_below_the_fifth_level_is_not_counted()
    {
        using Sim sim = Sim.Run(W.Config(c => c with { QueueShield = true }), Once(),
            [Book(0), Ours(10, 6m, 1), Book(30, sixth: 1m), Book(60, sixth: 1m)]);
        Assert.Equal(0, sim.S.Counters.ToxicCancels);
    }

    [Fact]
    public void Only_the_last_interval_of_prints_counts()
    {
        // The queue is consumed in the first interval with depth intact; depth drops later with no new prints.
        using Sim sim = Sim.Run(W.Config(c => c with { QueueShield = true }), Once(),
            [Book(0), Ours(10, 6m, 1), Book(30), Book(60, fifth: 1m), Book(90, fifth: 1m)]);
        Assert.Equal(0, sim.S.Counters.ToxicCancels);
    }

    [Theory]
    [InlineData(30, 30 + 30 * 60)]
    [InlineData(1, 90)]
    [InlineData(2, 150)]
    public void A_toxic_cancel_starts_the_cooldown(int minutes, int nextEntry)
    {
        List<IData> data = [Book(0), Ours(10, 6m, 1), .. Enumerable.Range(1, 65).Select(k => Book(30 * k, fifth: 9m))];
        using Sim sim = Sim.Run(W.Config(c => c with { QueueShield = true, CooldownMinutes = minutes }), _ => 1, data);
        Assert.Equal(1, sim.S.Counters.ToxicCancels);
        Assert.Equal(nextEntry, W.Secs(sim.Entries[1].CreatedTime));
    }

    [Theory]
    [InlineData(1, 10010.0, true)]
    [InlineData(1, 10002.5, true)]
    [InlineData(1, 10002.4, false)] // our price is exactly the deepest visible level
    [InlineData(1, 9999.0, false)]
    [InlineData(-1, 9990.0, true)]
    [InlineData(-1, 9997.5, true)]
    [InlineData(-1, 9997.6, false)]
    public void Leaving_the_visible_ladder_cancels_and_repegs(int side, double bid, bool off)
    {
        using Sim sim = Sim.Run(W.Config(), Once(side), [W.Book(0), W.Book(30, (decimal)bid), W.Book(60, (decimal)bid)]);
        Assert.Equal(off ? 1 : 0, sim.S.Counters.OffLadderCancels);
        Assert.Equal(off ? 1 : 0, sim.S.Counters.Repegs);
        if (off)
        {
            Assert.Equal(side > 0 ? (decimal)bid : (decimal)bid + 0.2m, sim.Entries[^1].Price!.Value.Value);
            Assert.Equal(0, sim.S.Counters.Rejected);
        }
    }

    [Fact]
    public void A_repeg_keeps_the_original_time_to_live()
    {
        using Sim sim = Sim.Run(W.Config(c => c with { EntryTtlMinutes = 2 }), Once(),
            [W.Book(0), .. W.Flat(30, 180, bid: 10010m)]);
        Assert.Equal((1, 1), (sim.S.Counters.Repegs, sim.S.Counters.TtlCancels));
        Assert.Equal(2, sim.Entries.Count);
        Assert.False(sim.S.HasPendingEntry);
    }

    [Fact]
    public void No_repeg_once_the_time_to_live_has_passed()
    {
        using Sim sim = Sim.Run(W.Config(c => c with { EntryTtlMinutes = 1 }), Once(), [W.Book(0), .. W.Flat(60, 180, bid: 10010m)]);
        Assert.Equal(0, sim.S.Counters.Repegs);
        Assert.Single(sim.Entries);
    }

    [Fact]
    public void An_empty_book_cancels_the_entry_as_off_ladder_and_does_not_repeg()
    {
        using Sim sim = Sim.Run(W.Config(), Once(), [W.Book(0), W.Book(30, levels: 0), W.Book(60)]);
        Assert.Equal((1, 0), (sim.S.Counters.OffLadderCancels, sim.S.Counters.Repegs));
        Assert.False(sim.S.HasPendingEntry);
    }

    [Fact]
    public void A_repegged_entry_fills_at_the_new_touch()
    {
        using Sim sim = Sim.Run(W.Config(), Once(),
            [W.Book(0), W.Book(30, 10010m), W.Print(60, 10009.9m, 50m), W.Book(60, 10010m)]);
        Assert.Equal(1, sim.S.Counters.Repegs);
        Assert.Contains("@10010.0 60", Assert.Single(sim.Fills));
    }
}
