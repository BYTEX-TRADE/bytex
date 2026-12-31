using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Orders;
using Xunit;

namespace DepthWedge.Tests;

public sealed class EntryTests
{
    private static Func<decimal, int> At(decimal when, int side = 1) => s => s == when ? side : 0;

    [Theory]
    [InlineData(1, OrderSide.Buy, 10000.0, 0.9)]
    [InlineData(-1, OrderSide.Sell, 10000.2, 0.8999)]
    [InlineData(7, OrderSide.Buy, 10000.0, 0.9)]
    [InlineData(-3, OrderSide.Sell, 10000.2, 0.8999)]
    public void A_maker_joins_its_own_best_post_only(int signal, OrderSide side, double price, double quantity)
    {
        using Sim sim = Sim.Run(W.Config(), At(0, signal), W.Flat(0, 60));
        Order order = Assert.Single(sim.Orders);
        Assert.Equal((side, OrderType.Limit, (decimal)price, (decimal)quantity, true, false),
            (order.Side, order.Type, order.Price!.Value.Value, order.Quantity.Value, order.IsPostOnly, order.IsReduceOnly));
        Assert.Equal(TimeInForce.Gtc, order.TimeInForce);
        Assert.True(sim.S.HasPendingEntry);
    }

    [Theory]
    [InlineData(1, "B 0.8999@10000.2 1")]
    [InlineData(-1, "S 0.9@10000.0 1")]
    public void A_taker_sends_a_market_order_sized_at_the_price_it_pays(int signal, string fill)
    {
        using Sim sim = Sim.Run(W.Config(c => c with { EntryMode = "market" }), At(0, signal), W.Flat(0, 30));
        Assert.Equal(OrderType.Market, Assert.Single(sim.Orders).Type);
        Assert.Equal(fill, Assert.Single(sim.Fills));
    }

    // notional x 10000 USDT / price, rounded DOWN to 0.0001.
    [Theory]
    [InlineData(0.9, 10000.0, 0.9)]
    [InlineData(0.9, 10007.3, 0.8993)]
    [InlineData(0.9, 9000.1, 0.9999)]
    [InlineData(0.9, 12345.6, 0.729)]
    [InlineData(1.0, 30000.0, 0.3333)]
    [InlineData(0.5, 30000.0, 0.1666)]
    [InlineData(0.1, 7000.0, 0.1428)]
    public void Quantity_is_the_notional_fraction_of_equity_rounded_down(double fraction, double bid, double quantity)
    {
        using Sim sim = Sim.Run(W.Config(c => c with { NotionalFraction = (decimal)fraction }), At(0),
            W.Flat(0, 30, bid: (decimal)bid));
        Assert.Equal((decimal)quantity, Assert.Single(sim.Orders).Quantity.Value);
    }

    [Fact]
    public void A_size_below_the_venue_increment_sends_nothing()
    {
        using Sim sim = Sim.Run(W.Config(c => c with { NotionalFraction = 0.00009m }), At(0), W.Flat(0, 30));
        Assert.Empty(sim.Orders);
        Assert.Equal(0, sim.S.Counters.EntriesSubmitted);
    }

    [Theory]
    [InlineData(1, 0, 25)]
    [InlineData(-1, 25, 0)]
    [InlineData(1, 0, 0)]
    [InlineData(1, 25, 0)]
    [InlineData(-1, 0, 25)]
    public void A_missing_side_of_the_book_means_no_entry(int signal, int bids, int asks)
    {
        var empty = W.Depth(W.At(0), Enumerable.Range(0, bids).Select(i => (10000m - 0.1m * i, 1m)),
            Enumerable.Range(0, asks).Select(i => (10000.2m + 0.1m * i, 1m)));
        using Sim sim = Sim.Run(W.Config(), At(0, signal), [empty, W.Book(30)]);
        Assert.Empty(sim.Orders);
    }

    public static TheoryData<decimal, bool> EntryClock => new()
    {
        { W.Midnight, false }, // 00:00:00 closes the previous day
        { W.Midnight + 0.000000001m, false },
        { W.Clock(0, 14, 59.999999999m), false },
        { W.Clock(0, 15), true },
        { W.Clock(12, 0), true },
        { W.Clock(23, 30), true },
        { W.Clock(23, 30, 0.000000001m), false },
        { W.Clock(23, 45), false },
        { W.Clock(23, 50), false },
        { W.Clock(24, 0), false },
    };

