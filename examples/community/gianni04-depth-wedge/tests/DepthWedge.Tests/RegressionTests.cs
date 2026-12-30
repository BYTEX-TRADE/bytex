using Bytex.Core.Model.Data;
using Xunit;

namespace DepthWedge.Tests;

public sealed class RegressionTests
{
    private static Ladder Rising(long k, long? time = null) =>
        Ladder.Simple(time ?? W.Base + k * 30 * W.Second, 10_000m + 0.3m * k, 3m, 1m);

    // M07
    [Fact]
    public void A_book_without_a_wedge_keeps_the_window_incomplete()
    {
        var model = new DepthWedgeModel(W.Config(c => c with { WindowMinutes = 5, HorizonMinutes = 20, GateBps = 0m }));
        List<int> signals = [];
        for (int k = 0; k < 120; k++)
        {
            Ladder book = Rising(k);
            if (k == 100)
            {
                book = book with { Bids = [] };
            }

            signals.Add(model.OnBook(book.ToBook()));
        }

        Assert.Equal(1, signals[99]);
        Assert.All(signals.Skip(100).Take(10), s => Assert.Equal(0, s));
        Assert.Equal(1, signals[110]);
    }

    // M22
    [Fact]
    public void The_first_book_after_a_gap_has_no_flow()
    {
        var model = new DepthWedgeModel(W.Config());
        model.OnBook(Ladder.Simple(W.Base, 10_000m, 3m, 1m).ToBook());
        model.OnBook(Ladder.Simple(W.Base + 600 * W.Second, 10_010m, 3m, 1m).ToBook());
        using var json = System.Text.Json.JsonDocument.Parse(model.Save());
        Assert.Equal(0m, json.RootElement.GetProperty("Ofi").EnumerateArray().Last().GetDecimal());
    }

    // D24
    [Fact]
    public void A_partly_filled_clock_exit_is_counted_as_clock_then_retry()
    {
        decimal start = W.Clock(23, 29);
        List<IData> data = [.. Enumerable.Range(0, 13).Select(k => (IData)W.Book(start + 100 * k))];
        data.Add(W.Book(W.Clock(23, 50), size: 0.01m));
        data.Add(W.Book(W.Clock(23, 50, 30)));
        data.Add(W.Book(W.Clock(23, 51)));
        using Sim sim = Sim.Run(W.Config(c => c with { EntryMode = "market" }), s => s == start ? 1 : 0, data);
        Assert.Equal(1, sim.S.Counters.ExitClock);
        Assert.True(sim.S.Counters.ExitRetries >= 1, sim.Describe());
        Assert.Equal(0m, sim.S.NetPosition);
    }

    // O10
    [Fact]
    public void No_repeg_after_the_last_entry_time()
    {
        decimal start = W.Clock(23, 30);
        using Sim sim = Sim.Run(W.Config(), s => s == start ? 1 : 0,
            [W.Book(start), W.Book(start + 30, 10010m), W.Book(start + 60, 10010m)]);
        Assert.Equal(1, sim.S.Counters.OffLadderCancels);
        Assert.Equal(0, sim.S.Counters.Repegs);
        Assert.Single(sim.Entries);
    }

    // O11
    [Fact]
    public void A_repegged_entry_expires_on_the_original_deadline()
    {
        using Sim sim = Sim.Run(W.Config(c => c with { EntryTtlMinutes = 2 }), s => s == 0 ? 1 : 0,
            [W.Book(0), .. W.Flat(30, 180, bid: 10010m)]);
        Assert.Equal(121m, W.Secs(new(sim.Entries[^1].TsLast.Value)));
    }

    // O19
    [Fact]
    public void The_second_position_is_measured_from_its_own_entry_price()
    {
        using Sim sim = Sim.Run(W.Config(c => c with { EntryMode = "market", MaxHoldMinutes = 2, CooldownMinutes = 1 }),
            s => s is 0 or 300 ? 1 : 0, W.Flat(0, 600));
        Assert.Equal(2, sim.S.Counters.EntriesFilled);
        Assert.Equal((2, 0, 0), (sim.S.Counters.ExitHold, sim.S.Counters.ExitStop, sim.S.Counters.ExitTake));
    }

    // S10
    [Fact]
    public void Reset_also_forgets_the_signal_state()
    {
        using Sim sim = new(W.Config(), null);
        sim.Feed([W.Book(0), W.Book(30)]);
        sim.S.Stop();
        sim.S.Reset();
        Assert.Equal(new Scripted(W.Config(), null).Snapshot()["model"], sim.S.Snapshot()["model"]);
    }

    // E_Day, E_EntriesToday
    [Fact]
    public void The_daily_entry_cap_survives_a_restart()
    {
        DepthWedgeConfig config = W.Config(c => c with { EntryMode = "market", MaxHoldMinutes = 1, CooldownMinutes = 0, MaxEntriesPerDay = 1 });
        using Sim sim = new(config, s => s is 0 or 300 ? 1 : 0);
        sim.Feed(W.Flat(0, 150));
        Assert.Equal(1, sim.S.Counters.EntriesFilled);
        sim.Restart();
        sim.Feed(W.Flat(180, 450));
        Assert.Single(sim.Entries);
    }

    // E_Exiting
    [Fact]
    public void A_partly_filled_exit_is_still_finished_after_a_restart()
    {
        using Sim sim = new(W.Config(c => c with { EntryMode = "market", ExitOnOpposite = true }), s => s == 0 ? 1 : s == 60 ? -1 : 0);
        sim.Feed([W.Book(0), W.Book(30), W.Book(60, size: 0.01m), W.Print(75, 10000.1m, 0.0001m)]);
        Assert.True(sim.S.NetPosition > 0m, sim.Describe());
        sim.Restart();
        sim.Feed([W.Book(90), W.Book(120)]);
        Assert.Equal(0m, sim.S.NetPosition);
    }

    // E_ExitId: a restart while an exit is in flight must not send a second one.
    [Fact]
    public void An_exit_in_flight_across_a_restart_is_not_doubled()
    {
        using Sim sim = new(W.Config(c => c with { EntryMode = "market", MaxHoldMinutes = 1 }), s => s == 0 ? 1 : 0);
        sim.Feed([W.Book(0), W.Book(30), W.Book(60)]);
        Assert.Single(sim.Exits);
        sim.Restart();
        sim.Feed([W.Book(60.5m), W.Book(90)]);
        Assert.Single(sim.Exits);
        Assert.Equal(0m, sim.S.NetPosition);
    }

    // O24, S04: the watchdog handles a gap once; the book that ends the gap must not handle it again.
    [Fact]
    public void A_gap_is_handled_once_even_when_the_watchdog_exit_fills_partly()
    {
        using Sim sim = Sim.Run(W.Config(c => c with { EntryMode = "market" }), s => s == 0 ? 1 : 0,
            [W.Book(0), W.Book(30, size: 0.01m), W.Book(600), W.Book(630)]);
        Assert.Equal(1, sim.S.Counters.ExitGap);
        Assert.True(sim.S.Counters.ExitRetries >= 1, sim.Describe());
        Assert.Equal(0m, sim.S.NetPosition);
    }
}