    [Theory]
    [MemberData(nameof(EntryClock))]
    public void Entries_only_between_0015_and_2330(decimal at, bool allowed)
    {
        using Sim sim = Sim.Run(W.Config(), At(at), [W.Book(at), W.Book(at + 30)]);
        Assert.Equal(allowed ? 1 : 0, sim.Entries.Count);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(6)]
    public void Filled_entries_per_day_are_capped(int max)
    {
        // Taker in, out on the opposite signal, no cooldown: one round trip every 60 s.
        using Sim sim = Sim.Run(W.Config(c => c with { EntryMode = "market", CooldownMinutes = 0, MaxEntriesPerDay = max }),
            s => s % 60 == 0 ? 1 : -1, W.Flat(0, 600));
        Assert.Equal(max, sim.S.Counters.EntriesFilled);
        Assert.Equal(max, sim.Entries.Count);
    }

    [Fact]
    public void The_daily_cap_resets_on_the_next_day()
    {
        decimal next = 86_400m;
        using Sim sim = Sim.Run(W.Config(c => c with { EntryMode = "market", CooldownMinutes = 0, MaxEntriesPerDay = 1 }),
            s => (s % 60 + 60) % 60 == 0 ? 1 : -1, [.. W.Flat(0, 180), .. W.Flat(next, next + 180)]);
        Assert.Equal(2, sim.S.Counters.EntriesFilled);
    }

    [Fact]
    public void Unfilled_entries_do_not_count_towards_the_cap()
    {
        // Each entry is reversed before it fills; the signal comes back three times.
        using Sim sim = Sim.Run(W.Config(c => c with { MaxEntriesPerDay = 1 }),
            s => s % 120 == 0 ? 1 : s % 120 == 30 ? -1 : 0, W.Flat(0, 330));
        Assert.Equal(3, sim.S.Counters.EntriesSubmitted);
        Assert.Equal(0, sim.S.Counters.EntriesFilled);
    }

    [Fact]
    public void Only_one_entry_works_at_a_time()
    {
        using Sim sim = Sim.Run(W.Config(c => c with { EntryTtlMinutes = 60 }), _ => 1, W.Flat(0, 600));
        Assert.Single(sim.Orders);
    }

    [Fact]
    public void A_post_only_rejection_leaves_the_strategy_flat_and_able_to_retry()
    {
        // The book falls before the order arrives: a buy at 10000.0 now crosses.
        using Sim sim = Sim.Run(W.Config(), s => s is 0 or 60 ? 1 : 0,
            [W.Book(0), W.Book(0.5m, bid: 9990.0m), W.Book(60, bid: 9990.0m), W.Book(90, bid: 9990.0m)]);
        Assert.Equal(1, sim.S.Counters.Rejected);
        Assert.Equal(2, sim.S.Counters.EntriesSubmitted);
        Assert.Empty(sim.Fills);
        Assert.True(sim.S.HasPendingEntry);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    public void An_unfilled_entry_is_cancelled_at_exactly_its_time_to_live(int minutes)
    {
        List<decimal> pendingAt = [];
        using Sim sim = Sim.Run(W.Config(c => c with { EntryTtlMinutes = minutes }), At(0), W.Flat(0, 400),
            s => { if (s.Counters.TtlCancels == 0 && s.HasPendingEntry) { pendingAt.Add(s.Signals.Count * 30 - 30); } });
        Assert.Equal(1, sim.S.Counters.TtlCancels);
        Assert.Equal(minutes * 60 - 30, pendingAt[^1]);
        Assert.Equal(OrderStatus.Canceled, Assert.Single(sim.Orders).Status);
    }

    [Theory]
    [InlineData(1, -1, 1)]
    [InlineData(-1, 1, 1)]
    [InlineData(1, 0, 0)]
    [InlineData(-1, -1, 0)]
    public void Only_a_reversed_signal_cancels_a_pending_entry(int first, int later, int cancels)
    {
        using Sim sim = Sim.Run(W.Config(), s => s == 0 ? first : s == 30 ? later : 0, W.Flat(0, 90));
        Assert.Equal(cancels, sim.S.Counters.ReversedCancels);
        Assert.Single(sim.Orders);
        Assert.Equal(cancels == 0, sim.S.HasPendingEntry);
    }

    [Fact]
    public void A_fill_racing_a_cancel_is_tracked_and_never_doubled()
    {
        using Sim sim = Sim.Run(W.Config(), s => s == 0 ? 1 : s == 30 ? -1 : 0,
            [W.Book(0), W.Book(30), W.Print(30.5m, 9999.9m, 50m), W.Book(60), W.Book(90)]);
        Assert.Equal("B 0.9@10000.0 30.5", sim.Fills[0]);
        Assert.Equal(1, sim.S.Counters.ReversedCancels);
        Assert.Equal(1, sim.S.Counters.EntriesSubmitted);
        Assert.False(sim.S.HasPendingEntry);
    }
}
